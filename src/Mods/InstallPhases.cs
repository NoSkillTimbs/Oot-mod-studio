using System.Diagnostics;

namespace OotModStudio.Mods;

/// Marks the install's phases (plan, diff, merge, size table, copy, record) for tests and measurements. Nobody listens
/// in the app: then a phase costs one null check.
internal static class InstallPhases
{
    /// A phase started: its name.
    public static Action<string>? Started;
    /// A phase ended: its name and how long it took (ms).
    public static Action<string, double>? Ended;

    public static Scope Time(string name) => new(name);

    internal readonly struct Scope : IDisposable
    {
        readonly string? _name;
        readonly long _start;

        public Scope(string name)
        {
            if (Started == null && Ended == null) { _name = null; _start = 0; return; }
            _name = name;
            Started?.Invoke(name);
            _start = Stopwatch.GetTimestamp();
        }

        public void Dispose()
        {
            if (_name != null) Ended?.Invoke(_name, Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
        }
    }
}
