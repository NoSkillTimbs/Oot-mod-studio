using System.Diagnostics;

namespace OotModStudio.Import;

/// Optional timing of the import's inner steps (the speed probe in the tests listens; nothing does in the app, and
/// then a scope costs one null check). <c>using (ImportTimer.Time("encoding textures")) { … }</c>
public static class ImportTimer
{
    /// Receives (step, milliseconds) when a scope ends; null = not timing.
    public static Action<string, double>? Sink { get; set; }

    public static Scope Time(string step) => new(Sink == null ? null : step);

    public readonly struct Scope : IDisposable
    {
        readonly string? _step;
        readonly long _start;
        internal Scope(string? step) { _step = step; _start = step == null ? 0 : Stopwatch.GetTimestamp(); }
        public void Dispose()
        {
            if (_step != null) Sink?.Invoke(_step, Stopwatch.GetElapsedTime(_start).TotalMilliseconds);
        }
    }
}
