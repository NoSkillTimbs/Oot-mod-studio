namespace OotModStudio.Sound.Audio;

/// Cross-platform stub for WavePlayer (playback in the cross-platform app runs in Web Audio API via /api/v1/audio/preview.wav).
public sealed class WavePlayer : IDisposable
{
    public bool Ok => false;
    public bool Loaded => false;
    public int Frames => 0;
    public double Length => 0;
    public bool Playing => false;
    public bool AtEnd => false;
    public bool Paused => false;
    public bool Looping => false;
    public static bool HasDevice => false;
    internal bool FailNextOpenForTests;
    public bool Repeat { get; set; }
    public double Position => 0;

    public bool Load(byte[] wav) => false;
    public void Play(double seconds = 0) { }
    public void Pause() { }
    public void Resume() { }
    public void Seek(double seconds) { }
    public void Stop() { }
    public void Dispose() { }
}
