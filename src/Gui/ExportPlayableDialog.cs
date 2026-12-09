using OotModStudio.Catalog;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Restbl;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

/// "Export as playable mod…": one playable character (a player swap in a library mod, or a character to swap in
/// now) written as a standalone mod with its own RESTBL, laid out for Eden/Lichii/yuzu, Ryujinx or as a .zip
/// (<see cref="StandaloneExport"/>). The work runs off the UI thread; the window shows its progress and the checks.
public sealed class ExportPlayableDialog : Form
{
    readonly Studio _studio;
    readonly RadioButton _fromMod = new() { Text = "A swap mod in the library", AutoSize = true, Checked = true };
    readonly ComboBox _mods = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly RadioButton _fromActor = new() { Text = "Build a new swap of a character", AutoSize = true };
    readonly ComboBox _actors = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly ComboBox _age = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly CheckBox _cutscenes = new() { Text = "Refit Link's cutscenes onto the character (slow: several minutes)", AutoSize = true, Checked = true };
    readonly CheckBox _npcShowsLink = new() { Text = "The character's own NPC shows Link (as Playable Zelda and Malon do)", AutoSize = true };
    readonly TextBox _name = new() { Dock = DockStyle.Fill, PlaceholderText = "Playable <character>" };
    readonly TextBox _author = new() { Dock = DockStyle.Fill };
    readonly TextBox _modVersion = new() { Dock = DockStyle.Fill, Text = "1.0" };
    readonly ComboBox _layout = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    readonly ComboBox _gameVersion = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 140 };
    readonly ComboBox _dest = new() { DropDownStyle = ComboBoxStyle.DropDown, Dock = DockStyle.Fill };
    readonly Button _browse = new() { Text = "Browse…", AutoSize = true };
    readonly CheckBox _npcSwaps = new() { Text = "Include the mod's NPC swaps (a character showing Link)", AutoSize = true, Checked = true };
    readonly CheckBox _otherFiles = new() { Text = "Include the mod's other files (not part of a swap)", AutoSize = true };
    readonly Label _where = new() { Tag = "muted", AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true };
    readonly Label _clash = new() { Tag = "warn", AutoSize = false, Dock = DockStyle.Fill };
    readonly MagicMeter _bar = new() { Dock = DockStyle.Fill, Height = 14 };   // the magic meter, as every other loading bar
    readonly Label _status = new() { Tag = "muted", AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true };
    readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, WordWrap = true };
    readonly Button _export = new() { Text = "Export", Tag = "primary", Width = 110, Height = 30 };
    readonly Button _close = new() { Text = "Close", Width = 90, Height = 30, DialogResult = DialogResult.Cancel };
    bool _running;
    CancellationTokenSource? _cts;
    bool _closeWhenDone;

    /// Opens the window (modal) with <paramref name="mod"/> chosen when it is given.
    public static void ShowFor(IWin32Window owner, Studio studio, LibraryMod? mod = null)
    {
        using var d = new ExportPlayableDialog(studio, mod);
        d.ShowDialog(owner);
    }

    sealed record ModItem(LibraryMod Mod) { public override string ToString() => Mod.Info.Name is { Length: > 0 } n && n != Mod.Name ? $"{Mod.Name}  ({n})" : Mod.Name; }
    sealed record LayoutItem(ExportLayout Layout, string Text) { public override string ToString() => Text; }
    sealed record VersionItem(int Version) { public override string ToString() => GameData.VersionName(Version); }

    public ExportPlayableDialog(Studio studio, LibraryMod? mod = null)
    {
        _studio = studio;
        // scaled by DPI (UI-PROTOTYPE-SPEC.md section 6): laid out at 96 dpi, scaled once on a bigger screen
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Export as playable mod";
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false; ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.UiFont(9.5f);
        ClientSize = new Size(720, 700);
        MinimumSize = new Size(620, 600);

        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Padding = new Padding(14, 10, 14, 10), AutoScroll = false };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        int row = 0;
        // a row of a label and a box (or a tick box) is as tall as what is in it, at any DPI and font
        void Row(string label, Control c, Control? extra = null)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Font = Theme.Shared(Theme.FontKind.Ui, 9f, FontStyle.Bold) }, 0, row);
            c.Margin = new Padding(0, 4, 6, 4);
            grid.Controls.Add(c, 1, row);
            if (extra != null) { extra.Margin = new Padding(0, 3, 0, 3); grid.Controls.Add(extra, 2, row); }
            else grid.SetColumnSpan(c, 2);
            row++;
        }
        void Wide(Control c, int height = 0)
        {
            grid.RowStyles.Add(height == 0 ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Absolute, height));
            c.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(c, 0, row);
            grid.SetColumnSpan(c, 3);
            row++;
        }

        var intro = new Label
        {
            Tag = "muted", Dock = DockStyle.Fill,
            Text = "Writes one playable character as a mod that runs on its own in an emulator's mod folder (or a recomp's), like Playable Zelda and " +
                   "Playable Malon: only the swap's files and its own RESTBL. Your library and the studio's installs are not changed.",
        };
        Wide(intro, 44);
        Wide(_fromMod);
        Row("Mod", _mods);
        Wide(_fromActor);
        var agePanel = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        agePanel.Controls.Add(_age);
        Row("Character", _actors, agePanel);
        Wide(Indent(_cutscenes));
        Wide(Indent(_npcShowsLink));
        Row("Name", _name);
        Row("Author", _author);
        Row("Mod version", _modVersion);
        Row("Game version", _gameVersion);
        Row("Layout", _layout);
        Row("Destination", _dest, _browse);
        Wide(_where, 22);
        Wide(_npcSwaps);
        Wide(_otherFiles);
        Wide(_clash, 50);
        Wide(_bar, 18);
        Wide(_status, 22);
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _log.Margin = new Padding(0, 2, 0, 2);
        grid.Controls.Add(_log, 0, row); grid.SetColumnSpan(_log, 3); row++;
        grid.RowCount = row;

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 46, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10, 6, 10, 6) };
        buttons.Controls.AddRange([_close, _export]);
        // the rows scroll when the window is shorter than they are (a 1366×768 screen); the buttons stay below them
        _grid = grid;
        _body.Controls.Add(grid);
        _body.Layout += (_, _) =>
        {
            var min = new Size(0, RowsHeight());
            if (_body.AutoScrollMinSize != min) _body.AutoScrollMinSize = min;
        };
        Controls.Add(_body);
        Controls.Add(buttons);
        CancelButton = _close;

        // ---- choices
        try
        {
            foreach (var m in studio.Library.Mods) _mods.Items.Add(new ModItem(m));
        }
        catch (Exception e) { _log.AppendText($"Couldn't read the library: {e.Message}\r\n"); }
        if (mod != null) _mods.SelectedItem = _mods.Items.Cast<ModItem>().FirstOrDefault(i => i.Mod.Folder.Equals(mod.Folder, StringComparison.OrdinalIgnoreCase));
        if (_mods.SelectedIndex < 0 && _mods.Items.Count > 0) _mods.SelectedIndex = 0;
        if (_mods.Items.Count == 0) { _fromActor.Checked = true; _fromMod.Enabled = false; }
        _age.Items.AddRange(["Young Link", "Adult Link"]);
        _age.SelectedIndex = 0;
        _layout.Items.AddRange([
            new LayoutItem(ExportLayout.Eden, "Eden / Lichii / yuzu folder  (<Name>\\romfs in load\\" + StandaloneExport.TitleId + ")"),
            new LayoutItem(ExportLayout.Ryujinx, "Ryujinx folder  (mods\\contents\\" + StandaloneExport.TitleId + "\\<Name>\\romfs)"),
            new LayoutItem(ExportLayout.Zip, "A .zip to share  (<Name>\\romfs inside)"),
        ]);
        _layout.SelectedIndex = 2;
        try
        {
            if (studio.HasGame)
            {
                foreach (var v in studio.Game.Versions) _gameVersion.Items.Add(new VersionItem(v));
                _gameVersion.SelectedItem = _gameVersion.Items.Cast<VersionItem>().FirstOrDefault(i => i.Version == studio.Version);
            }
        }
        catch (Exception e) { _log.AppendText($"Couldn't read the RESTBL data: {e.Message}\r\n"); }
        if (_gameVersion.SelectedIndex < 0 && _gameVersion.Items.Count > 0) _gameVersion.SelectedIndex = 0;
        // quick picks: the install folders from Settings and the emulators found on this PC (nothing is written until Export)
        foreach (var t in studio.Config.Targets.Where(t => !string.IsNullOrWhiteSpace(t.Path))) _dest.Items.Add(t.Path);
        foreach (var emu in new[] { "lichii", "eden", "yuzu", "suyu", "sudachi", "citron" })
        {
            var p = DeployTarget.GameFolderFor(TargetLayout.Eden, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), emu));
            if (Directory.Exists(Path.GetDirectoryName(p)!) && !_dest.Items.Contains(p)) _dest.Items.Add(p);
        }
        var ryu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ryujinx");
        if (Directory.Exists(ryu)) _dest.Items.Add(DeployTarget.GameFolderFor(TargetLayout.Ryujinx, ryu));
        _dest.Text = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        _fromMod.CheckedChanged += (_, _) => SourceChanged();
        _fromActor.CheckedChanged += (_, _) => SourceChanged();
        _actors.TextChanged += (_, _) => { if (_fromActor.Checked && _actors.Text.Length > 0) _name.PlaceholderText = StandaloneExport.DefaultName(ModelSwap.NameOf(_actors.Text.Trim())); };
        _layout.SelectedIndexChanged += (_, _) => DestChanged();
        _dest.TextChanged += (_, _) => DestChanged();
        _name.TextChanged += (_, _) => DestChanged();
        _browse.Click += (_, _) => Browse();
        _export.Click += async (_, _) => await RunExport();
        _close.Click += (_, _) => { if (_running) StopExport(thenClose: false); };
        FormClosing += (_, e) => { if (_running) { e.Cancel = true; StopExport(thenClose: true); } };

        Theme.Apply(this);
        SourceChanged();
        DestChanged();
        ResumeLayout(false);
        PerformLayout();
        LoadActors();
    }

    readonly Panel _body = new() { Dock = DockStyle.Fill, AutoScroll = true };
    readonly TableLayoutPanel _grid;

    /// How tall the rows want to be: what is in them, and six lines for the log.
    int RowsHeight() =>
        _grid.GetPreferredSize(new Size(Math.Max(1, _body.ClientSize.Width), 0)).Height + 5 * TextRenderer.MeasureText("Ag", _log.Font).Height;

    /// Never bigger than the work area it opens on (at most 90% of it, as the import screen): the rows scroll and
    /// Export and Close stay on screen. Called when the window opens and after a DPI change.
    internal void FitTo(Rectangle workArea)
    {
        var (size, min) = ImportScreen.ClampSize(Size, MinimumSize, workArea);
        MinimumSize = min;
        Size = size;
        if (StartPosition != FormStartPosition.Manual && !workArea.Contains(Bounds))
            Location = new Point(Math.Clamp(Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width)), Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height)));
    }

    protected override void OnLoad(EventArgs e)
    {
        // before the base centres the window, so it centres the clamped size
        FitTo(Screen.FromControl(Owner ?? (Control)this).WorkingArea);
        base.OnLoad(e);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        FitTo(Screen.FromControl(this).WorkingArea);
    }

    static Control Indent(Control c) { c.Margin = new Padding(24, 2, 0, 2); return c; }

    /// Fills the character list from the game's actors (the index is built in the background once per dump).
    async void LoadActors()
    {
        if (_studio.Vanilla == null) { _fromActor.Enabled = false; _log.AppendText("Set the game dump in Settings to export.\r\n"); return; }
        try
        {
            var idx = await ActorIndex.ForAsync(_studio);
            if (IsDisposed) return;
            var names = idx.Actors.Values.Where(a => a.ModelPath != null && a.Name.StartsWith("Npc_", StringComparison.Ordinal)).Select(a => a.Name).Order(StringComparer.Ordinal).ToArray();
            _actors.BeginUpdate();
            _actors.Items.AddRange(names);
            _actors.EndUpdate();
        }
        catch (Exception e) { if (!IsDisposed) _log.AppendText($"Couldn't read the game's actors: {e.Message}\r\n"); }
    }

    void SourceChanged()
    {
        bool mod = _fromMod.Checked;
        _mods.Enabled = mod && !_running;
        _actors.Enabled = _age.Enabled = _cutscenes.Enabled = _npcShowsLink.Enabled = !mod && !_running;
        _otherFiles.Enabled = _npcSwaps.Enabled = mod && !_running;
        _name.PlaceholderText = mod ? "Playable <character> (worked out from the mod)" : _actors.Text.Length > 0 ? StandaloneExport.DefaultName(ModelSwap.NameOf(_actors.Text.Trim())) : "Playable <character>";
    }

    ExportLayout ChosenLayout => (_layout.SelectedItem as LayoutItem)?.Layout ?? ExportLayout.Zip;
    string NameOrDefault => _name.Text.Trim().Length > 0 ? _name.Text.Trim() : _fromActor.Checked && _actors.Text.Trim().Length > 0 ? StandaloneExport.DefaultName(ModelSwap.NameOf(_actors.Text.Trim())) : "Playable character";

    /// Says where the mod will land and which mods already there would clash with it.
    void DestChanged()
    {
        string dest = _dest.Text.Trim();
        _clash.Text = "";
        if (dest.Length == 0) { _where.Text = "Pick a destination."; return; }
        try
        {
            if (ChosenLayout == ExportLayout.Zip) { _where.Text = "Writes " + StandaloneExport.ZipFor(dest, NameOrDefault); return; }
            string folder = StandaloneExport.ModFolderFor(ChosenLayout, dest, NameOrDefault);
            _where.Text = "Writes " + folder + Path.DirectorySeparatorChar + "romfs";
            if (Directory.Exists(folder) && !StandaloneExport.IsEarlierExport(folder))
                _clash.Text = $"'{Path.GetFileName(folder)}' already exists there and wasn't made by this export: pick another name.";
            else
            {
                // without the file list yet, only the RESTBL clash can be told; the export repeats this with its files
                var clashes = StandaloneExport.Clashes(Path.GetDirectoryName(folder)!, Path.GetFileName(folder), []);
                _clash.Text = clashes.Count == 0 ? "" : string.Join("  ", clashes.Take(2)) + (clashes.Count > 2 ? $"  (+{clashes.Count - 2} more)" : "");
            }
        }
        catch (Exception e) { _where.Text = e.Message; }
    }

    void Browse()
    {
        if (ChosenLayout == ExportLayout.Zip)
        {
            using var d = new SaveFileDialog { Title = "Export the playable mod as", Filter = "Zip|*.zip", FileName = ModLibrary.SafeName(NameOrDefault) + ".zip", OverwritePrompt = true };
            if (d.ShowDialog(this) == DialogResult.OK) _dest.Text = d.FileName;
            return;
        }
        using var f = new FolderBrowserDialog
        {
            Description = ChosenLayout == ExportLayout.Ryujinx
                ? $"The Ryujinx folder, or its mods\\contents\\{StandaloneExport.TitleId} folder (the mod goes in <Name>\\romfs there)"
                : $"The emulator's load\\{StandaloneExport.TitleId} folder, or any folder (the mod goes in <Name>\\romfs there)",
            UseDescriptionForTitle = true,
        };
        if (Directory.Exists(_dest.Text.Trim())) f.SelectedPath = _dest.Text.Trim();
        if (f.ShowDialog(this) == DialogResult.OK) _dest.Text = f.SelectedPath;
    }

    internal void SetRunning(bool on)
    {
        _running = on;
        if (on) { _cts?.Dispose(); _cts = new CancellationTokenSource(); _closeWhenDone = false; }
        foreach (Control c in new Control[] { _fromMod, _fromActor, _name, _author, _modVersion, _layout, _gameVersion, _dest, _browse, _export }) c.Enabled = !on;
        if (!_mods.Items.Cast<object>().Any()) _fromMod.Enabled = false;
        // while exporting the button stops the export instead of closing the window (Esc presses it too)
        _close.Text = on ? "Cancel" : "Close";
        _close.DialogResult = on ? DialogResult.None : DialogResult.Cancel;
        _close.Enabled = true;
        SourceChanged();
    }

    void Say(string s) { _log.AppendText(s.Replace("\n", "\r\n").TrimEnd() + "\r\n"); }

    async Task RunExport()
    {
        if (_studio.Vanilla == null) { Say("Set the game dump in Settings first."); return; }
        string dest = _dest.Text.Trim();
        if (dest.Length == 0) { Say("Pick a destination."); return; }
        LibraryMod? mod = _fromMod.Checked ? (_mods.SelectedItem as ModItem)?.Mod : null;
        string actor = _actors.Text.Trim();
        if (_fromMod.Checked && mod == null) { Say("Pick a mod."); return; }
        if (_fromActor.Checked && (actor.Length == 0 || !_studio.Vanilla.Exists(ResourcePaths.ActorPack(actor)))) { Say($"'{actor}' isn't a game actor (pick one from the list)."); return; }
        var kind = _age.SelectedIndex == 1 ? PlayerKind.Adult : PlayerKind.Child;
        var o = new StandaloneExportOptions
        {
            Name = _name.Text.Trim().Length > 0 ? _name.Text.Trim() : _fromActor.Checked ? NameOrDefault : null,
            Author = _author.Text, ModVersion = _modVersion.Text, Layout = ChosenLayout, Destination = dest,
            GameVersion = (_gameVersion.SelectedItem as VersionItem)?.Version,
            IncludeCharacterSwaps = _fromActor.Checked || _npcSwaps.Checked, IncludeOtherFiles = _fromMod.Checked && _otherFiles.Checked,
        };
        bool cutscenes = _cutscenes.Checked, npcShowsLink = _npcShowsLink.Checked;
        SetRunning(true);
        var token = _cts!.Token;
        _bar.State = MagicMeter.MeterState.Running; _bar.Snap(0);
        _log.Clear();
        void Progress(double frac, string step)
        {
            if (IsDisposed) return;
            // once Cancel is pressed the status keeps saying so ("Stopping…") instead of the step
            BeginInvoke(() => { _bar.Value = Math.Clamp(frac, 0, 1); if (!token.IsCancellationRequested) _status.Text = step; });
        }
        try
        {
            Func<List<string>, IProgress<(double Fraction, string File)>, string>? build = mod != null ? null : (lines, p) =>
            {
                lines.Add($"Building {actor} as {(kind == PlayerKind.Adult ? "Adult" : "Young")} Link in a temp folder{(cutscenes ? " (with cutscenes: this takes several minutes)" : "")}…");
                return StandaloneExport.BuildSwap(_studio, actor, kind, new SwapOptions { Cutscenes = cutscenes, Fit = FitPolicy.From(_studio.Config) }, npcShowsLink, lines, p, token);
            };
            // Cancel goes to the build and the export through the token: each stops before its next file
            var (res, log) = await Task.Run(() => Work(build, mod?.Folder, (root, p) => StandaloneExport.Export(_studio, root, o, p, token), Progress, token, SwapTempRoot));
            foreach (var l in log) Say(l);
            if (token.IsCancellationRequested) Say("Cancel came while the mod was being written, so it was finished rather than left half-written.");
            Say(res.Describe());
            Say(WhereItGoes(res.ZipPath, res.ModFolder, res.Name));
            _status.Text = res.Ok ? $"Exported {res.Name}: every check passed." : $"Exported {res.Name} with {res.Problems.Count} problem(s): see below.";
            _status.Tag = res.Ok ? "good" : "bad";
            _studio.Say($"Exported playable mod {res.Name} to {res.ZipPath ?? res.ModFolder} ({res.Files.Count} files{(res.Ok ? ", checks passed" : $", {res.Problems.Count} problem(s)")})");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Say("Export cancelled: nothing was written to the destination, and the temp files were removed.");
            _status.Text = "Export cancelled: nothing was written.";
            _status.Tag = "warn";
        }
        catch (Exception e)
        {
            Say("The export failed: " + e.Message);
            _status.Text = "The export failed.";
            _status.Tag = "bad";
        }
        finally
        {
            SetRunning(false);
            Theme.Apply(_status);
            _bar.Value = 1; _bar.State = MagicMeter.MeterState.Done;
            DestChanged();
        }
        if (_closeWhenDone && !IsDisposed) Close();   // the window was closed while stopping
    }

    /// Where the exported mod goes, in one plain sentence: a zip is unzipped into the emulator's game folder; a
    /// folder written into a game folder (…\&lt;title id&gt;\&lt;Name&gt;) is already where the emulator reads it; a folder
    /// written anywhere else goes inside one.
    internal static string WhereItGoes(string? zip, string? folder, string name)
    {
        if (zip != null || folder == null) return ModLibrary.WhereItGoes(ModLibrary.SafeName(name));
        string inside = Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder)) ?? "");
        string own = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return inside.Equals(DeployTarget.TitleId, StringComparison.OrdinalIgnoreCase)
            ? $"The emulator loads it from there ({own}\\romfs inside its folder for this game); restart the game to see it."
            : $"Put the “{own}” folder (the one holding romfs) inside the emulator's folder for this game, for example …\\load\\{DeployTarget.TitleId}\\{own}\\romfs; a romfs folder put straight into …\\load\\{DeployTarget.TitleId} is ignored.";
    }

    /// Where <see cref="StandaloneExport.BuildSwap"/> builds a new swap (a folder of its own under it).
    static string SwapTempRoot => Path.Combine(AppPaths.Temp, "export-playable");

    /// The export's work, off the UI thread: the new swap is built first when <paramref name="build"/> is given (into
    /// a folder under <paramref name="swapTempRoot"/>, deleted afterwards), else <paramref name="modRoot"/> is exported.
    /// The build and the export take the same token (RunExport passes it) and stop before their next file or step;
    /// this also stops at each report, for work that doesn't take one. Only temp folders are left, which are deleted.
    /// Export reports the "writing the zip / mod folder" step at 0.9 just BEFORE it writes, so that report still
    /// stops it. Only after it is the export finished instead: stopping then would leave a half-written mod in the
    /// emulator's folder.
    internal const double DeliverAt = 0.9;

    internal static (StandaloneExportResult Result, List<string> Log) Work(
        Func<List<string>, IProgress<(double Fraction, string File)>, string>? build, string? modRoot,
        Func<string, IProgress<(double Fraction, string Step)>, StandaloneExportResult> export,
        Action<double, string> progress, CancellationToken cancel, string swapTempRoot)
    {
        var lines = new List<string>();
        string? temp = null;
        // BuildSwap makes its folder before it can return it: a build stopped part way (Cancel or an error) leaves a
        // folder this export only knows as "new under the temp root since it started"
        var before = build != null ? Folders(swapTempRoot) : [];
        try
        {
            string root;
            if (build != null)
                root = temp = build(lines, new SyncProgress<(double Fraction, string File)>(p =>
                {
                    cancel.ThrowIfCancellationRequested();
                    progress(p.Fraction * 0.6, "swap: " + Path.GetFileName(p.File));
                }));
            else root = modRoot!;
            cancel.ThrowIfCancellationRequested();
            double start = temp != null ? 0.6 : 0, span = temp != null ? 0.4 : 1;
            var r = export(root, new SyncProgress<(double Fraction, string Step)>(p =>
            {
                if (p.Fraction <= DeliverAt) cancel.ThrowIfCancellationRequested();
                progress(start + p.Fraction * span, p.Step);
            }));
            return (r, lines);
        }
        finally
        {
            if (temp != null) try { Directory.Delete(Path.GetDirectoryName(temp)!, true); } catch { }
            else if (build != null)
                foreach (var d in Folders(swapTempRoot).Except(before, StringComparer.OrdinalIgnoreCase))
                    if (!Path.GetFileName(d).StartsWith("out_", StringComparison.Ordinal))   // Export's own staging, which it deletes itself
                        try { Directory.Delete(d, true); } catch { }
        }
    }

    static List<string> Folders(string root)
    {
        try { return Directory.Exists(root) ? Directory.GetDirectories(root).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// Cancel (or closing the window) while exporting: the work stops after the file it is making (a cutscene archive
    /// takes a few seconds), unless the mod is already being written to the destination (see <see cref="DeliverAt"/>).
    void StopExport(bool thenClose)
    {
        if (thenClose) _closeWhenDone = true;
        if (_cts is { IsCancellationRequested: false } cts)
        {
            cts.Cancel();
            _close.Text = "Stopping…";
            _close.Enabled = false;
        }
        _status.Text = _closeWhenDone ? "Stopping after the file being made: the window closes when it has." : "Stopping after the file being made…";
    }

    internal string CloseText => _close.Text;
    internal bool CloseEnabled => _close.Enabled;
    internal void ClickClose() => _close.PerformClick();
    internal bool CancelRequested => _cts?.IsCancellationRequested == true;

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Font.Dispose(); _cts?.Dispose(); }
        base.Dispose(disposing);
    }
}
