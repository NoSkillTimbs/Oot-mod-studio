using System.Drawing.Drawing2D;
using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// What the swap button will do for the selected source, once <see cref="Import.Swap.ModelSwap.Resolve"/> has said.
public enum SwapRoute
{
    None,      // nothing worked out yet (no source, or no dump)
    Checking,  // Resolve is running for the selected source
    Direct,    // a game character shows the source's model: the swap itself
    Fit,       // no character to take it from: fitted onto the target's skeleton (the import screen)
    Refused,   // onto Link, and the source can't become him
}

/// Characters › right panel › "Swap model": the heading ("Give Malon another
/// model": the side panel's title when the panel sits under one, see <see cref="ShowHeading"/>), a WhyLine, a
/// filter box, the <see cref="SwapSourceList"/> and a pinned footer: "Into: Malon swap ▾" (the working mod's menu), its on/off line, the primary button that says what it will do before the click, and
/// "From a 3D file…". While a swap runs the button gives its place to a MagicMeter and the file being written,
/// with Cancel beside it (<see cref="BeginRun"/>);
/// when it is done a result card replaces the list (put in <see cref="CardHost"/> by ShowResult; a plain
/// one of this panel's own otherwise). Between the list and the footer sits the Voices fold
/// (<see cref="VoicesFold"/>, a <see cref="VoiceEditorPanel"/>), shown when the source has a voice to give: the list
/// shrinks when it opens, and its Expand hides the list. Sizes come from L and S, worked out in OnLayout only.
/// The panel knows no files and no game: MainForm feeds it (MainForm.Import.cs, "the Swap panel") and listens.
public sealed class SwapPanel : Panel
{
    public enum Mode { List, Running, Card }

    /// The right panel's sub-tabs on Characters; the last one used is kept in StudioConfig.LastCharTab.
    public static readonly string[] Tabs = ["Animations", "Swap model", "Audio"];   // Audio: MainForm.AudioEditor.cs

    /// The right panel's sub-tabs on Items (MainForm.ItemSwap.cs): the item's own page, and the swap.
    public static readonly string[] ItemTabs = ["Item", "Swap model"];

    /// The sub-tab to open on: the one used last, else Animations.
    public static int TabIndexFor(string? last) => Math.Max(0, Array.IndexOf(Tabs, last ?? ""));

    /// The context action every finished swap's card gets.
    public const string SwapAnotherText = "Swap another";

    // ------------------------------------------------------------------ the pure rules (tested)

    /// The primary button's text, set before the click: what it will do, onto whom, and into which mod.
    /// <param name="workingMod">the working mod's name; null: none, so the swap makes <paramref name="newModName"/></param>
    public static string PrimaryText(string? source, string? target, SwapRoute route, bool ontoPlayer, string? workingMod, string? newModName)
    {
        if (source == null || target == null) return "Pick a model to swap in";
        return route switch
        {
            SwapRoute.Checking => "Checking…",
            SwapRoute.Fit => $"Fit {source} onto {target} (opens the import screen)",
            _ when workingMod == null && newModName != null => $"Swap into new mod “{newModName}”",
            _ => ontoPlayer ? $"Swap: {target} becomes {source}" : $"Swap: {target} gets {source}'s model",
        };
    }

    /// The mod a swap with no working mod is made into: "Ruto as Malon", or "Ruto as Malon (2)" when that is taken.
    public static string NewModName(string source, string target, IEnumerable<string> taken) => FreeName($"{source} as {target}", taken);

    /// <paramref name="name"/>, or "name (2)", "name (3)"… when the library has it already.
    public static string FreeName(string name, IEnumerable<string> taken)
    {
        var names = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(name)) return name;
        for (int n = 2; ; n++) if (!names.Contains($"{name} ({n})")) return $"{name} ({n})";
    }

    /// Whether the primary button can be clicked, and if not why (its WhyLine) and how to fix it.
    /// <param name="whyNot">why this source can't be swapped in (onto Link), or <see cref="SwapSourceList.Checking"/></param>
    /// <param name="setUpDump">opens Setup at the game dump (OpenSetup)</param>
    /// <param name="items">the Items swap: its words say item</param>
    public static GateState PrimaryGate(bool hasDump, string? target, string? source, SwapRoute route, string? whyNot, Action? setUpDump, bool items = false)
    {
        if (!hasDump) return GateState.Closed("The game dump isn't set yet: the swap reads both models from it.", setUpDump != null ? "Set it up" : null, setUpDump);
        if (target == null) return GateState.Closed(items ? "Pick an item on the left first: it gets the new model." : "Pick a character on the left first: it gets the new model.");
        if (source == null) return new GateState(false);   // the button says it: "Pick a model to swap in"
        if (route == SwapRoute.Checking || whyNot == SwapSourceList.Checking) return new GateState(false);   // the button says "Checking…"
        if (whyNot != null) return GateState.Closed(whyNot + ".");
        if (route == SwapRoute.None) return new GateState(false);
        return GateState.Ready;
    }

    /// A finished swap's card with [Swap another] at the end, which goes back to the list.
    public static JobResult WithSwapAnother(JobResult result, Func<Task> swapAnother) =>
        result with { Actions = [.. result.Actions, new ResultAction(SwapAnotherText, ResultVerb.Custom, swapAnother)] };

    /// A failed swap's card whose [Try again] runs <paramref name="retry"/>.
    public static JobResult WithRetry(JobResult result, Func<Task> retry) =>
        result with { Actions = result.Actions.Select(a => a.Verb == ResultVerb.TryAgain ? a with { Run = retry } : a).ToList() };

    /// The on/off line beside "Into:": whether the mod is in the game (short, to sit on Into's row).
    public static string OnOffText(string? mod, bool on, bool imported) =>
        mod == null ? "New mod, starts off"
        : imported ? "Imported package"
        : on ? "On: plays after an install"
        : "Off: turn it on to play";

    /// The on/off line's tooltip: the same, said in full.
    public static string OnOffTip(string? mod, bool on, bool imported) =>
        mod == null ? "A new mod is made for this swap. It starts off: turn it on to play the swap."
        : imported ? "An imported package: the swap changes that package."
        : on ? "On: the swap is in the game after the next install."
        : "Off: turn it on to play the swap.";

    public static string IntoText(string? mod) => mod == null ? "Into: a new mod ▾" : $"Into: {mod} ▾";

    // ------------------------------------------------------------------ the character's model in the mod (1.5.4)

    /// What the top of the page says when a mod changes the character's model (null: none does, and nothing shows).
    /// <param name="Line">"In “Player”, Young Malon uses Young Zelda's model."</param>
    /// <param name="CanRestore">the "Into" mod changes it: "Restore the game's model" shows</param>
    /// <param name="OtherMod">another mod that is on changes it, and "Into" doesn't: "Switch to “…”" shows</param>
    public sealed record ModelNote(string Line, string Tip, bool CanRestore, string? OtherMod = null);

    public const string RestoreModelText = "Restore the game's model";
    public static string SwitchModText(string mod) => $"Switch to “{mod}”";

    /// "Young Zelda's model", "a model from a 3D file (malon.fbx)", or "another model" (a mod with no record of it).
    public static string UsesWords(string? sourceName, string? fromFile) =>
        sourceName != null ? $"{sourceName}'s model" : fromFile != null ? $"a model from a 3D file ({Path.GetFileName(fromFile)})" : "another model";

    /// The "Into" mod changes the model.
    public static ModelNote InIntoNote(string mod, string target, string uses) =>
        new($"In “{mod}”, {target} uses {uses}.",
            $"“{RestoreModelText}” takes out of “{mod}” what gave {target} this model; the files go to the mod's backups and Undo puts them back. Install afterwards so the game shows it.",
            true);

    /// Another mod (on) changes the model and "Into" doesn't: restoring "Into" would do nothing, so the page says
    /// which mod it is and offers to make it the working mod.
    public static ModelNote InOtherNote(string other, string? into, string target, string uses) =>
        new($"“{other}” gives {target} {uses}" + (into == null ? "." : $"; “{into}” doesn't change it."),
            $"{target}'s model comes from “{other}”, one of your mods that is on. Switch to it to restore the game's model there.",
            false, other);

    // ------------------------------------------------------------------ controls

    readonly Label _heading = new() { AutoSize = false, UseMnemonic = false, Tag = "gold", AutoEllipsis = true };
    readonly Panel _listArea = new();
    readonly Label _onOff = new() { AutoSize = false, UseMnemonic = false, Tag = "muted", AutoEllipsis = true };
    readonly Button _fromFile = new() { Text = "From a 3D file…", UseMnemonic = false };
    readonly Panel _run = new() { Visible = false };
    readonly OwnedToolTip _tips = new();

    /// Its own tooltip goes with it (OwnedToolTip is "disposed with its owner", and this one never was).
    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }

    /// The sources.
    public SwapSourceList Sources { get; } = new();
    /// Where a finished swap's card goes (MainForm.ShowResult's host); a card there replaces the list.
    public Panel CardHost { get; } = new() { Visible = false };
    /// The button that does it: its text says what it will do.
    public Button Primary { get; } = new() { Tag = "primary", UseMnemonic = false, AutoEllipsis = true };
    /// The on/off line beside "Into:".
    public Label OnOffLine => _onOff;
    /// "From a 3D file…".
    public Button FromFile => _fromFile;
    /// "Into: Malon swap ▾": opens the working-mod menu.
    public Button Into { get; } = new() { UseMnemonic = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, AccessibleRole = AccessibleRole.ButtonDropDown };
    /// Why the primary button can't be used (and the fix).
    public WhyLine Why { get; } = new() { AutoSize = false, UseMnemonic = false, Tag = "muted", Visible = false };
    /// The filter box over the list.
    public TextBox Filter { get; } = new() { PlaceholderText = "Find a character (Ruto, Saria…)" };
    /// "Only good fits" (Items: "Only the same kind"), under the filter box: on (the default), the list leaves the
    /// poor fits out, except those a search finds and the one picked; off, it lists them all under a plain heading.
    /// The same switch as Characters › Audio's "Only the characters in this swap" (ToggleField).
    public ToggleField OnlyGood { get; } = new("Only good fits", true) { AccessibleName = "Only good fits" };
    /// "239 poor fits hidden · show them": the list's muted last line while the switch hides some (a click on it
    /// turns the switch off); "" when none are hidden.
    public string HiddenText => Sources.HiddenNote;
    /// The switch was turned (to remember it: StudioConfig.SwapOnlyGood / ItemSwapOnlyGood).
    public event Action<bool>? OnlyGoodChanged;
    /// "Change the English dialogue (name and pronouns)": for a player swap only (Young or Adult Link), on by default.
    /// On, the swap rewrites Link's name and pronouns in the English text to the new character's (SwapOptions.Dialogue);
    /// off keeps the mod's current text (the hint is the tooltip, and the accessible description of the
    /// switch inside it; the field's own description is the gate's, WhyLine, which says why it is closed).
    public ToggleField DialogueSwitch { get; } = new(DialogueSwitchText, true) { AccessibleName = DialogueSwitchText, Visible = false };
    /// The dialogue switch's words.
    public const string DialogueSwitchText = "Change the English dialogue (name and pronouns)";
    /// What the dialogue switch's off means (its tooltip).
    public const string DialogueSwitchHint = "Off keeps the mod's current text.";
    /// The dialogue switch was turned (to remember it: StudioConfig.SwapDialogue).
    public event Action<bool>? DialogueChanged;
    /// What the dialogue switch says for the next swap (only a player swap asks).
    public bool ChangeDialogue => DialogueSwitch.Checked;
    /// While a swap runs: its share done…
    public MagicMeter Meter { get; } = new();
    /// …and the file being written.
    public Label RunText { get; } = new() { AutoSize = false, UseMnemonic = false, Tag = "muted", AutoEllipsis = true };
    /// The pinned footer: Into, on/off, the primary button (or the meter), From a 3D file.
    public Panel Footer { get; } = new();
    /// "Voices": which of the new character's clips plays for each of the target's actions.
    /// Between the list and the footer, the list shrinking when it opens; shown only when there is a voice to give
    /// (<see cref="SetVoices"/>).
    public Fold VoicesFold { get; } = new() { Key = "swap.voices", Title = "Voices", Visible = false };
    /// The section's body.
    public VoiceEditorPanel Voices { get; } = new() { Dock = DockStyle.Fill };
    /// One line in its place when the source has no voice to give ("Statue has no voice clips to use").
    public Label VoicesNote { get; } = new() { AutoSize = false, UseMnemonic = false, Tag = "muted", AutoEllipsis = true, Visible = false, TextAlign = ContentAlignment.MiddleLeft };
    int _voicesBody;

    /// "In “Player”, Young Malon uses Young Zelda's model." at the top of the page (<see cref="SetModelNote"/>).
    public Label ModelLine { get; } = new() { AutoSize = false, UseMnemonic = false, Visible = false };
    /// "Restore the game's model": under the line when the "Into" mod changes the model.
    public Button RestoreModel { get; } = new() { Text = RestoreModelText, UseMnemonic = false, Visible = false, AccessibleName = RestoreModelText };
    /// "Switch to “…”": under the line when another mod that is on changes it instead.
    public Button SwitchMod { get; } = new() { UseMnemonic = false, Visible = false };
    /// The restore was asked for.
    public event Action? RestoreModelClicked;
    /// The working mod should become this mod (the one that changes the model).
    public event Action<string>? SwitchModClicked;
    ModelNote? _note;

    /// What the line says (null: nothing changes the model, so no line and no buttons).
    public void SetModelNote(ModelNote? note)
    {
        _note = note;
        ModelLine.Text = note?.Line ?? "";
        ModelLine.AccessibleName = note?.Line;
        _tips.SetToolTip(ModelLine, note?.Tip ?? "");
        _tips.SetToolTip(RestoreModel, note is { CanRestore: true } ? note.Tip : "");
        if (note?.OtherMod is { } other)
        {
            SwitchMod.Text = SwitchModText(other);
            SwitchMod.AccessibleName = SwitchMod.Text;
            _tips.SetToolTip(SwitchMod, note.Tip);
        }
        ApplyMode();
    }

    public ModelNote? Note => _note;
    /// The line shows (on the list, not while a swap runs or a card is up, never for items).
    bool NoteShown => _note != null && _mode == Mode.List && !_items && !VoicesExpanded;
    /// "Restore the game's model" is on the page.
    public bool RestoreModelShown => NoteShown && _note!.CanRestore;
    /// "Switch to “…”" is on the page.
    public bool SwitchModShown => NoteShown && !_note!.CanRestore && _note.OtherMod != null;

    /// The primary button, Enter or a double-click on a source.
    public event Action? PrimaryClicked;
    /// "From a 3D file…".
    public event Action? FromFileClicked;
    /// "Into: … ▾" (the working mod's menu, at the button).
    public event Action<Control>? IntoClicked;
    /// The selected source changed (null: none): the centre previews it and Resolve runs for it.
    public event Action<SwapSource?>? SourceChanged;

    /// Opens Setup at the game dump (the WhyLine's fix when there is no dump).
    public Action? SetUpDump { get; set; }
    /// The new mod's name for a swap with no working mod (MainForm gives the library's names to keep it free).
    public Func<string, string, string> NewModNameFor { get; set; } = (s, t) => NewModName(s, t, []);

    string? _target, _workingMod, _whyNot;
    bool _ontoPlayer, _hasDump = true, _modOn, _modImported, _clearing;
    SwapRoute _route;
    Mode _mode = Mode.List;
    SwapResultView? _fallback;

    public SwapPanel()
    {
        Dock = DockStyle.Fill;
        _heading.Font = Theme.Shared(Theme.FontKind.Title, 10.5f);
        // the WhyLine draws as TextRenderer measures it (a LinkLabel draws with GDI+ by default, narrower than the
        // layout measured: one line drawn in a box of two, an empty line over the Find box)
        Why.UseCompatibleTextRendering = false;
        Into.Click += (_, _) => { if (_mode != Mode.Running) IntoClicked?.Invoke(Into); };
        Primary.Click += (_, _) => { if (Primary.Enabled && _mode == Mode.List) PrimaryClicked?.Invoke(); };
        _fromFile.Click += (_, _) => { if (_mode == Mode.List) FromFileClicked?.Invoke(); };
        Sources.Activated += _ => { if (Primary.Enabled && _mode == Mode.List) PrimaryClicked?.Invoke(); };
        // another source: nothing is known about it until MainForm says (it sets Checking at once)
        Sources.SelectedChanged += s => { _route = SwapRoute.None; _whyNot = null; Sync(); SourceChanged?.Invoke(s); };
        Filter.TextChanged += (_, _) => { Sources.Filter = Filter.Text; SyncEmptyText(); };
        OnlyGood.CheckedChanged += (_, _) => { Sources.OnlyGood = OnlyGood.Checked; SyncHidden(); OnlyGoodChanged?.Invoke(OnlyGood.Checked); };
        DialogueSwitch.CheckedChanged += (_, _) => DialogueChanged?.Invoke(DialogueSwitch.Checked);
        Sources.HiddenNoteClicked += () => { if (_mode != Mode.Running) SetOnlyGood(false, raise: true); };
        Sources.RowsChanged += SyncHidden;
        Filter.KeyDown += (_, e) =>
        {
            // the list's keys work from the box (type, then Down and Enter)
            if (e.KeyCode is Keys.Down or Keys.Up or Keys.PageDown or Keys.PageUp) { Sources.Focus(); Sources.HandleKey(e.KeyCode); e.Handled = true; }
            else if (e.KeyCode == Keys.Enter) { Sources.ActivateSelected(); e.Handled = e.SuppressKeyPress = true; }
        };
        CardHost.ControlAdded += (_, e) =>
        {
            if (e.Control is not { } c) return;
            c.Dock = c is SwapResultView ? DockStyle.Top : DockStyle.Fill;
            if (c != _fallback) { DropFallback(); c.VisibleChanged += CardVisibleChanged; c.Disposed += (_, _) => CardGone(); }
            EnterCard();
        };
        CardHost.ControlRemoved += (_, _) => CardGone();

        _run.Controls.Add(Meter);
        _run.Controls.Add(RunText);
        Footer.Controls.AddRange([Into, _onOff, Primary, _run, _fromFile, CancelRun]);
        CancelRun.Click += (_, _) => CancelClicked();
        _tips.SetToolTip(CancelRun, "Stops the swap after the file it is making. What was written stays in the mod, each file whole with its backup; swap again to finish it.");
        _listArea.Controls.Add(Sources);
        _listArea.Controls.Add(CardHost);
        Controls.AddRange([_heading, Why, ModelLine, RestoreModel, SwitchMod, Filter, OnlyGood, DialogueSwitch, _listArea, VoicesFold, VoicesNote, Footer]);
        RestoreModel.Click += (_, _) => { if (RestoreModelShown) RestoreModelClicked?.Invoke(); };
        SwitchMod.Click += (_, _) => { if (SwitchModShown && _note?.OtherMod is { } m) SwitchModClicked?.Invoke(m); };
        VoicesFold.Controls.Add(Voices);   // into its body
        VoicesFold.OpenHeight = () => _voicesBody;
        VoicesFold.Toggled += () => { if (!VoicesFold.Open) Voices.Expanded = false; ApplyMode(); };
        Voices.ExpandedChanged += ApplyMode;
        Voices.WantedHeightChanged += () => PerformLayout();
        Voices.SummaryChanged += () => VoicesFold.Summary = Voices.SummaryText;
        _tips.SetToolTip(_fromFile, "Put a model from a 3D file (FBX, glTF, Blend…) here instead, in its own shape.");
        _tips.SetToolTip(DialogueSwitch, DialogueSwitchHint);
        foreach (Control c in DialogueSwitch.Controls) { _tips.SetToolTip(c, DialogueSwitchHint); c.AccessibleDescription = DialogueSwitchHint; }
        Gate.Bind(Primary, Why, CurrentGate);
        Gate.Bind(Sources, null, () => _mode == Mode.Running ? GateState.Closed("A swap is running.") : GateState.Ready);
        Gate.Bind(Filter, null, () => _mode == Mode.Running ? GateState.Closed("A swap is running.") : GateState.Ready);
        Gate.Bind(OnlyGood, null, () => _mode == Mode.Running ? GateState.Closed("A swap is running.") : GateState.Ready);
        Gate.Bind(DialogueSwitch, null, () => _mode == Mode.Running ? GateState.Closed("A swap is running.") : GateState.Ready);
        SetTarget(null, false, true);
    }

    public Mode State => _mode;

    /// Sets the dialogue switch without a click (the remembered setting).
    public void SetDialogue(bool on) => DialogueSwitch.Checked = on;

    /// The dialogue switch shows with the list for a player target only.
    void ApplyDialogueSwitch()
    {
        bool show = _ontoPlayer && !_items && Filter.Visible;
        if (DialogueSwitch.Visible == show) return;
        DialogueSwitch.Visible = show;
        PerformLayout();
    }

    /// Turns the switch (a remembered setting, the hidden line's click, tests); <paramref name="raise"/>: say so
    /// (<see cref="OnlyGoodChanged"/>) as a click on it would.
    public void SetOnlyGood(bool on, bool raise = false)
    {
        bool changed = OnlyGood.Checked != on;
        OnlyGood.Checked = on;
        Sources.OnlyGood = on;
        SyncHidden();
        if (changed && raise) OnlyGoodChanged?.Invoke(on);
    }

    /// "239 poor fits hidden · show them" at the end of the list while the switch hides some.
    void SyncHidden()
    {
        int n = Sources.Hidden;
        string what = Sources.GroupWords.Hidden;
        Sources.HiddenNote = n == 0 ? "" : $"{n:N0} {(n == 1 ? what.TrimEnd('s') : what)} hidden · show them";
        SyncEmptyText();
    }

    /// "Give Malon another model" (or "Give a character another model"); on Items "Give the Kokiri Sword another
    /// model" (<see cref="HeadingFor"/>).
    public string Heading => _heading.Text;

    /// The heading for a target (null: none picked yet).
    public static string HeadingFor(string? target, bool items) =>
        items ? target == null ? "Give an item another model" : $"Give the {target} another model"
              : target == null ? "Give a character another model" : $"Give {target} another model";

    /// The Items swap (Items › Swap model): the words say item, the sources are items, and there is no "From a 3D
    /// file…" (an item takes a game model file on its own page: Replace with file…).
    public bool ForItems
    {
        get => _items;
        set
        {
            if (_items == value) return;
            _items = value;
            Filter.PlaceholderText = value ? "Find an item (Master Sword, Hylian Shield…)" : "Find a character (Ruto, Saria…)";
            Sources.GroupWords = value ? SwapSourceList.ItemWords : SwapSourceList.CharacterWords;
            OnlyGood.Caption = OnlyGood.AccessibleName = Sources.GroupWords.Switch;
            Sources.Title = value ? "Items that can be swapped in" : "Characters that can be swapped in";
            Sources.AccessibleName = value ? "Items to swap in" : "Characters to swap in";
            Sources.PlaceOrder = value ? g => g == SwapSourceList.SameKindPlace ? -100 : 0 : SwapSourceList.CharacterPlaceOrder;
            Sources.PlaceStartsOpen = value ? g => g == SwapSourceList.SameKindPlace : g => g == "Link";
            SetTarget(_target, _ontoPlayer, _hasDump);
            ApplyMode();
        }
    }
    bool _items;
    /// The heading changed (another character): for a host that shows it as its title.
    public event Action<string>? HeadingChanged;

    /// False when the host shows <see cref="Heading"/> as its own title (the Characters side panel): the panel
    /// doesn't say it twice, and the list gets that line.
    public bool ShowHeading
    {
        get => _showHeading;
        set { if (_showHeading == value) return; _showHeading = value; _heading.Visible = value; PerformLayout(); Invalidate(); }
    }
    bool _showHeading = true;

    /// A card (the one ShowResult put there, or this panel's own) shows in place of the list.
    public bool HasCard => CardHost.Controls.Cast<Control>().Any(c => !c.IsDisposed);

    // ------------------------------------------------------------------ what MainForm tells it

    /// The character that gets the new model (null: none picked yet).
    public void SetTarget(string? target, bool ontoPlayer, bool hasDump)
    {
        if (_items && target != _target) Sources.ResetPlaces();   // another item: its own groups, the same kind open
        _target = target; _ontoPlayer = ontoPlayer; _hasDump = hasDump;
        ApplyDialogueSwitch();
        string heading = HeadingFor(target, _items);
        if (_heading.Text != heading) { _heading.Text = heading; HeadingChanged?.Invoke(heading); }
        SyncEmptyText();
        Sync();
    }

    /// What the list says when it shows nothing: no dump, no character, a filter that matches nothing, or no sources.
    void SyncEmptyText()
    {
        string one = _items ? "item" : "character", many = _items ? "items" : "characters";
        if (_hasDump && _target != null && Sources.Filter.Length == 0 && Sources.Rows.Count == 0 && Sources.Hidden > 0)
        {
            Sources.EmptyText = $"Only {Sources.GroupWords.Hidden} for {_target}: turn “{Sources.GroupWords.Switch}” off to list them.";
            return;
        }
        Sources.EmptyText = !_hasDump ? $"The {many} are read from your game dump. Set it up, and they show here."
                          : _target == null ? $"Pick the {one} to change in the list on the left. The {many} that can be swapped onto it show here."
                          : Sources.Filter.Length > 0 ? $"No {one} matches “{Sources.Filter}”." : $"No {many} to swap in.";
    }

    public void SetSources(IReadOnlyList<SwapSource> sources)
    {
        Sources.SetSources(sources);
        Sync();
    }

    /// What the swap will do for the selected source (<paramref name="whyNot"/>: why it can't, when Refused).
    public void SetRoute(SwapRoute route, string? whyNot = null)
    {
        _route = route; _whyNot = whyNot;
        Sync();
    }

    /// The working mod (null: none, so a swap makes one) and whether it is on.
    public void SetWorkingMod(string? name, bool on, bool imported)
    {
        _workingMod = name; _modOn = on; _modImported = imported;
        Sync();
    }

    /// The Voices section for the chosen source and target: <paramref name="model"/> (null: none, and the section
    /// hides; <paramref name="note"/> says why in one line, or nothing shows). <paramref name="on"/>: its switch.
    public void SetVoices(Sound.IVoiceEditor? model, string? note = null, bool on = true)
    {
        Voices.SetModel(model, on);
        VoicesFold.Visible = model != null;
        VoicesFold.Summary = Voices.SummaryText;
        VoicesNote.Text = model == null ? note ?? "" : "";
        VoicesNote.Visible = model == null && !string.IsNullOrEmpty(note);
        if (model == null) Voices.Expanded = false;
        ApplyMode();
    }

    /// The voices take the tab: open, expanded, and the list hidden.
    bool VoicesExpanded => VoicesFold.Visible && VoicesFold.Open && Voices.Expanded;

    SwapRoute Route => Sources.Selected == null ? SwapRoute.None : _route;
    string? WhyNot => _route == SwapRoute.Refused ? _whyNot : Sources.Selected?.Unusable;

    GateState CurrentGate() => PrimaryGate(_hasDump, _target, Sources.Selected?.Name, Route, WhyNot, SetUpDump, _items);

    /// Puts every line and the button's state in step with what the panel knows.
    void Sync()
    {
        string? src = Sources.Selected?.Name;
        string? newName = src != null && _target != null ? NewModNameFor(src, _target) : null;
        Primary.Text = PrimaryText(src, _target, Route, _ontoPlayer, _workingMod, newName);
        _tips.SetToolTip(Primary, Primary.Text);
        Into.Text = IntoText(_workingMod);
        _onOff.Text = OnOffText(_workingMod, _modOn, _modImported);
        _tips.SetToolTip(_onOff, OnOffTip(_workingMod, _modOn, _modImported));
        _tips.SetToolTip(Into, $"{IntoText(_workingMod).TrimEnd('▾', ' ')}. The mod the swap is written into: your working mod. Click to pick another, or make a new one.");
        PerformLayout();   // Into is as wide as its text
        Gate.RefreshAll();
        PerformLayout();
        Invalidate();
    }

    // ------------------------------------------------------------------ running

    /// The swap started: the meter takes the button's place, the list waits.
    /// The swap started: the meter takes the button's place, the list waits. With <paramref name="cancel"/> a Cancel
    /// sits beside the meter, where "From a 3D file…" was; it calls <paramref name="cancel"/> once and then says
    /// "Stopping…" (the swap stops after the file it is making). Without it (reading a model for a fit) the meter
    /// keeps the whole row.
    public void BeginRun(Action? cancel = null)
    {
        _mode = Mode.Running;
        _cancel = cancel;
        _stopping = false;
        CancelRun.Text = "Cancel";
        CancelRun.Enabled = true;
        Meter.State = MagicMeter.MeterState.Running;
        Meter.Snap(0);
        RunText.Text = "Starting…";
        ApplyMode();
    }

    /// <param name="file">"target: file" as the swap reports it</param>
    public void Progress(double fraction, string file)
    {
        Meter.Value = fraction;
        RunText.Text = _stopping ? $"Stopping after {file}…" : $"Writing {file}…";
    }

    /// Beside the meter while a swap that can be cancelled runs.
    public Button CancelRun { get; } = new() { Text = "Cancel", UseMnemonic = false, Visible = false };

    Action? _cancel;
    bool _stopping;

    void CancelClicked()
    {
        if (_mode != Mode.Running || _cancel == null || _stopping) return;
        _stopping = true;
        CancelRun.Text = "Stopping…";
        CancelRun.Enabled = false;
        RunText.Text = "Stopping after the file being made…";
        _cancel();
    }

    /// Says what is being done (reading a model before the import screen opens); <paramref name="fraction"/> null:
    /// no share to report (the meter's glint sweeps).
    public void Working(double? fraction, string text)
    {
        Meter.Value = fraction;
        RunText.Text = text;
    }

    /// The swap ended (a card follows, or the list again).
    public void EndRun()
    {
        if (_mode != Mode.Running) return;
        _cancel = null;
        _stopping = false;
        _mode = Mode.List;
        ApplyMode();
    }

    // ------------------------------------------------------------------ the card

    /// Shows a finished swap's card in place of the list. When ShowResult already put a card in
    /// <see cref="CardHost"/>, that one stays; otherwise this panel shows a plain card of its own whose buttons call
    /// <paramref name="run"/> ([Swap another] also goes back to the list).
    public void ShowCard(JobResult result, Func<ResultAction, Task>? run)
    {
        if (CardHost.Controls.Cast<Control>().Any(c => c != _fallback && !c.IsDisposed)) { EnterCard(); return; }
        DropFallback();
        _fallback = new SwapResultView(result, async a =>
        {
            if (a.Verb == ResultVerb.Custom && a.Text == SwapAnotherText) Later(BackToList);
            if (run != null) await run(a);
        }, () => Later(BackToList));
        Theme.Apply(_fallback);
        CardHost.Controls.Add(_fallback);
        EnterCard();
    }

    /// Runs <paramref name="a"/> after the click that asked for it (it disposes the card the button is on).
    void Later(Action a) { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); else a(); }

    /// Back to the list (Swap another, or the card closed). The cards are let go.
    public void BackToList()
    {
        if (_clearing) return;
        _clearing = true;
        try
        {
            foreach (var c in CardHost.Controls.Cast<Control>().ToList()) { CardHost.Controls.Remove(c); c.Dispose(); }
            _fallback = null;
        }
        finally { _clearing = false; }
        _mode = Mode.List;
        ApplyMode();
    }

    void DropFallback()
    {
        if (_fallback == null) return;
        var f = _fallback;
        _fallback = null;
        _clearing = true;
        try { CardHost.Controls.Remove(f); f.Dispose(); }
        finally { _clearing = false; }
    }

    void EnterCard()
    {
        _mode = Mode.Card;
        ApplyMode();
    }

    void CardVisibleChanged(object? sender, EventArgs e)
    {
        if (sender is Control c && !c.Visible && CardHost.Visible && !_clearing) CardGone();
    }

    void CardGone()
    {
        if (_clearing || _mode != Mode.Card) return;
        if (CardHost.Controls.Cast<Control>().Any(c => !c.IsDisposed && c.Visible)) return;
        BackToList();
    }

    void ApplyMode()
    {
        bool card = _mode == Mode.Card, running = _mode == Mode.Running, expanded = VoicesExpanded;
        Sources.Visible = !card;
        CardHost.Visible = card;
        _listArea.Visible = !expanded;
        Filter.Visible = !card && !expanded;
        OnlyGood.Visible = Filter.Visible;
        ApplyDialogueSwitch();
        SyncHidden();
        Voices.Enabled = !running;
        Footer.Visible = !card;
        Primary.Visible = !running && !card;
        _fromFile.Visible = !running && !card;   // items too (the item import: MainForm.ItemImport.cs)
        _run.Visible = running;
        CancelRun.Visible = running && _cancel != null;
        ModelLine.Visible = NoteShown;
        RestoreModel.Visible = RestoreModelShown;
        SwitchMod.Visible = SwitchModShown;
        Gate.RefreshAll();
        PerformLayout();
        Invalidate();
    }

    // ------------------------------------------------------------------ layout (L and S only)

    int L => Metrics.L(this);
    int S => Metrics.S(this);

    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); PerformLayout(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); PerformLayout(); }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = L, s = S, w = ClientSize.Width, h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        // under a side panel's title (no heading of its own) the host's padding is the gap above and below
        int x = s, inner = Math.Max(1, w - 2 * s), y = _showHeading ? s : s / 2, button = (int)Math.Round(1.75 * l);

        if (_showHeading)
        {
            int headH = TextRenderer.MeasureText("Ag", _heading.Font).Height + s / 2;
            _heading.SetBounds(x, y, inner, headH);
            y += headH;
        }
        if (Why.Visible && Why.Text.Length > 0)
        {
            // as tall as it draws (its own measure, which wraps as it paints)
            int whyH = Why.GetPreferredSize(new Size(inner, 0)).Height;
            Why.SetBounds(x, y, inner, whyH);
            y += whyH + s;
        }
        else if (_showHeading) y += s / 2;
        if (NoteShown)
        {
            // the line (wrapped, as tall as it draws), then its button under it at its text's width
            int lineH = TextRenderer.MeasureText(ModelLine.Text, ModelLine.Font, new Size(inner, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            ModelLine.SetBounds(x, y, inner, lineH);
            y += lineH + s / 2;
            foreach (var (b, shown) in new[] { (RestoreModel, RestoreModelShown), (SwitchMod, SwitchModShown) })
            {
                if (!shown) continue;
                int bw = Math.Min(inner, TextRenderer.MeasureText(b.Text, b.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + 2 * l);
                b.SetBounds(x, y, bw, button);
                y += button + s;
            }
        }
        if (Filter.Visible)
        {
            // the filter box and, at its right, "Only good fits" (one row: the list keeps its height)
            // (the switch is centred on the box's line: the row is the box's height)
            var ps = OnlyGood.GetPreferredSize(Size.Empty);
            int sw = OnlyGood.Visible ? Math.Min(inner / 2, ps.Width) : 0, fh = Filter.PreferredHeight;
            Filter.SetBounds(x, y, inner - (sw > 0 ? sw + s : 0), fh);
            if (sw > 0) OnlyGood.SetBounds(x + inner - sw, y + (fh - ps.Height) / 2, sw, ps.Height);
            y += fh + s / 2;
        }
        if (DialogueSwitch.Visible)
        {
            var dp = DialogueSwitch.GetPreferredSize(new Size(inner, 0));
            DialogueSwitch.SetBounds(x, y, Math.Min(inner, dp.Width), dp.Height);
            y += dp.Height + s / 2;
        }

        // the footer, pinned to the bottom, two rows so the list keeps its height:
        // [Into: Malon swap ▾] On: plays after an install
        // [Swap: Malon gets Ruto's model        ] [From a 3D file…]   (the meter takes the whole row while running)
        int fy = 0;
        // Into as wide as its text (the ▾ comes from a fallback font with taller lines: the full button height keeps
        // it drawn), at most two thirds of the row; the on/off line beside it, centred on it
        int intoW = Math.Min(inner * 2 / 3, TextRenderer.MeasureText(Into.Text, Into.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + 2 * l);
        Into.SetBounds(0, fy, intoW, button);
        _onOff.TextAlign = ContentAlignment.MiddleLeft;
        _onOff.SetBounds(intoW + s, fy, Math.Max(0, inner - intoW - s), button);
        fy += button + s / 2;
        // (items have no "From a 3D file…": the button takes the row)
        int fileW = Math.Min(inner / 2, TextRenderer.MeasureText(_fromFile.Text, _fromFile.Font, Size.Empty, TextFormatFlags.NoPrefix).Width + 2 * l);
        Primary.SetBounds(0, fy, Math.Max(0, inner - (fileW > 0 ? fileW + s : 0)), button);
        _fromFile.SetBounds(inner - fileW, fy, fileW, button);
        // while running: the meter and its line, with Cancel where From a 3D file was (wide enough for "Stopping…")
        int cancelW = Math.Min(inner / 3, Math.Max(TextRenderer.MeasureText("Cancel", CancelRun.Font, Size.Empty, TextFormatFlags.NoPrefix).Width,
                                                   TextRenderer.MeasureText("Stopping…", CancelRun.Font, Size.Empty, TextFormatFlags.NoPrefix).Width) + 2 * l);
        CancelRun.SetBounds(inner - cancelW, fy, cancelW, button);
        _run.SetBounds(0, fy, _mode == Mode.Running && _cancel != null ? Math.Max(0, inner - cancelW - s) : inner, button);
        int meterH = Math.Max(Metrics.Px(this, 10), s + s / 2);
        Meter.SetBounds(0, 0, _run.Width, meterH);
        RunText.SetBounds(0, meterH + s / 4, _run.Width, Math.Max(l, button - meterH - s / 4));
        fy += button;
        int footerH = Footer.Visible ? fy : 0, bottom = _showHeading ? s : 0;
        Footer.SetBounds(x, h - bottom - footerH, inner, footerH);

        int listBottom = Footer.Visible ? Footer.Top - s : h - bottom;

        // the voices between the list and the footer: a line when the source has none to give; the fold closed (its
        // header), open (up to three fifths of the room, at least what it needs to be used), or expanded (all of it)
        if (VoicesNote.Visible)
        {
            int noteH = Metrics.L(VoicesNote) + s / 2;
            VoicesNote.SetBounds(x, listBottom - noteH, inner, noteH);
            listBottom -= noteH + s / 2;
        }
        if (VoicesFold.Visible)
        {
            int header = VoicesFold.HeaderHeight, room = Math.Max(0, listBottom - y);
            int body = 0;
            if (VoicesFold.Open)
            {
                int most = Math.Max(0, room - header);
                body = Voices.Expanded ? most
                     : Math.Min(most, Math.Min(Voices.PreferredHeightFor(inner), Math.Max(Voices.MinimumHeightFor(inner), room * 3 / 5 - header)));
            }
            _voicesBody = body;
            VoicesFold.SetBounds(x, listBottom - header - body, inner, header + body);
            listBottom = VoicesFold.Top - s / 2;
        }
        _listArea.SetBounds(x, y, inner, Math.Max(0, listBottom - y));
        Sources.SetBounds(0, 0, _listArea.Width, _listArea.Height);
        CardHost.SetBounds(0, 0, _listArea.Width, _listArea.Height);
    }
}

/// The plain result card the Swap panel shows when MainForm.ShowResult has not put a ResultCard in:
/// a gold frame with the tone bar, the title, the summary, up to 3 problems (then "+N more · Details"), and a
/// wrapping row of the card's actions with ×.
internal sealed class SwapResultView : Panel
{
    readonly JobResult _result;
    readonly Label _title = new() { AutoSize = false, UseMnemonic = false, Tag = "gold" };
    readonly Label _summary = new() { AutoSize = false, UseMnemonic = false };
    readonly List<Label> _problems = [];
    readonly FlowLayoutPanel _actions = new() { WrapContents = true, FlowDirection = FlowDirection.LeftToRight, AutoSize = false, Tag = "card" };
    readonly Button _close = new() { Text = "×", UseMnemonic = false, AccessibleName = "Close the card" };

    public SwapResultView(JobResult result, Func<ResultAction, Task> run, Action close)
    {
        _result = result;
        Tag = "card";
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
        AccessibleRole = AccessibleRole.Grouping;
        AccessibleName = result.Title;
        _title.Font = Theme.Shared(Theme.FontKind.Title, 11f);
        _title.Text = result.Title;
        _summary.Text = result.Summary.Replace("\r\n\r\n", "\r\n");
        foreach (var p in result.Problems.Take(3)) _problems.Add(new Label { Text = "⚠ " + p, AutoSize = false, UseMnemonic = false, Tag = "warn" });
        if (result.Problems.Count > 3)
        {
            var more = new Label { Text = $"+{result.Problems.Count - 3} more · Details", AutoSize = false, UseMnemonic = false, Tag = "gold", Cursor = Cursors.Hand };
            var details = result.Actions.FirstOrDefault(a => a.Verb == ResultVerb.Details);
            if (details != null) more.Click += async (_, _) => await run(details);
            _problems.Add(more);
        }
        bool first = true;
        foreach (var a in result.Actions)
        {
            var b = new Button { Text = a.Text, AutoSize = true, UseMnemonic = false, Tag = first ? "primary" : null };
            first = false;
            b.Click += async (_, _) => await run(a);
            _actions.Controls.Add(b);
        }
        _close.Click += (_, _) => close();
        Controls.Add(_title);
        Controls.Add(_close);
        Controls.Add(_summary);
        foreach (var p in _problems) Controls.Add(p);
        Controls.Add(_actions);
    }

    int L => Metrics.L(this);
    int S => Metrics.S(this);

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        int l = L, s = S, bar = Math.Max(3, s / 2), x = bar + 2 * s, w = Math.Max(1, ClientSize.Width - x - 2 * s), y = 2 * s;
        int closeW = (int)Math.Round(1.75 * l);
        _close.SetBounds(ClientSize.Width - 2 * s - closeW, s, closeW, closeW);
        int titleH = TextRenderer.MeasureText(_title.Text, _title.Font, new Size(Math.Max(1, w - closeW - s), 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        _title.SetBounds(x, y, Math.Max(1, w - closeW - s), titleH);
        y += titleH + s;
        int sumH = TextRenderer.MeasureText(_summary.Text, _summary.Font, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        _summary.SetBounds(x, y, w, sumH);
        y += sumH + s;
        foreach (var p in _problems)
        {
            // measured, not one line: "⚠" comes from a fallback font whose lines are taller
            int ph = TextRenderer.MeasureText(p.Text, p.Font, new Size(w, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
            p.SetBounds(x, y, w, ph); y += ph + s / 2;
        }
        y += s;
        int button = (int)Math.Round(1.75 * l);
        foreach (Control b in _actions.Controls) { b.AutoSize = false; b.Height = button; b.Width = TextRenderer.MeasureText(b.Text, b.Font).Width + 2 * l; b.Margin = new Padding(0, 0, s, s); }
        int actionsH = Math.Max(button + s, _actions.GetPreferredSize(new Size(w, 0)).Height);
        _actions.SetBounds(x, y, w, actionsH);
        // as tall as what it holds (docked at the top of the card host)
        int want = y + actionsH + s;
        if (Dock == DockStyle.Top && Height != want) Height = want;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        int s = S;
        using (var b = new SolidBrush(Theme.ToneColor(_result.Tone))) g.FillRectangle(b, Metrics.Px(this, 2), Metrics.Px(this, 2), Math.Max(3, s / 2), ClientSize.Height - 2 * Metrics.Px(this, 2));
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float pw = Metrics.Px(this, 2f);
        var r = new RectangleF(pw / 2, pw / 2, ClientSize.Width - pw, ClientSize.Height - pw);
        using var pen = Theme.GoldPen(r, pw);
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }
}
