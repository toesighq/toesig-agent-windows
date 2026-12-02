using System.Windows.Forms;

namespace Toesig.Agent.Surfaces;

/// <summary>
/// The one thread every surface runs on (ADR-0083 decision 3), with its own message loop. The agent's core asks it to do something and
/// waits at most five seconds for the outcome, so a stuck interface fails the request rather than the agent. A failure while drawing is
/// counted and the loop goes on: Windows Forms never puts its error box on the student's screen.
/// </summary>
public sealed class InterfaceThread : IDisposable
{
    /// <summary>The longest the core waits for the interface, as the macOS agent waits for its own.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private volatile Control? _marshal;
    private ApplicationContext? _context;
    private Exception? _startFailure;
    private int _faults;

    public InterfaceThread()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "Toesig interface" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
        if (_startFailure is { } failure)
        {
            throw new InvalidOperationException("the interface thread could not start", failure);
        }
    }

    /// <summary>
    /// How many failures the interface met while drawing or handling a message, each caught and the loop kept going. A request that
    /// failed is counted here as well as thrown back to whoever made it.
    /// </summary>
    public int Faults => Volatile.Read(ref _faults);

    /// <summary>
    /// Runs <paramref name="work"/> on the interface thread and returns its result or throws what it threw; throws a
    /// <see cref="TimeoutException"/> if the interface has not answered within <see cref="Patience"/>.
    /// </summary>
    public T Run<T>(Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Control marshal = _marshal ?? throw new ObjectDisposedException(nameof(InterfaceThread));
        if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
        {
            return work();
        }

        IAsyncResult pending = marshal.BeginInvoke(work);
        if (!pending.AsyncWaitHandle.WaitOne(Patience))
        {
            throw new TimeoutException("the interface did not answer in time");
        }

        return (T)marshal.EndInvoke(pending)!;
    }

    public void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Run<bool>(() =>
        {
            work();
            return true;
        });
    }

    public void Dispose()
    {
        if (_marshal is { } marshal)
        {
            _marshal = null;
            if (Environment.CurrentManagedThreadId == _thread.ManagedThreadId)
            {
                _context?.ExitThread();
            }
            else
            {
                marshal.BeginInvoke(() => _context?.ExitThread());
                _thread.Join(Patience);
            }
        }

        _ready.Dispose();
    }

    private void Loop()
    {
        Control? marshal = null;
        try
        {
            // Before any window: a failure on this thread goes to the handler below, never to Windows Forms' dialog. Per-monitor DPI is
            // what the agent's manifest declares; asked here too for a process, like the tests, whose manifest does not.
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException, threadScope: true);
            Application.ThreadException += (_, _) => Interlocked.Increment(ref _faults);
            _ = Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            marshal = new Control();
            marshal.CreateControl();
            _ = marshal.Handle;
            _context = new ApplicationContext();
            _marshal = marshal;
        }
#pragma warning disable CA1031 // Whatever stopped the thread starting is handed to the constructor, which throws it.
        catch (Exception problem)
#pragma warning restore CA1031
        {
            _startFailure = problem;
        }
        finally
        {
            _ready.Set();
        }

        if (_startFailure is null)
        {
            Application.Run(_context!);
        }

        marshal?.Dispose();
    }
}
