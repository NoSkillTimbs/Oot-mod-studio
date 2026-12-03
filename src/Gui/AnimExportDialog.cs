using System.ComponentModel;
using OotModStudio.Export.Anim;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// "Export animation…": the clips of the character or item in the preview, written to a folder the user picks: the
/// ones picked in the list (Ctrl and Shift pick several) or all the list shows. The work runs off the UI thread with
/// progress; Cancel stops it between files and frames (<see cref="AnimExport"/>).
public sealed class AnimExportDialog : FooterDialog
{
    /// <param name="Mark">the lists' mark of an imported (＋) or replaced (⇄) clip, or ""</param>
    public sealed record Row(AnimExportClip Clip, int Frames, bool Loop, string Mark = "");

    /// Writes the clips; called on a pool thread.
    public delegate AnimExportResult Work(IReadOnlyList<AnimExportClip> clips, AnimExportOptions options, IProgress<(double Fraction, string Step)> progress, CancellationToken cancel);

    readonly IReadOnlyList<Row> _all;
    readonly Work _work;
    readonly TextBox _search = new() { PlaceholderText = "Search by animation or set (e.g. Walk)" };
    readonly ListView _list = new() { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, VirtualMode = true };
    readonly ComboBox _format = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    readonly Label _about = new() { AutoSize = false, UseMnemonic = false, Tag = "muted" };
    readonly ToggleField _model = new("Include the model and its textures (.glb only)", false);
    readonly TextBox _folder = new() { PlaceholderText = "Folder to export to" };
    readonly Button _browse = new() { Text = "Browse…" };
    readonly MagicMeter _bar = new() { Visible = false };   // from the first export on
    readonly Label _status = new() { AutoSize = false, UseMnemonic = false, AutoEllipsis = true };
    readonly Button _picked, _allListed, _close;
    readonly Action _repaint;
    List<Row> _rows = [];
    List<Row> _selected = [];
    bool _quiet, _closeWhenDone;
    CancellationTokenSource? _cts;

    public AnimExportDialog(string who, IReadOnlyList<Row> rows, Row? picked, string? folder, Work work)
    {
        _all = rows; _work = work;
        Text = "Export animation";
        WidestInL = 42;
        Body.AutoScroll = false;   // the list scrolls
        var head = new Label { AutoSize = false, UseMnemonic = false, Text = $"{who}'s animations as the preview plays them. Ctrl or Shift picks several." };
        _list.Columns.Add("Animation", 240); _list.Columns.Add("Frames", 60); _list.Columns.Add("Set", 170);
        ListColumns.Fill(_list);
        _list.RetrieveVirtualItem += (_, e) => e.Item = RowItem(e.ItemIndex);
        _list.SelectedIndexChanged += (_, _) => TakeSelection();
        _list.VirtualItemsSelectionRangeChanged += (_, _) => TakeSelection();
        _search.TextChanged += (_, _) => Fill();
        _format.Items.AddRange(["3D file for Blender and others (.glb)", "The game's animation file, as stored (.anim.bfres.zs)", "The game's animation file, unpacked (.anim.bfres)"]);
        _format.SelectedIndexChanged += (_, _) => FormatChanged();
        _folder.Text = folder ?? "";
        _browse.Click += (_, _) => Browse();
        var where = new Panel();
        where.Controls.AddRange([_folder, _browse]);
        where.Layout += (_, _) =>
        {
            int w = Math.Max(_browse.GetPreferredSize(Size.Empty).Width, 5 * Metrics.L(this));
            _browse.Bounds = new Rectangle(where.ClientSize.Width - w, 0, w, where.ClientSize.Height);
            _folder.Bounds = new Rectangle(0, Math.Max(0, (where.ClientSize.Height - _folder.PreferredHeight) / 2), Math.Max(1, _browse.Left - Metrics.S(this)), _folder.PreferredHeight);
        };
        Stack(38, (head, 0), (_search, 0), (_list, 10), (_format, 0), (_about, 3.2), (_model, 0), (where, 1.8), (_bar, 0.9), (_status, 2.2));

        _picked = AddButton("Export picked", () => _ = Export(_selected), primary: true);
        _allListed = AddButton("Export all listed", () => _ = Export(_rows));
        _close = AddButton("Close", () => { if (Running) Stop(); else { DialogResult = DialogResult.Cancel; if (Visible) Close(); } });
        CancelButton = _close;
        _repaint = _list.Invalidate;
        Theme.Changed += _repaint;
        FormClosing += (_, e) => { if (Running) { e.Cancel = true; _closeWhenDone = true; Stop(); } };
        if (picked != null) _selected = [picked];
        _format.SelectedIndex = 0;
        Fill();
    }

    /// The folder an export went to: remembered for the next one.
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Action<string>? FolderChosen { get; set; }

    public IReadOnlyList<Row> Picked => _selected;
    public IReadOnlyList<Row> Rows => _rows;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Search { get => _search.Text; set => _search.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Folder { get => _folder.Text.Trim(); set => _folder.Text = value; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public AnimExportFormat Format { get => (AnimExportFormat)_format.SelectedIndex; set => _format.SelectedIndex = (int)value; }
    public string AboutText => _about.Text;
    public string StatusText => _status.Text;
    public Button ExportPickedButton => _picked;
    public Button ExportAllButton => _allListed;
    public Button CloseButton => _close;
    public bool Running { get; private set; }

    internal static string About(AnimExportFormat f) => f switch
    {
        AnimExportFormat.Glb => "One file per animation: the bones and their motion, in metres, 30 frames a second. In Blender, set the scene to 30 fps, then File > Import > glTF 2.0.",
        AnimExportFormat.GameFile => "The game keeps its animations in sets: this writes the whole set each picked animation is in, exactly as the game (or your mod) stores it. Opening it needs the game's compression dictionary.",
        _ => "The game keeps its animations in sets: this writes the whole set each picked animation is in, decompressed, so it opens without the game's compression dictionary.",
    };

    void FormatChanged()
    {
        _about.Text = About(Format);
        _model.Enabled = !Running && Format == AnimExportFormat.Glb;
    }

    void Fill()
    {
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _rows = _all.Where(r => words.All(w => (r.Clip.Clip + " " + AnimExport.SetName(r.Clip.SetPath)).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var listed = _rows.ToHashSet();
        _selected = _selected.Where(listed.Contains).ToList();   // what can't be seen isn't exported
        _quiet = true;
        try
        {
            if (_list.IsHandleCreated) _list.SelectedIndices.Clear();
            _list.VirtualListSize = _rows.Count;
        }
        finally { _quiet = false; }
        ShowSelection();
        _list.Invalidate();
        Buttons();
    }

    /// Highlights <see cref="Picked"/> in the list (a virtual list takes it once it is on screen).
    void ShowSelection()
    {
        if (!_list.IsHandleCreated) return;
        _quiet = true;
        try
        {
            var at = _selected.Select(r => _rows.IndexOf(r)).ToList();
            foreach (int i in at) _list.SelectedIndices.Add(i);
            if (at.Count > 0) _list.EnsureVisible(at[0]);
        }
        finally { _quiet = false; }
    }

    void TakeSelection()
    {
        if (_quiet) return;
        _selected = _list.SelectedIndices.Cast<int>().Where(i => i < _rows.Count).Select(i => _rows[i]).ToList();
        Buttons();
    }

    void Buttons()
    {
        _picked.Enabled = !Running && _selected.Count > 0;
        _allListed.Enabled = !Running && _rows.Count > 0;
        _allListed.Text = $"Export all listed ({_rows.Count:N0})";
    }

    ListViewItem RowItem(int i)
    {
        if (i < 0 || i >= _rows.Count) return new ListViewItem(["", "", ""]) { BackColor = Theme.Surface };
        var r = _rows[i];
        return new ListViewItem([(r.Mark.Length > 0 ? r.Mark + " " : "") + r.Clip.Clip, $"{r.Frames}{(r.Loop ? " ↻" : "")}", CatalogRules.ShortArchive(AnimExport.SetName(r.Clip.SetPath))])
        { BackColor = Theme.Surface, ForeColor = r.Mark.Length > 0 ? Theme.Gold : Theme.Text };
    }

    bool Browse()
    {
        using var f = new FolderBrowserDialog { Description = "Folder to export animations to", UseDescriptionForTitle = true, InitialDirectory = Directory.Exists(Folder) ? Folder : "" };
        if (f.ShowDialog(this) != DialogResult.OK) return false;
        Folder = f.SelectedPath;
        return true;
    }

    async Task Export(IReadOnlyList<Row> rows)
    {
        if (Running || rows.Count == 0 || (Folder.Length == 0 && !Browse())) return;
        if (!Path.IsPathFullyQualified(Folder)) { Say("Pick a folder with Browse…", "warn"); return; }
        var clips = rows.Select(r => r.Clip).ToList();
        var o = new AnimExportOptions(Folder, Format, _model.Checked);
        using var cts = _cts = new CancellationTokenSource();
        SetRunning(true);
        _bar.Visible = true; _bar.State = MagicMeter.MeterState.Running; _bar.Snap(0);
        Say("Starting…", "muted");
        var progress = new Progress<(double Fraction, string Step)>(p =>
        {
            if (IsDisposed || !Running || cts.IsCancellationRequested) return;
            _bar.Value = p.Fraction;
            Say($"{p.Step} ({p.Fraction:P0})", "muted");
        });
        var end = MagicMeter.MeterState.Failed;
        try
        {
            var r = await Task.Run(() => _work(clips, o, progress, cts.Token));
            if (IsDisposed) return;
            end = r.Cancelled ? MagicMeter.MeterState.Stopped : r.Files.Count == 0 ? MagicMeter.MeterState.Failed : MagicMeter.MeterState.Done;
            string files = $"{r.Files.Count:N0} file{(r.Files.Count == 1 ? "" : "s")}";
            Say((r.Cancelled ? $"Cancelled; {files} written before that." : $"Wrote {files} to {Folder}.") + (r.Notes.Count > 0 ? " " + r.Notes[0] + (r.Notes.Count > 1 ? $" (+{r.Notes.Count - 1} more in Activity)" : "") : ""),
                r.Cancelled || r.Failed > 0 ? "warn" : "good");
            if (r.Files.Count > 0) FolderChosen?.Invoke(Folder);
        }
        catch (Exception e) { if (!IsDisposed) Say("The export failed: " + e.Message, "bad"); }
        finally
        {
            _cts = null;
            if (!IsDisposed) { SetRunning(false); _bar.Value = end == MagicMeter.MeterState.Done ? 1 : _bar.Value; _bar.State = end; }
        }
        if (_closeWhenDone && !IsDisposed) Close();
    }

    void Say(string text, string tone)
    {
        _status.Tag = tone;
        _status.Text = text;
        Theme.Apply(_status);
    }

    void SetRunning(bool on)
    {
        Running = on;
        foreach (Control c in new Control[] { _search, _list, _format, _folder, _browse }) c.Enabled = !on;
        _close.Text = on ? "Cancel" : "Close";
        _close.Enabled = true;
        FormatChanged();
        Buttons();
    }

    void Stop()
    {
        if (_cts is not { IsCancellationRequested: false } cts) return;
        cts.Cancel();
        _close.Enabled = false;
        Say("Stopping…", "muted");
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ShowSelection();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Theme.Changed -= _repaint; _cts?.Cancel(); }
        base.Dispose(disposing);
    }
}
