using OotModStudio.Games;
using OotModStudio.Gui.Modes;
using OotModStudio.Mods;

namespace OotModStudio.Gui;

// Settings per game. The Switch game keeps its cards (dump, romfs, RESTBL data, Switch Toolbox, mod library, emulator
// targets, tool updates). N64 Ocarina of Time / Majora's Mask and the 3DS games each get their own card instead: where
// that game's files are, and which emulator, port or recompilation it runs on (plus that program's folder). They are
// kept per game in modes.json (ModesConfig.GameFiles / Runtime / RuntimeFolder), so the Switch .nup is never used as
// another game's files. Hook: BuildSettingsTab builds the cards; ShowGame calls ApplyGameToSettings. The Switch game's
// Game update card comes with the Tool updates card (BuildToolUpdatesCard), so it shows and hides with the Switch cards.
// OWNER: C
public sealed partial class MainForm
{
    readonly List<Control> _switchSettings = [];
    Control? _modeSettings;
    CardPanel? _modeCard;
    readonly TextBox _gFile = new() { Width = 700 }, _gRuntimeDir = new() { Width = 700 };
    readonly ComboBox _gRuntime = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 560 };
    readonly Label _gRuntimeHelp = new() { AutoSize = true, Tag = "muted" };
    Label? _gFileTitle, _gFileHelp;
    bool _gLoading;
    /// The game's kept install folders, each with Remove (SCAN-B2).
    readonly ModeTargetsList _gTargets = new();

    /// A card with the gap below it, so hiding the card hides its gap too.
    static Panel Spaced(Control card)
    {
        var p = new Panel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 14) };
        card.Dock = DockStyle.Top;
        p.Controls.Add(card);
        return p;
    }

    Control BuildModeSettingsCard()
    {
        var card = _modeCard = Card("Game settings", "Where this game's files are and what it is played on. Each game keeps its own.");
        var fileRow = PathRow("Game files", "", _gFile, BrowseGameFile, p => File.Exists(p) || Directory.Exists(p));
        // PathRow's labels are its first two: they say what this game's files are
        var labels = fileRow.Controls.OfType<Label>().Where(l => l.Tag as string != "good" && l.AutoSize).ToList();
        _gFileTitle = labels.ElementAtOrDefault(0); _gFileHelp = labels.ElementAtOrDefault(1);

        var runRow = RunsOnRow(_gRuntime, _gRuntimeHelp);

        var dirRow = PathRow("Its folder (optional)", "Where that program is (the folder with its .exe; for Luma3DS the SD card). Found automatically when empty.",
                             _gRuntimeDir, () => PickFolder("Emulator / port / recomp folder", _gRuntimeDir.Text), Directory.Exists);

        // the install folders kept for this game (found by the startup look, or added on the Mods tab), with Remove
        _gTargets.Confirm = t => MessageBox.Show(this, RemoveTargetQuestion(t.Name), "Remove target", MessageBoxButtons.YesNo) == DialogResult.Yes;
        _gTargets.Removed += ModeTargetRemoved;
        // shown again whenever the card comes into view: the Mods tab adds and ticks folders too
        _gTargets.VisibleChanged += (_, _) => { if (_gTargets.Visible && !_gLoading) RefreshModeTargets(); };

        Stack(card.Body, fileRow, runRow, dirRow, _gTargets);
        _gFile.TextChanged += (_, _) => { if (!_gFile.Focused) SaveGameSettings(); };
        _gFile.Leave += (_, _) => SaveGameSettings();
        _gRuntimeDir.TextChanged += (_, _) => { if (!_gRuntimeDir.Focused) SaveGameSettings(); };
        _gRuntimeDir.Leave += (_, _) => SaveGameSettings();
        _gRuntime.SelectedIndexChanged += (_, _) => SaveGameSettings();
        return card;
    }

    /// The "Runs on" row: its title, the help line, the list of programs and the chosen one's help ("LayeredFS: …").
    /// Laid out like Settings' PathRow, from the parts' own heights on every layout (it was in pixels at 100%: at 144
    /// dpi the chosen one's help ran into the next row's title): the title, the help wrapping at the row's width,
    /// half a line, the list (at most the row's width), then the chosen one's help, also wrapping; the row is as tall
    /// as that stack.
    internal static Panel RunsOnRow(ComboBox runtime, Label runtimeHelp)
    {
        var p = new Panel { Dock = DockStyle.Top, Height = 78 };
        var head = new Label { Text = "Runs on", AutoSize = true, UseMnemonic = false, Font = Theme.UiFont(9.5f, FontStyle.Bold) };
        var note = new Label { Text = "The emulator, PC port or recompilation you play it with. Its install folders come first on the Mods tab.", AutoSize = true, UseMnemonic = false, Tag = "muted" };
        runtimeHelp.AutoSize = true;
        runtimeHelp.UseMnemonic = false;
        p.Controls.AddRange([head, note, runtime, runtimeHelp]);
        bool laying = false;
        void Lay()
        {
            if (laying || p.ClientSize.Width <= 0) return;
            laying = true;
            try
            {
                int s = Shell2.Metrics.S(p), width = p.ClientSize.Width;
                var wrap = new Size(width, 0);
                foreach (var l in new[] { note, runtimeHelp }) if (l.MaximumSize != wrap) l.MaximumSize = wrap;
                head.Location = Point.Empty;
                note.Location = new Point(0, head.Bottom);
                int y = note.Bottom + s / 2;
                int listWidth = Math.Min(Shell2.Metrics.Lines(p, 33), width);   // 560 at 100% (33 lines of 9.5 pt), at most the row
                if (runtime.Width != listWidth) runtime.Width = listWidth;
                runtime.Location = new Point(0, y);
                y = runtime.Bottom;
                bool helped = runtimeHelp.Text.Length > 0;   // (Visible says false while the tab isn't shown)
                if (runtimeHelp.Visible != helped) runtimeHelp.Visible = helped;
                if (helped) { runtimeHelp.Location = new Point(0, y + s / 4); y = runtimeHelp.Bottom; }
                int h = y + s / 2;
                if (p.Height != h) p.Height = h;
            }
            finally { laying = false; }
        }
        p.Layout += (_, _) => Lay();
        runtimeHelp.TextChanged += (_, _) => p.PerformLayout();   // another program chosen: another help line
        return p;
    }

    /// Settings > Game update (Switch game): opens the Game update window, which checks the mods against a newer game
    /// version and fixes them. It was finished but nothing in the window opened it.
    internal static Control BuildGameUpdateCard(Action open)
    {
        var card = Card("Game update", "After the game updates, check your mods against the new version and fix what changed.");
        Stack(card.Body,
            Row(Btn("Check mods for a game update…", (_, _) => open())),
            Muted("Shows what changed and the fixes for each mod, with a dry run first. Every file is backed up before a fix, and nothing is installed until you choose to.", 40));
        return card;
    }

    void OpenGameUpdate()
    {
        // the window reads the game dump and the size-table data; without them it can't compare anything
        if (!_studio.HasGame) { NeedSetup(Shell2.SetupItem.SizeTable, "Game update needs the size-table data first."); return; }
        SaveModInfoFields();   // a fix rewrites mod.json: what was typed in the Mods details goes in first
        using (var dialog = new GameUpdateDialog(_studio)) dialog.ShowDialog(this);
        // it may have fixed mods, switched the game dump or installed: show what is there now
        _studio.ResetLibrary();
        RefreshSettings();
        RefreshMods();
    }

    /// Lists the open game's kept install folders again (after a look, a removal, a change on the Mods tab).
    void RefreshModeTargets()
    {
        if (_modesCfg == null || _game == GameModes.SwitchOot || _gTargets.IsDisposed) return;
        _gTargets.Fill(_game, _modesCfg, _cfg);
    }

    /// A kept install folder was removed from the game's list: both settings files are saved (the folder is on the
    /// removed list in config.json, so the look doesn't add it again), and the Mods tab lists its targets again.
    void ModeTargetRemoved(ModesConfig.SavedTarget t)
    {
        try { _modesCfg.Save(); _cfg.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("Couldn't save the game's settings: " + e.Message); return; }
        Log(ModeTargetRemovedLine(t));
        _modes?.SettingsChanged();
    }

    /// The log line for a removed install folder of another game.
    internal static string ModeTargetRemovedLine(ModesConfig.SavedTarget t) =>
        $"Removed install folder {t.Name} ({(GameModes.Get(t.Mode) is { } g ? ModesPanel.ShortTitle(g) : t.Mode)}): {t.Folder}. Files already installed there stay.";

    string? BrowseGameFile()
    {
        var kind = GameRuntimes.FileKind(_game);
        return kind.Folder ? PickFolder(kind.Label, _gFile.Text) : PickFile(kind.Filter);
    }

    sealed record RuntimeItem(GameRuntime R) { public override string ToString() => R.Name; }

    /// Shows the open game's settings: the Switch cards for the Switch game, the game's own card for any other.
    void ApplyGameToSettings()
    {
        if (_modeSettings == null || _modesCfg == null) return;
        bool sw = _game == GameModes.SwitchOot;
        foreach (var c in _switchSettings) c.Visible = sw;
        _modeSettings.Visible = !sw;
        if (sw) return;
        _gLoading = true;
        try
        {
            if (_modeCard?.Controls.OfType<Label>().FirstOrDefault(l => l.Tag as string == "gold") is { } title) title.Text = $"{ModesPanel.ShortTitle(_game)} settings";
            var kind = GameRuntimes.FileKind(_game);
            if (_gFileTitle != null) _gFileTitle.Text = kind.Label;
            if (_gFileHelp != null) _gFileHelp.Text = kind.Help;
            _gFile.Text = _modesCfg.GameFiles.GetValueOrDefault(_game.Id) ?? "";
            _gRuntime.Items.Clear();
            foreach (var r in GameRuntimes.For(_game)) _gRuntime.Items.Add(new RuntimeItem(r));
            var pick = _modesCfg.RuntimeOf(_game);
            _gRuntime.SelectedItem = _gRuntime.Items.Cast<RuntimeItem>().FirstOrDefault(i => i.R.Id == pick.Id);
            _gRuntimeHelp.Text = pick.Help;
            _gRuntimeDir.Text = _modesCfg.RuntimeFolder.GetValueOrDefault(_game.Id) ?? "";
            RefreshModeTargets();
        }
        finally { _gLoading = false; }
    }

    void SaveGameSettings()
    {
        if (_gLoading || _modesCfg == null || _game == GameModes.SwitchOot) return;
        static void Put(Dictionary<string, string> d, string key, string text)
        {
            if (text.Trim().Length > 0) d[key] = text.Trim(); else d.Remove(key);
        }
        string id = _game.Id;
        string before = $"{_modesCfg.GameFiles.GetValueOrDefault(id)}|{_modesCfg.Runtime.GetValueOrDefault(id)}|{_modesCfg.RuntimeFolder.GetValueOrDefault(id)}";
        Put(_modesCfg.GameFiles, id, _gFile.Text);
        if (_gRuntime.SelectedItem is RuntimeItem ri) { _modesCfg.Runtime[id] = ri.R.Id; _gRuntimeHelp.Text = ri.R.Help; }
        Put(_modesCfg.RuntimeFolder, id, _gRuntimeDir.Text);
        string after = $"{_modesCfg.GameFiles.GetValueOrDefault(id)}|{_modesCfg.Runtime.GetValueOrDefault(id)}|{_modesCfg.RuntimeFolder.GetValueOrDefault(id)}";
        if (before == after) return;
        try { _modesCfg.Save(); } catch (IOException e) { Say("Couldn't save the game's settings: " + e.Message); return; }
        Log($"{ModesPanel.ShortTitle(_game)} settings saved.");
        _modes?.SettingsChanged();
    }
}
