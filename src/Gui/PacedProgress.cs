namespace OotModStudio.Gui;

/// Progress from a worker to a window, at most one report every <see cref="Every"/> ms (the one that says done always
/// comes through). Windows paints a window only when no messages wait for it: a build reporting each file and bone with
/// a message of its own kept the import window half drawn until it was finished.
public sealed class PacedProgress<T>(Action<T> report, Func<T, double> fraction) : IProgress<T>
{
    public const int Every = 60;
    readonly object _lock = new();
    long _next;

    public void Report(T value)
    {
        lock (_lock)
        {
            long now = Environment.TickCount64;
            if (now < _next && fraction(value) < 1) return;
            _next = now + Every;
        }
        report(value);
    }
}
