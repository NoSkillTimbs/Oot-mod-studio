using OotModStudio.Games;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Gui.Modes;

/// Settings › "&lt;game&gt; settings": the install folders kept for one of the other games (N64 and 3DS; modes.json),
/// each with a Remove button (SCAN-B2: the folders the startup look found for these games were added to the game's
/// list, but nothing could take one out again; the Switch game's targets have had Remove in Settings › Mods).
/// Ticking a folder to install into stays on the Mods tab; this list only shows what is kept and removes.
public sealed class ModeTargetsList : FlowLayoutPanel
{
    internal const string Title = "Install folders";
    internal const string Help = "The folders kept for this game: found on this PC by the studio, or added by you on the Mods tab. Tick the ones to install into on the Mods tab.";
    internal const string NoneText = "None kept yet. The studio adds the ones it finds each time it opens; \"Add install folder…\" on the Mods tab adds one by hand.";
    internal const string RemoveText = "Remove";

    /// Asked before a folder is removed (the window shows its Yes / No question); null: removed without asking.
    public Func<ModesConfig.SavedTarget, bool>? Confirm;
    /// A folder was removed from the settings given to <see cref="Fill"/>: the window saves them and tells the Mods tab.
    public event Action<ModesConfig.SavedTarget>? Removed;

    GameMode? _game;
    ModesConfig? _modes;
    StudioConfig? _cfg;

    public ModeTargetsList()
    {
        FlowDirection = FlowDirection.TopDown;
        WrapContents = false;
        AutoSize = true;
        Dock = DockStyle.Top;
        Padding = new Padding(0, 6, 0, 4);
    }

    /// One row's text: "Azahar USA  [CtrEmulator]  C:\…\load\mods\0004000000033500   · found on this PC, not ticked".
    internal static string RowText(ModesConfig.SavedTarget t, bool ticked) =>
        $"{t.Name}  [{t.Kind}]  {t.Folder}   · {(t.AutoAdded ? "found on this PC" : "added by hand")}, {(ticked ? "ticked" : "not ticked")}";

    /// The kept folders of <paramref name="game"/>, in the order they were added.
    internal static List<ModesConfig.SavedTarget> Kept(GameMode game, ModesConfig modes) =>
        modes.Targets.Where(t => t.Mode.Equals(game.Id, StringComparison.OrdinalIgnoreCase)).ToList();

    static bool Ticked(ModesConfig modes, ModesConfig.SavedTarget t) =>
        modes.EnabledTargets.GetValueOrDefault(t.Mode)?.Any(f => !string.IsNullOrWhiteSpace(f) && PathsEqual.Same(f, t.Folder)) == true;

    /// Lists the folders kept for <paramref name="game"/> (again: call it when they may have changed).
    public void Fill(GameMode game, ModesConfig modes, StudioConfig cfg)
    {
        _game = game; _modes = modes; _cfg = cfg;
        var rows = new List<Control>
        {
            new Label { Text = Title, AutoSize = true, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) },
            new Label { Text = Help, AutoSize = true, UseMnemonic = false, Tag = "muted" },
        };
        var kept = Kept(game, modes);
        foreach (var t in kept)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 2, 0, 0) };
            var remove = new Button { Text = RemoveText, AutoSize = true, AccessibleName = $"Remove {t.Name}" };
            remove.Click += (_, _) => Remove(t);
            row.Controls.AddRange([new Label { Text = RowText(t, Ticked(modes, t)), AutoSize = true, Padding = new Padding(0, 5, 6, 0), UseMnemonic = false }, remove]);
            rows.Add(row);
        }
        if (kept.Count == 0) rows.Add(new Label { Text = NoneText, AutoSize = true, UseMnemonic = false, Tag = "muted" });
        Ui.Replace(this, rows);
        Wrap();
    }

    /// The help lines wrap at the list's width (they are longer than a narrow window).
    void Wrap()
    {
        int width = ClientSize.Width - Padding.Horizontal;
        if (width <= 0) return;
        foreach (var l in Controls.OfType<Label>().Where(l => l.Tag as string == "muted"))
            if (l.MaximumSize.Width != width) l.MaximumSize = new Size(width, 0);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        Wrap();
    }

    /// Remove: asks, takes the folder out (TargetAutoscan.RemoveMode: the look doesn't add it again), tells the
    /// window and lists what is left.
    internal void Remove(ModesConfig.SavedTarget t)
    {
        if (_game == null || _modes == null || _cfg == null) return;
        if (Confirm != null && !Confirm(t)) return;
        if (!TargetAutoscan.RemoveMode(_modes, _cfg, t)) return;
        Removed?.Invoke(t);
        Fill(_game, _modes, _cfg);
    }
}
