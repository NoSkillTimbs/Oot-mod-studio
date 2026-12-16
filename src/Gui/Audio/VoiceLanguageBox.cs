using OotModStudio.Gui.Shell2;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Gui.Audio;

/// The small folding box over the sound list: one switch per voice language. The app language's own are always on;
/// the others are listed only when switched on. Written in the app's language.
public sealed class VoiceLanguageBox : Panel
{
    readonly Button _head = new() { UseMnemonic = false, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft };
    readonly List<(string Code, CheckBox Box)> _boxes = [];
    // one set for every box (Characters › Audio and the Audio tab show the same languages)
    static readonly HashSet<string> _extra = new(StringComparer.Ordinal);
    static event Action? Shared;
    bool _open, _syncing;

    /// A switch was turned, the app language changed, or the box opened or closed.
    public event Action? Changed;
    /// The user turned a switch: the extra languages to remember.
    public event Action<IReadOnlyCollection<string>>? ExtraChanged;

    public VoiceLanguageBox()
    {
        _head.Click += (_, _) => { _open = !_open; Sync(); };
        Controls.Add(_head);
        foreach (var code in VoiceLanguages.All)
        {
            var box = new CheckBox { AutoSize = false, UseMnemonic = false, Visible = false };
            box.CheckedChanged += (_, _) =>
            {
                if (_syncing) return;
                if (box.Checked) _extra.Add(code); else _extra.Remove(code);
                ExtraChanged?.Invoke(_extra);
                Shared?.Invoke();
            };
            _boxes.Add((code, box));
            Controls.Add(box);
        }
        Loc.Changed += Sync;
        Shared += Sync;
        Sync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Loc.Changed -= Sync; Shared -= Sync; }
        base.Dispose(disposing);
    }

    public bool Open { get => _open; set { _open = value; Sync(); } }

    /// The remembered extra languages.
    public void SetExtra(IEnumerable<string>? codes)
    {
        _extra.Clear();
        _extra.UnionWith(codes ?? []);
        Sync();
    }

    void Sync()
    {
        if (IsDisposed) return;
        var own = VoiceLanguages.Of(Loc.Current);
        VoiceLanguages.Show(own.Concat(_extra));
        _syncing = true;
        _head.Text = $"{(_open ? "▾" : "▸")} {VoiceLanguages.Title(Loc.Current)}";
        foreach (var (code, box) in _boxes)
        {
            box.Text = VoiceLanguages.Name(code, Loc.Current);
            box.Checked = own.Contains(code) || _extra.Contains(code);
            box.Enabled = !own.Contains(code);
            box.Visible = _open;
        }
        _syncing = false;
        Changed?.Invoke();
    }

    /// Lays the box out at this width and says how tall it is.
    public int HeightFor(int width)
    {
        int row = Metrics.Lines(this, 1.6), s = Metrics.S(this);
        int cell = _boxes.Max(b => TextRenderer.MeasureText(b.Box.Text, b.Box.Font).Width) + 2 * Metrics.L(this);
        int across = Math.Max(1, width / cell);
        _head.SetBounds(0, 0, Math.Min(width, TextRenderer.MeasureText(_head.Text, _head.Font).Width + 2 * Metrics.L(this)), row);
        if (!_open) return row;
        for (int i = 0; i < _boxes.Count; i++)
            _boxes[i].Box.SetBounds(i % across * (width / across), row + s / 2 + i / across * row, width / across, row);
        return row + s / 2 + (_boxes.Count + across - 1) / across * row;
    }
}
