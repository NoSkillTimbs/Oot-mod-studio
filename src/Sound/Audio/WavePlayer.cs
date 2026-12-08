using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace OotModStudio.Sound.Audio;

/// The app's one sound player: a 16-bit PCM WAV with pause, seek, position and repeat. The Audio tab's player bar has
/// one; <see cref="VoicePreview.Play"/> (the Voices ▶ and the Audio rows' ▶) has another. Only one plays at a time:
/// starting one stops whichever was playing, so a row's ▶ stops the bar and the bar stops a row's sound (the editors
/// used to keep two different players apart by hand). Windows' waveOut (winmm), so no package or native library.
/// Every call is safe without a sound device: it then does nothing and <see cref="Ok"/> is false until a later call
/// opens the device (a headset plugged back in works again).
public sealed class WavePlayer : IDisposable
{
    /// One lock for every player: they share the device, and stopping another one must not wait on its own lock.
    static readonly object Device = new();
    static WavePlayer? _active;

    short[] _pcm = [];
    int _channels = 1, _rate = 48000;
    IntPtr _wave;
    GCHandle _pin, _hdrPin;
    WaveHdr _hdr;
    int _startFrame;            // where the buffer playing now starts
    bool _paused, _repeat, _looping;

    /// The last attempt to open the sound device worked (true before any).
    public bool Ok { get; private set; } = true;
    public bool Loaded => _pcm.Length > 0;
    public int Frames => _channels == 0 ? 0 : _pcm.Length / _channels;
    public double Length => _rate == 0 ? 0 : Frames / (double)_rate;
    /// Sound is coming out: open, not paused, not at its end (false once another player took over).
    public bool Playing { get { lock (Device) return _wave != IntPtr.Zero && !_paused && !Finished(); } }
    /// The sound played to its end (not looping): the bar starts it again when Repeat is on, else shows it stopped.
    public bool AtEnd { get { lock (Device) return _wave != IntPtr.Zero && Finished(); } }
    public bool Paused { get { lock (Device) return _paused; } }
    /// The device loops the whole sound (Repeat was on when it started from the beginning).
    public bool Looping { get { lock (Device) return _wave != IntPtr.Zero && _looping; } }

    /// True when Windows has a sound output device.
    public static bool HasDevice => waveOutGetNumDevs() > 0;

    /// Tests: the next open fails as an unplugged device does.
    internal bool FailNextOpenForTests;

    /// Loops the sound while on. Changed while a sound plays, it applies from where the sound is: it is reopened there
    /// (on: it plays to its end, then from the start again and again; off: it plays to its end and stops).
    public bool Repeat
    {
        get => _repeat;
        set
        {
            lock (Device)
            {
                if (_repeat == value) return;
                _repeat = value;
                if (_wave == IntPtr.Zero || _looping == value) return;
                int frame = FrameNow();
                bool paused = _paused;
                Close();
                _startFrame = Math.Clamp(frame, 0, Math.Max(0, Frames - 1));
                if (!paused) Open();
            }
        }
    }

    /// Loads a WAV (stops what was playing). False when it isn't 16-bit PCM.
    public bool Load(byte[] wav)
    {
        Stop();
        lock (Device)
        {
            _pcm = [];
            if (DspWav(wav) is not { } p) return false;
            (_pcm, _channels, _rate) = p;
            // the cutscene mixes are 6 channels: winmm's plain PCM format is for mono and stereo, so they play as stereo
            if (_channels > 2) (_pcm, _channels) = (Stereo(_pcm, _channels), 2);
            _startFrame = 0;
            return true;
        }
    }

    /// The position in seconds (0 when nothing is loaded).
    public double Position { get { lock (Device) return FrameNow() / (double)Math.Max(1, _rate); } }

    int FrameNow()
    {
        if (_wave == IntPtr.Zero) return _startFrame;
        var t = new MmTime { wType = 2 };   // TIME_SAMPLES
        if (waveOutGetPosition(_wave, ref t, Marshal.SizeOf<MmTime>()) != 0) return _startFrame;
        long played = t.u;
        long len = Frames - _startFrame;
        // a looping buffer is the whole sound
        return (int)(_looping && len > 0 ? played % len : Math.Min(Frames, _startFrame + played));
    }

    bool Finished()
    {
        if (_wave == IntPtr.Zero || _looping) return false;
        var t = new MmTime { wType = 2 };
        return waveOutGetPosition(_wave, ref t, Marshal.SizeOf<MmTime>()) == 0 && t.u >= Frames - _startFrame;
    }

    /// Plays from <paramref name="seconds"/> (stopping any other player).
    public void Play(double seconds = 0)
    {
        lock (Device)
        {
            if (!Loaded) return;
            Close();
            _startFrame = (int)Math.Clamp(seconds * _rate, 0, Math.Max(0, Frames - 1));
            Open();
        }
    }

    public void Pause()
    {
        lock (Device) { if (_wave != IntPtr.Zero && !_paused) { waveOutPause(_wave); _paused = true; } }
    }

    public void Resume()
    {
        lock (Device)
        {
            if (_wave == IntPtr.Zero) { Open(); return; }
            if (_paused) { waveOutRestart(_wave); _paused = false; }
        }
    }

    /// Moves to <paramref name="seconds"/>, playing or paused as it was.
    public void Seek(double seconds)
    {
        lock (Device)
        {
            if (!Loaded) return;
            bool paused = _paused || _wave == IntPtr.Zero;
            Close();
            _startFrame = (int)Math.Clamp(seconds * _rate, 0, Math.Max(0, Frames - 1));
            if (!paused) Open();
        }
    }

    public void Stop()
    {
        lock (Device) { Close(); _startFrame = 0; }
    }

    void Open()
    {
        _paused = false;
        if (_pcm.Length == 0) return;
        // the one player: whatever another one plays stops (it keeps its sound and position)
        if (_active != null && !ReferenceEquals(_active, this)) _active.Close();
        _active = this;
        Ok = true;   // tried again each time: a device that failed before may be back
        _looping = _repeat && _startFrame == 0;
        var fmt = new WaveFormatEx { wFormatTag = 1, nChannels = (ushort)_channels, nSamplesPerSec = (uint)_rate, wBitsPerSample = 16, nBlockAlign = (ushort)(2 * _channels), nAvgBytesPerSec = (uint)(2 * _channels * _rate) };
        if (FailNextOpenForTests) { FailNextOpenForTests = false; _wave = IntPtr.Zero; Ok = false; return; }
        if (waveOutOpen(out _wave, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) { _wave = IntPtr.Zero; Ok = false; return; }
        _pin = GCHandle.Alloc(_pcm, GCHandleType.Pinned);
        int offset = _startFrame * _channels * 2;
        _hdr = new WaveHdr
        {
            lpData = _pin.AddrOfPinnedObject() + offset,
            dwBufferLength = (uint)(_pcm.Length * 2 - offset),
            dwFlags = _looping ? 0x4u | 0x8u : 0,      // WHDR_BEGINLOOP | WHDR_ENDLOOP
            dwLoops = _looping ? 0x7FFFFFFFu : 0,
        };
        _hdrPin = GCHandle.Alloc(_hdr, GCHandleType.Pinned);
        var p = _hdrPin.AddrOfPinnedObject();
        int size = Marshal.SizeOf<WaveHdr>();
        if (waveOutPrepareHeader(_wave, p, size) != 0 || waveOutWrite(_wave, p, size) != 0) { Close(); Ok = false; }
    }

    void Close()
    {
        if (_wave != IntPtr.Zero)
        {
            waveOutReset(_wave);
            if (_hdrPin.IsAllocated) waveOutUnprepareHeader(_wave, _hdrPin.AddrOfPinnedObject(), Marshal.SizeOf<WaveHdr>());
            waveOutClose(_wave);
            _wave = IntPtr.Zero;
        }
        if (_hdrPin.IsAllocated) _hdrPin.Free();
        if (_pin.IsAllocated) _pin.Free();
        _paused = false;
        _looping = false;
    }

    public void Dispose()
    {
        lock (Device)
        {
            Close();
            _startFrame = 0;
            if (ReferenceEquals(_active, this)) _active = null;
        }
    }

    /// Interleaved samples of 3 or more channels down to stereo, in the 5.1 order (front left, front right, centre,
    /// LFE, back left, back right; checked as the game's 6-channel streams number them 0..5): left = FL + 0.71 C +
    /// 0.71 BL, right = FR + 0.71 C + 0.71 BR, the LFE left out, scaled so a full-scale mix doesn't clip. Other counts:
    /// even channels left, odd right.
    internal static short[] Stereo(short[] pcm, int channels)
    {
        int frames = pcm.Length / channels;
        var o = new short[frames * 2];
        for (int f = 0; f < frames; f++)
        {
            int at = f * channels;
            double l = 0, r = 0;
            if (channels == 6)
            {
                l = pcm[at] + 0.7071 * pcm[at + 2] + 0.7071 * pcm[at + 4];
                r = pcm[at + 1] + 0.7071 * pcm[at + 2] + 0.7071 * pcm[at + 5];
                l /= 2.4142; r /= 2.4142;
            }
            else
            {
                for (int c = 0; c < channels; c++) { if (c % 2 == 0) l += pcm[at + c]; else r += pcm[at + c]; }
                l /= (channels + 1) / 2; r /= channels / 2;
            }
            o[2 * f] = (short)Math.Clamp(Math.Round(l), short.MinValue, short.MaxValue);
            o[2 * f + 1] = (short)Math.Clamp(Math.Round(r), short.MinValue, short.MaxValue);
        }
        return o;
    }

    /// A 16-bit PCM WAV's samples, channels and rate.
    static (short[], int, int)? DspWav(byte[] b)
    {
        if (b.Length < 44 || !b.AsSpan(0, 4).SequenceEqual("RIFF"u8)) return null;
        int ch = BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(22)), rate = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(24)), bits = BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(34));
        if (bits != 16 || ch <= 0) return null;
        int data = Math.Min(BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(40)), b.Length - 44);
        var pcm = new short[data / 2 - (data / 2) % ch];
        Buffer.BlockCopy(b, 44, pcm, 0, pcm.Length * 2);
        return (pcm, ch, rate);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveFormatEx { public ushort wFormatTag, nChannels; public uint nSamplesPerSec, nAvgBytesPerSec; public ushort nBlockAlign, wBitsPerSample, cbSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHdr { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }

    [StructLayout(LayoutKind.Sequential)]
    struct MmTime { public uint wType; public uint u; public uint pad; }

    [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr hwo, int uDeviceID, ref WaveFormatEx pwfx, IntPtr dwCallback, IntPtr dwInstance, int fdwOpen);
    [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);
    [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr hwo, IntPtr pwh, int cbwh);
    [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr hwo, IntPtr pwh, int cbwh);
    [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr hwo);
    [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr hwo);
    [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr hwo);
    [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr hwo);
    [DllImport("winmm.dll")] static extern int waveOutGetPosition(IntPtr hwo, ref MmTime pmmt, int cbmmt);
    [DllImport("winmm.dll")] static extern int waveOutGetNumDevs();
}
