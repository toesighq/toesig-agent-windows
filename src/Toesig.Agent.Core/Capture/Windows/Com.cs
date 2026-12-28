using System.Runtime.InteropServices;

namespace Toesig.Agent.Core.Capture.Windows;

/// <summary>
/// The few things COM needs from C# without a package (ADR-0073, ADR-0082 decision 1): a method from an interface's table by its place,
/// a query for another interface, and a release that tolerates nothing to release. Each place used is named where it is used, from the
/// Windows SDK's headers, and checked by the calls that run against real Windows.
/// </summary>
internal static unsafe class Com
{
    public const int WaitTimeout = unchecked((int)0x887A0027);
    public const int AccessLost = unchecked((int)0x887A0026);
    public const int Unsupported = unchecked((int)0x887A0004);
    public const int NotFound = unchecked((int)0x887A0002);
    public const int AccessDenied = unchecked((int)0x80070005);
    public const int SessionDisconnected = unchecked((int)0x887A0028);

    /// <summary>The method at <paramref name="place"/> in the interface's table.</summary>
    public static void* Slot(IntPtr instance, int place) => (*(void***)instance)[place];

    public static IntPtr Query(IntPtr instance, in Guid iid)
    {
        int result = Marshal.QueryInterface(instance, in iid, out IntPtr other);
        return result < 0 ? throw new ComFailedException("QueryInterface", result) : other;
    }

    public static void Release(ref IntPtr instance)
    {
        if (instance != IntPtr.Zero)
        {
            Marshal.Release(instance);
            instance = IntPtr.Zero;
        }
    }

    public static void Check(int result, string call)
    {
        if (result < 0)
        {
            throw new ComFailedException(call, result);
        }
    }
}

/// <summary>A COM call that failed, by the call's name and Windows' result, with nothing from the screen or the computer in it.</summary>
public sealed class ComFailedException : Exception
{
    public ComFailedException()
    {
    }

    public ComFailedException(string message)
        : base(message)
    {
    }

    public ComFailedException(string message, Exception inner)
        : base(message, inner)
    {
    }

    internal ComFailedException(string call, int result)
        : base($"{call} failed with 0x{result:X8}")
    {
        Result = result;
    }

    public int Result { get; }
}

/// <summary>The graphics card would not make a picture for the recording's encoder, though the display itself was captured (ADR-0120).</summary>
public sealed class CardFailedException : Exception
{
    public CardFailedException()
        : base("the graphics card would not make the picture")
    {
    }

    public CardFailedException(string message)
        : base(message)
    {
    }

    public CardFailedException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
