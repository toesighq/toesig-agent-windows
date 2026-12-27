using System.Collections;

namespace Toesig.Agent.Tests;

/// <summary>
/// What a test was told, in order, by whichever thread told it. A plain list counts what is being added before it holds it, so a test that waits
/// for the count and reads at once can find nothing there: once in some forty runs on a busy computer (W57).
/// </summary>
internal sealed class Told<T> : IReadOnlyList<T>
{
    private readonly Lock _gate = new();
    private readonly List<T> _all = [];

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _all.Count;
            }
        }
    }

    public T this[int index]
    {
        get
        {
            lock (_gate)
            {
                return _all[index];
            }
        }
    }

    public void Add(T one)
    {
        lock (_gate)
        {
            _all.Add(one);
        }
    }

    public IEnumerator<T> GetEnumerator()
    {
        lock (_gate)
        {
            return ((IEnumerable<T>)[.. _all]).GetEnumerator();
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
