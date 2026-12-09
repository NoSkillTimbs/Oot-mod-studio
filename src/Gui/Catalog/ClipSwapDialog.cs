using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Anim;
using Choice = OotModStudio.Import.Anim.ClipSwap.Choice;

namespace OotModStudio.Gui;

/// The chooser of "Swap animation…" (Characters › Base animations): "Replace &lt;clip&gt; with…". Two lists under one
/// search box, the game's animations (the character's own sets first, then every other character's) and the ones
/// mods imported for this character, and "From a file…" for the import window. Highlighting an animation asks the
/// tab to retarget it (<see cref="Preview"/>) and, once made, to play it on the character (<see cref="Play"/>):
/// nothing is written until Replace. Arrowing down the list starts one build, for the row the highlight stops on
/// (<see cref="HighlightDelayMs"/>); a build for a row no longer highlighted is cancelled, and its result is never
/// played or written (B3 / SWP-6, review 2026-11-26). Replace writes the result made for the highlighted row,
/// building it first when it isn't made yet. What the importer says about the fit (bones matched, stretch) shows
/// under the list before the write.
public sealed class ClipSwapDialog : FooterDialog
{
    /// How a preview went: made (the importer's notes, and what was built: what Replace writes) or not (why, in
    /// plain words).
    public sealed record Built(bool Ok, string Text, object? Result = null);

    /// How long a highlight from the list waits before its preview is built: a row passed over while arrowing down
    /// the list builds nothing.
    public const int HighlightDelayMs = 200;

    readonly IReadOnlyList<Choice> _game, _imported;
    readonly string _clip, _who, _mod;
    readonly SubTabs _tabs;
    readonly TextBox _search = new() { PlaceholderText = "Search by animation, character or set (e.g. Walk, Malon)" };
    readonly ListView _list = new() { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable, VirtualMode = true, ShowItemToolTips = true };
    readonly Label _head = new() { AutoSize = false, UseMnemonic = false };
    readonly Label _shared = new() { AutoSize = false, UseMnemonic = false, Tag = "gold" };
    readonly Label _note = new() { AutoSize = false, UseMnemonic = false, Tag = "muted" };
    readonly Button _replace, _file;
    readonly System.Windows.Forms.Timer _searchTimer = new() { Interval = 150 };
    readonly System.Windows.Forms.Timer _pickTimer = new() { Interval = HighlightDelayMs };
    readonly Action _repaint;
    List<Choice> _rows = [];
    int _gen;
    bool _quiet, _closed, _released;
    CancellationTokenSource? _cts;
    Choice? _pending, _pickFor;
    Task _pick = Task.CompletedTask;

    /// <param name="clip">the clip being replaced</param>
    /// <param name="who">the character, as the lists name it</param>
    /// <param name="mod">the working mod the swap is written into</param>
    /// <param name="alsoPlaysFor">the other characters that play the clip's set (a shared set), named before the write</param>
    public ClipSwapDialog(string clip, string who, string mod, IReadOnlyList<Choice> game, IReadOnlyList<Choice> imported, IReadOnlyList<string> alsoPlaysFor)
    {
        _clip = clip; _who = who; _mod = mod; _game = game; _imported = imported;
        Text = TitleFor(clip);
        WidestInL = 42;
        Body.AutoScroll = false;   // the list scrolls; the rest always fits (an exact fit otherwise brought both scroll bars up)
        _head.Text = HeadText(clip, who, mod);
        _shared.Text = ClipSwap.AlsoPlaysText(clip, alsoPlaysFor);
        _tabs = new SubTabs($"Game animations ({game.Count:N0})", $"Imported animations ({imported.Count:N0})") { Dock = DockStyle.None };
        _list.Columns.Add("Animation", 220); _list.Columns.Add("Frames", 56); _list.Columns.Add("Character", 130); _list.Columns.Add("Set", 150);
        ListColumns.Fill(_list);
        _list.RetrieveVirtualItem += (_, e) => e.Item = RowItem(e.ItemIndex);
        _list.SelectedIndexChanged += (_, _) => { if (!_quiet) Highlighted(_list.SelectedIndices.Count > 0 && _list.SelectedIndices[0] < _rows.Count ? _rows[_list.SelectedIndices[0]] : null); };
        _list.DoubleClick += (_, _) => { if (_replace!.Enabled) _replace.PerformClick(); };
        _pickTimer.Tick += (_, _) => { _pickTimer.Stop(); var c = _pending; _pending = null; if (c != null && c == Picked) _ = Pick(c); };
        _tabs.SelectedChanged += _ => Fill();
        _searchTimer.Tick += (_, _) => { _searchTimer.Stop(); Fill(); };
        _search.TextChanged += (_, _) => { _searchTimer.Stop(); _searchTimer.Start(); };
        Stack(38, (_head, 0), (_shared, 0), (_tabs, (double)_tabs.Height / Metrics.L(this)), (_search, 0), (_list, 13), (_note, 3.4));

        _replace = AddButton(ReplaceText, () => _ = Confirm(), primary: true);
        _replace.Enabled = false;
        _file = AddButton(FromFileText, () => { FromFile = true; DialogResult = DialogResult.Retry; if (Visible) Close(); });
        var cancel = AddButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        Ui.Tip(_file, "Opens the Import animation window for an FBX, GLB/glTF, DAE, .blend or Skyrim .hkx file, set to replace this animation.");
        _repaint = _list.Invalidate;
        Theme.Changed += _repaint;
        FormClosed += (_, _) => Release();
        Fill();
    }

    public const string ReplaceText = "Replace", FromFileText = "From a file…";

    public static string TitleFor(string clip) => $"Replace {clip} with…";

    public static string HeadText(string clip, string who, string mod) =>
        $"Pick what {who} plays in place of {clip}. It plays in the 3D preview first; nothing is written until you press Replace, then it goes into “{mod}”. " +
        $"The animation keeps its name, so the new motion plays wherever the game plays {clip}. Only the motion changes.";

    /// Retargets an animation (nothing is written) and says how it went. The token is cancelled when another one is
    /// highlighted or the window closes: the build may stop, and its result is dropped either way.
    public Func<Choice, CancellationToken, Task<Built>>? Preview { get; set; }

    /// Plays a made preview on the character: called only for the animation still highlighted, while the window is
    /// open (a build that finishes late, or after Cancel, never plays).
    public Action<Choice, object?>? Play { get; set; }

    /// The highlighted animation.
    public Choice? Picked { get; private set; }
    /// The highlighted animation once its preview was made: what Replace writes. Null while there is none.
    public Choice? Ready { get; private set; }
    /// What was built for <see cref="Ready"/> (<see cref="Built.Result"/>): the result Replace writes, never one
    /// built for another row. Null while there is none.
    public object? ReadyResult { get; private set; }
    /// "From a file…" was pressed: the tab opens the import window.
    public bool FromFile { get; private set; }
    /// The rows shown (the tab, filtered by the search box).
    public IReadOnlyList<Choice> Rows => _rows;
    public int Tab { get => _tabs.Selected; set { _tabs.Selected = value; Fill(); } }
    public string Search { get => _search.Text; set { _search.Text = value; _searchTimer.Stop(); Fill(); } }
    public string NoteText => _note.Text;
    public string SharedText => _shared.Text;
    public Button ReplaceButton => _replace;
    public Button FromFileButton => _file;

    void Fill()
    {
        var keep = Picked;
        _rows = ClipSwap.Filter(_tabs.Selected == 0 ? _game : _imported, _search.Text);
        _quiet = true;
        try
        {
            _list.SelectedIndices.Clear();
            _list.VirtualListSize = _rows.Count;
            int at = keep != null ? _rows.IndexOf(keep) : -1;
            if (at >= 0) _list.SelectedIndices.Add(at);
            else if (keep != null) Drop();
        }
        finally { _quiet = false; }
        _list.Invalidate();
        if (Picked == null) Say(IdleText());
    }

    string IdleText() =>
        _tabs.Selected == 1 && _imported.Count == 0 ? $"No imported animations for {_who} yet (Import animation… on the Models tab adds one)."
        : _rows.Count == 0 ? "No animation matches the search."
        : $"Highlight an animation to try it on {_who}.";

    void Say(string text)
    {
        if (_note.Text == text) return;
        _note.Text = text;
        Body.PerformLayout();
    }

    // nothing is highlighted any more: the build in flight (or waiting) is dropped
    void Drop()
    {
        _gen++;
        _cts?.Cancel();
        _pickTimer.Stop(); _pending = null; _pickFor = null;
        Picked = null; Ready = null; ReadyResult = null;
        _replace.Enabled = false;
    }

    /// A row highlighted in the list: it is the highlighted animation at once, and its preview is built once the
    /// highlight has stayed on it for <see cref="HighlightDelayMs"/> (the build of the row before is cancelled now).
    internal void Highlighted(Choice? c)
    {
        if (c == null) { Drop(); Say(IdleText()); return; }
        if (c == Picked && (Ready == c || _pickTimer.Enabled || _pickFor == c)) return;
        _gen++;
        _cts?.Cancel();
        Picked = c; Ready = null; ReadyResult = null; _pickFor = null;
        _replace.Enabled = true;   // Replace builds it then, if the highlight hasn't waited long enough
        Say($"{c.Clip}: making the preview…");
        _pending = c;
        _pickTimer.Stop(); _pickTimer.Start();
    }

    /// A row highlighted and waiting for its preview to start (tests).
    internal bool Waiting => _pickTimer.Enabled;

    /// Highlights <paramref name="c"/> (null: nothing) and makes its preview now. Returns when the preview has been
    /// made or refused; a later pick cancels this one's build and drops its result.
    public Task Pick(Choice? c)
    {
        _pickTimer.Stop(); _pending = null;
        _pickFor = c;
        return _pick = PickCore(c);
    }

    async Task PickCore(Choice? c)
    {
        int mine = ++_gen;
        _cts?.Cancel();
        Picked = c; Ready = null; ReadyResult = null;
        _replace.Enabled = false;
        if (c == null) { Say(IdleText()); return; }
        if (Preview == null || _closed) return;
        var cts = _cts = new CancellationTokenSource();
        _replace.Enabled = true;
        Say($"Retargeting {c.Clip} onto {_who}…");
        Built built;
        try { built = await Preview(c, cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return; }
        catch (Exception e) { built = new Built(false, $"{c.Clip} can't be put on {_who}: {e.Message}"); }
        if (mine != _gen || _closed || IsDisposed) return;   // another one was highlighted meanwhile, or the window closed
        if (built.Ok)
        {
            Ready = c;
            ReadyResult = built.Result;
            Say($"{c.Clip} plays in the preview as it will be written. {built.Text}");
            Play?.Invoke(c, built.Result);
        }
        else
        {
            _replace.Enabled = false;
            Say(built.Text);
        }
    }

    /// Replace: the result made for the highlighted animation, made now when it isn't yet. Closes the window with OK
    /// when there is one; false (the window stays) when nothing is highlighted or its preview can't be made.
    public async Task<bool> Confirm()
    {
        if (Picked is not { } c || _closed) return false;
        if (Ready != c)
        {
            if (_pickFor == c && !_pick.IsCompleted) await _pick;   // its build is under way: wait for it
            else await Pick(c);                                      // not started yet (or dropped): build it now
        }
        if (Ready != c || _closed || IsDisposed) return false;
        DialogResult = DialogResult.OK;
        if (Visible) Close();
        return true;
    }

    // the window is done with: nothing built later plays, no handler or timer outlives it (B17)
    void Release()
    {
        _closed = true;
        _gen++;
        _cts?.Cancel();
        if (_released) return;
        _released = true;
        Theme.Changed -= _repaint;
        _searchTimer.Dispose();
        _pickTimer.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Release();
        base.Dispose(disposing);
    }

    /// Highlights the row of <paramref name="c"/> in the list (scrolled into view), as a click on it does.
    public Task Highlight(Choice c)
    {
        int at = _rows.IndexOf(c);
        if (at < 0) return Pick(c);
        _quiet = true;
        try { _list.SelectedIndices.Clear(); _list.SelectedIndices.Add(at); if (_list.IsHandleCreated) _list.EnsureVisible(at); }
        finally { _quiet = false; }
        return Pick(c);
    }

    ListViewItem RowItem(int index)
    {
        if (index < 0 || index >= _rows.Count) { var blank = new ListViewItem("") { BackColor = Theme.Surface }; blank.SubItems.Add(""); blank.SubItems.Add(""); blank.SubItems.Add(""); return blank; }
        var c = _rows[index];
        // imported clips keep the lists' ＋ mark and gold
        var item = new ListViewItem((c.Kind == ClipSwap.SourceKind.Imported ? "＋ " : "") + c.Clip) { BackColor = Theme.Surface, ForeColor = c.Kind == ClipSwap.SourceKind.Imported ? Theme.Gold : Theme.Text, ToolTipText = c.Tip };
        item.SubItems.Add($"{c.Frames}{(c.Loop ? " ↻" : "")}");
        item.SubItems.Add(c.Whose);
        item.SubItems.Add(CatalogRules.ShortArchive(c.SetName));
        return item;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // over the right-hand side of the window it belongs to, so the 3D preview in the middle stays in view
        if (Owner is { } owner)
        {
            var area = Screen.FromControl(owner).WorkingArea;
            int x = owner.Right - Width - Metrics.L(this), y = owner.Top + (owner.Height - Height) / 2;
            Location = new Point(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
        }
    }
}
