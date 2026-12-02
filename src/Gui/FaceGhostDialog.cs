using OotModStudio.Import.Swap;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

/// "Reduce face ghosting with DLSS…" (Import/Swap/FaceGhostFix.cs): the mod menu's item and the palette's command
/// open this for a mod (the working mod from the palette). It sits beside "Fit long hair over equipment" because it
/// is the same kind of thing: a player-wide fix written into one mod, from the game dump, with backups and an undo.
public sealed partial class MainForm
{
    internal const string FaceGhostText = FaceGhostFix.Title + "…";

    /// Opens the dialog for <paramref name="m"/> (null: the working mod).
    internal void ShowFaceGhostFix(LibraryMod? m)
    {
        var target = m != null ? ModWrites.For(_studio, m.Folder) : PeekWorkingMod();
        if (target == null) { Say("Choose a mod to work on first."); return; }
        using var d = new FaceGhostDialog(_studio, target, OpenModWriteAsync, Say, () => { RefreshMods(); RefreshInstallState(); });
        d.ShowDialog(this);
    }
}

/// The small window: what the fix does and costs, a switch per part (the best guess on, the eyelid-rim part off),
/// the mod it writes into, Apply and Remove.
public sealed class FaceGhostDialog : Form
{
    readonly Studio _studio;
    readonly ModTarget _mod;
    readonly Func<ModTarget, string, Task<ModWriteSession>> _open;
    readonly Action<string> _say;
    readonly Action _changed;
    readonly ComboBox _who = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 200 };
    readonly (FaceGhostParts Part, ToggleSwitch Switch)[] _parts;
    readonly Label _files = new() { Tag = "muted", AutoSize = true, UseMnemonic = false };
    readonly Label _status = new() { Tag = "muted", AutoSize = true, UseMnemonic = false };
    readonly Button _apply = new() { Text = "Apply", Tag = "primary", Width = 100, Height = 30 };
    readonly Button _remove = new() { Text = "Remove", Width = 100, Height = 30 };
    readonly Button _close = new() { Text = "Close", Width = 90, Height = 30, DialogResult = DialogResult.Cancel };
    bool _busy;

    public FaceGhostDialog(Studio studio, ModTarget mod, Func<ModTarget, string, Task<ModWriteSession>> open, Action<string> say, Action changed)
    {
        _studio = studio; _mod = mod; _open = open; _say = say; _changed = changed;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = FaceGhostFix.Title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.UiFont(9.5f);
        ClientSize = new Size(560, 430);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(14, 10, 14, 6), AutoScroll = true };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        int row = 0;
        void Wide(Control c)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            c.Margin = new Padding(0, 3, 0, 6);
            if (c is Label l) l.MaximumSize = new Size(520, 0);
            grid.Controls.Add(c, 0, row); grid.SetColumnSpan(c, 2); row++;
        }
        void Pair(Control left, Control right)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.Margin = new Padding(0, 4, 10, 4); right.Margin = new Padding(0, 4, 0, 4);
            grid.Controls.Add(left, 0, row); grid.Controls.Add(right, 1, row); row++;
        }

        Wide(new Label { Text = FaceGhostFix.Explain, AutoSize = true, UseMnemonic = false });
        _who.Items.AddRange(["Adult Link", "Child Link"]);
        _who.SelectedIndex = 0;
        Pair(new Label { Text = "Player", AutoSize = true, Font = Theme.Shared(Theme.FontKind.Ui, 9f, FontStyle.Bold) }, _who);
        _parts = [.. FaceGhostFix.Each(FaceGhostParts.All).Select(p => (p, new ToggleSwitch { AccessibleName = Label(p) }))];
        foreach (var (p, sw) in _parts)
        {
            sw.Checked = FaceGhostParts.Default.HasFlag(p);
            Pair(sw, new Label { Text = Label(p), AutoSize = true, UseMnemonic = false, MaximumSize = new Size(440, 0) });
        }
        Wide(new Label { Text = $"Writes into “{mod.Name}”", AutoSize = true, UseMnemonic = false, Font = Theme.Shared(Theme.FontKind.Ui, 9f, FontStyle.Bold) });
        Wide(_files);
        Wide(_status);
        grid.RowCount = row;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 6, 10, 6) };
        buttons.Controls.AddRange([_close, _apply, _remove]);
        Controls.Add(grid);
        Controls.Add(buttons);
        CancelButton = _close;
        AcceptButton = _apply;

        _who.SelectedIndexChanged += (_, _) => ShowState();
        _apply.Click += async (_, _) => await Run(undo: false);
        _remove.Click += async (_, _) => await Run(undo: true);
        Theme.Apply(this);
        ResumeLayout(true);
        ShowState();
    }

    static string Label(FaceGhostParts p) => p switch
    {
        FaceGhostParts.SkinScatter => "Skin scattering off (his skin lighting becomes slightly harder)",
        FaceGhostParts.PlayerHint => "Render his head as a character's, not the player's",
        FaceGhostParts.EyeLayers => "Eye layers as Zelda's (his eyes shine slightly differently)",
        _ => "Hide the soft eyelid layer (changes his eyelid rims; off unless the rest didn't help)",
    };

    bool Child => _who.SelectedIndex == 1;

    FaceGhostParts Chosen => _parts.Where(x => x.Switch.Checked).Aggregate(FaceGhostParts.None, (a, x) => a | x.Part);

    void ShowState()
    {
        try
        {
            var files = FaceGhostFix.FilesFor(_studio, _mod.Root, Child);
            _files.Text = "Model file(s): " + string.Join(", ", files.Select(Path.GetFileName));
            var rec = FaceGhostFix.Read(_mod.Root);
            var on = rec?.Files.Where(e => files.Contains(e.RomfsPath, StringComparer.OrdinalIgnoreCase)).ToList() ?? [];
            _status.Text = on.Count > 0 ? $"This mod has the fix now ({FaceGhostFix.Words(FaceGhostFix.Parse(on[0].Parts))})." : "This mod doesn't have the fix.";
            _remove.Enabled = rec != null && !_busy;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException) { _status.Text = e.Message; }
        _apply.Enabled = !_busy;
    }

    async Task Run(bool undo)
    {
        if (_busy) return;
        if (!undo && Chosen == FaceGhostParts.None) { _status.Text = "Turn on at least one part."; return; }
        _busy = true; ShowState();
        _status.Text = undo ? "Removing…" : "Applying…";
        ModWriteSession session;
        try { session = await _open(_mod, undo ? "removing the face ghosting fix" : "the face ghosting fix"); }
        catch (ModWriteRefusedException e) { _busy = false; _status.Text = e.Message; ShowState(); return; }
        FaceGhostResult? res = null;
        using (session)
        {
            bool child = Child; var parts = Chosen;
            try
            {
                res = await Task.Run(() => undo ? FaceGhostFix.Remove(_studio, session) : FaceGhostFix.Apply(_studio, session, child, parts));
                session.Commit();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
            {
                session.Fail();
                _status.Text = "Nothing was changed: " + e.Message;
            }
        }
        _busy = false;
        if (IsDisposed) return;
        ShowState();
        if (res == null) return;
        string summary = FaceGhostFix.Summary(res, _mod.Name);
        _status.Text = summary + (res.Written.Count > 0 ? (undo ? " Install (Ctrl+I) to take it out of the game." : " Install (Ctrl+I) to try it. If it makes no difference, remove it.") : "");
        _say(summary);
        if (res.Written.Count > 0) _changed();
    }
}
