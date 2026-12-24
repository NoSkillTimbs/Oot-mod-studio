using OotModStudio.Workspace;

namespace OotModStudio.Gameplay;

/// "Inspection mode": the one switch for the whole gameplay viewer. Every part of the viewer asks this and nothing
/// else, so that off really means nothing runs. The choice is remembered; the first start is off.
public sealed class InspectionMode
{
    readonly StudioConfig _cfg;
    readonly object _gate = new();
    CancellationTokenSource _run = new();

    public InspectionMode(StudioConfig cfg)
    {
        _cfg = cfg;
        On = cfg.InspectionMode;
        if (!On) _run.Cancel();
    }

    public bool On { get; private set; }

    /// Cancelled the moment inspection mode is turned off; a new one for each time it is turned on. Work that takes a
    /// while (a picture, a scan) watches this.
    public CancellationToken Running { get { lock (_gate) return _run.Token; } }

    public event Action<bool>? Changed;

    public void Turn(bool on)
    {
        lock (_gate)
        {
            if (on == On) return;
            On = on;
            if (on) _run = new(); else _run.Cancel();
            _cfg.InspectionMode = on;
        }
        _cfg.Save();
        Changed?.Invoke(on);
    }
}
