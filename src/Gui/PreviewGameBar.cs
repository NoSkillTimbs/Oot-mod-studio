using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.GameDraw;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// The preview's "as in game" switches: detail level, worn tunic, the game's gauntlets and boots, vertex colours. It
/// asks GameDrawModel what the game draws for the shown model and puts that on the viewport (GameDrawScene). Every
/// switch starts at the picture the preview always showed (nearest level, Kokiri tunic, no gauntlets or boots, no
/// vertex colours), so nothing changes until the user picks.
///
/// <paramref name="readPlain"/>: a romfs path as the shown model's place has it (the mod over the game, or the game),
/// plain; null when neither has it. The tunic and gear switches work when the shown model is the one the adult
/// player's ModelInfo names there; for other models they are off with a note in their tooltip. Any recognised character
/// gets the game's helper-bone rule (<see cref="ActorsShown"/>).
public sealed class PreviewGameBar : CentredRows
{
    readonly ModelViewport _vp;
    readonly Func<string, byte[]?> _read;
    readonly ComboBox _detail = Combo("Near", "Middle", "Far");
    readonly ComboBox _tunic = Combo("Kokiri tunic", "Goron tunic", "Zora tunic");
    readonly ComboBox _gloves = Combo("No gauntlets", "Silver Gauntlets", "Golden Gauntlets");
    readonly ComboBox _boots = Combo("No boots", "Iron Boots", "Hover Boots");
    readonly ToggleField _colours = new("Vertex colours", false) { Margin = new Padding(10, 0, 4, 0) };
    readonly ToggleField _clips = new("Clips", false) { Margin = new Padding(10, 0, 4, 0) };
    readonly OwnedToolTip _clipTip = new() { InitialDelay = 0, ReshowDelay = 0 };   // the bar's own; disposed with it
    int _ticket, _clipTicket;
    List<(Vector3 At, string Text)> _clipPoints = [];
    string? _clipShown;
    bool _quiet;

    /// The state the switches show.
    public GameDrawState State { get; private set; } = GameDrawState.Default;
    /// The last applied scene's notes (what was left out and why), for the tooltip and tests.
    public IReadOnlyList<string> Notes { get; private set; } = [];
    /// The actor the shown model was recognised as (null: none).
    public string? Actor { get; private set; }
    /// It is one that wears the game's tunics, gauntlets and boots (else those switches are off).
    bool Dressed => Actor != null && GameDrawModel.WearsArmourActors(Actor);
    /// The actors the shown model may be, besides the players (the catalog knows them).
    public Func<IEnumerable<string>>? ActorsShown { get; set; }
    /// The vertex colour switch: a way of viewing the model, so it sits in the preview's View row.
    public ToggleField Colours => _colours;
    /// The last apply (tests wait on it).
    public Task Applied { get; private set; } = Task.CompletedTask;

    public PreviewGameBar(ModelViewport vp, Func<string, byte[]?> readPlain)
    {
        _vp = vp; _read = readPlain;
        Row(Caption("As in game:"), _detail, _tunic, _gloves, _boots, _clips);
        foreach (var c in new[] { _detail, _tunic, _gloves, _boots }) c.SelectedIndexChanged += (_, _) => Changed();
        _colours.CheckedChanged += (_, _) => _vp.ShowVertexColours = _colours.Checked;
        _clips.CheckedChanged += (_, _) => ClipsApplied = ShowClips();
        Ui.Tip(_clips, "Tint red where the body goes through what the game draws over it (the worn gauntlets, boots and tunic picked here), in the pose shown. Point at a red patch to see which piece and how deep.");
        _vp.MouseMove += (_, e) => HoverClip(e.Location);
        _vp.MouseLeave += (_, _) => { if (!_clipTip.IsDisposed) _clipTip.Hide(_vp); _clipShown = null; };
        Ui.Tip(_detail, "Which detail level the game's models draw: Near is the closest (the preview's usual picture), Far the one seen from a distance. The distance at which the game switches isn't known.");
        Ui.Tip(_colours, "A look at the raw data, not how the game looks: multiplies the colours by the file's vertex colours, on materials whose shader reads them. The game uses them as masks (shading, dirt, blending).");
        _vp.ModelChanged += (_, _) => { if (!IsDisposed) Applied = Apply(); };
        Theme.Apply(this);
        Action restyle = () => Theme.Apply(this);
        Theme.Changed += restyle;
        Disposed += (_, _) => { Theme.Changed -= restyle; _clipTip.Dispose(); };
        Recognise();
    }

    static ComboBox Combo(params string[] items)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 128, Margin = new Padding(4, 2, 4, 2) };
        c.Items.AddRange(items);
        c.SelectedIndex = 0;
        return c;
    }

    /// Sets the switches (tests, or a host restoring them) and applies.
    public Task Set(GameDrawState state)
    {
        _quiet = true;
        _detail.SelectedIndex = (int)state.Detail; _tunic.SelectedIndex = (int)state.Tunic;
        _gloves.SelectedIndex = (int)state.Gauntlets; _boots.SelectedIndex = (int)state.Boots;
        _quiet = false;
        State = state;
        return Applied = Apply();
    }

    void Changed()
    {
        if (_quiet) return;
        State = new GameDrawState((Tunic)_tunic.SelectedIndex, (Gauntlets)_gloves.SelectedIndex, (Boots)_boots.SelectedIndex, (DetailLevel)_detail.SelectedIndex);
        Applied = Apply();
    }

    // (the player in the default state still goes through the plan: the wearer alone, nothing hidden, nearest level,
    // and the game's helper-bone rule on the wrists and elbows, which leaves the bind pose as it is)

    /// The actor whose drawn model the viewport shows: the one whose ModelInfo (as the place has it) names the shown
    /// model's file, a player first.
    void Recognise()
    {
        Actor = null;
        if (_vp.Model is { } m)
            try
            {
                var docs = new PackActorDocs(_read);
                Actor = new[] { "Player_Adult", "Player_Child" }.Concat(ActorsShown?.Invoke() ?? []).FirstOrDefault(a =>
                    GameDrawModel.ModelOf(docs, a) is { } path && string.Equals(Path.GetFileName(path), m.Name, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception) { }
        bool player = Dressed;
        foreach (var c in new[] { _tunic, _gloves, _boots }) c.Enabled = player;
        Ui.Tip(_tunic, player ? "The tunic the game would draw on this model: the Goron and Zora tunics are their own models, and hide the body's material groups the game lists."
                              : "Only the adult player's model wears the game's tunics, gauntlets and boots.");
    }

    async Task Apply()
    {
        int ticket = ++_ticket;
        Recognise();
        var model = _vp.Model;
        if (model == null) return;
        var state = State;
        if (Actor == null)
        {
            // the picture as it always was, at the chosen level
            GameDrawScene.Clear(_vp);
            _vp.DetailLevel = (int)state.Detail;
            Notes = state.WearsArmour ? ["This model isn't the adult player's: no tunic or gear drawn."] : [];
            _vp.Invalidate();
            return;
        }
        string actor = Actor;
        if (!Dressed) state = new GameDrawState(Detail: state.Detail);   // (the tunic and gear switches are off)
        GameDrawScene? scene = null;
        try
        {
            scene = await Task.Run(() =>
            {
                var plan = GameDrawModel.Resolve(new PackActorDocs(_read), actor, state);
                return GameDrawScene.Make(plan, model, rel => _read(rel) is { } plain ? PreviewModelLoader.Load(plain, Path.GetFileName(rel)) : null);
            });
        }
        catch (Exception e) { Notes = [$"Couldn't work out what the game draws: {e.Message}"]; }
        if (ticket != _ticket || IsDisposed || !ReferenceEquals(_vp.Model, model)) return;
        if (scene == null) { GameDrawScene.Clear(_vp); _vp.Invalidate(); return; }
        // the armour's textures, before it is drawn (the viewport would otherwise decode them while drawing)
        if (_vp.Textures is Preview.Textures.TextureLibrary lib)
            try { await lib.PrefetchAsync(scene.Bound.SelectMany(b => b.Model.Materials).SelectMany(PreviewPictures.Colours).Distinct().ToList()); } catch (Exception) { }
        if (ticket != _ticket || IsDisposed || !ReferenceEquals(_vp.Model, model)) return;
        scene.Apply(_vp);
        Notes = scene.Notes;
        Ui.Tip(this, Notes.Count > 0 ? string.Join("\n", Notes) : "");
        _vp.Invalidate();
        if (_clips.Checked) ClipsApplied = ShowClips();
    }

    // ------------------------------------------------------------------ the clip patches

    /// The last clip check shown (tests wait on it), its list (null: off or nothing worn) and the switch.
    public Task ClipsApplied { get; private set; } = Task.CompletedTask;
    public Import.Fit.ClipReport? ClipReport { get; private set; }
    public bool ShowsClips { get => _clips.Checked; set => _clips.Checked = value; }

    /// Runs the clip check for the worn state and the pose shown (off the window's thread) and tints the patches red.
    async Task ShowClips()
    {
        int ticket = ++_clipTicket;
        var model = _vp.Model;
        if (!_clips.Checked || model == null || !Dressed)
        {
            ClipReport = null; _clipPoints = [];
            _vp.SetHighlight(null); _vp.Invalidate();
            return;
        }
        var state = State; string actor = Actor!;
        var pose = _vp.CurrentPose; var helper = _vp.HelperRule;
        Import.Fit.ClipReport? rep = null; List<(Vector3, string)> points = [];
        try
        {
            (rep, points) = await Task.Run(() =>
            {
                var docs = new PackActorDocs(_read);
                var set = Import.Fit.ClipPieces.For(docs, actor, model, _read, _read, items: false);
                // the pieces worn in this state only
                var worn = set.Pieces.Where(p => p.Name == WornName(state)).ToList();
                var p0 = GamePose.Apply(model, pose ?? Pose.Bind(model), helper);
                var poses = new List<Import.Fit.CheckPose> { new("shown", "in the pose shown", p0) };
                var r = Import.Fit.ClipCheck.Run(model, worn, poses);
                var w = model.World(p0);
                var skin = new System.Numerics.Matrix4x4[w.Length];
                for (int i = 0; i < w.Length; i++) skin[i] = model.Bones[i].InverseBind * w[i];
                var pts = new List<(Vector3, string)>();
                var skinned = new Dictionary<int, Vector3[]>();
                foreach (var c in r.Clips)
                    foreach (var (k, v) in c.Patch.Where((_, i) => i % 3 == 0))
                        pts.Add(((skinned.TryGetValue(k, out var sp) ? sp : skinned[k] = Import.Fit.ClipCheck.SkinAll(model.Meshes[k], skin))[v], $"{c.Part} through the {c.Piece}: {r.Pieces.First(x => x.Piece.Name == c.Piece).Depth[k][v] * 1000:0} mm here, {c.MaxMm:0} mm at most"));
                return (r, pts);
            });
        }
        catch (Exception e) { Notes = [.. Notes, $"The clip check couldn't run: {e.Message}"]; }
        if (ticket != _clipTicket || IsDisposed || !ReferenceEquals(_vp.Model, model)) return;
        ClipReport = rep; _clipPoints = points;
        _vp.SetHighlight(rep?.Highlight());
        Ui.Tip(_clips, rep == null ? "The clip check couldn't run." : rep.Pieces.Count == 0 ? "Nothing worn: pick gauntlets, boots or a tunic here to see where the body goes through them."
            : rep.Clips.Any() ? string.Join("\n", rep.Clips.Select(c => c.Sentence)) : $"No clips with the {string.Join(", ", rep.Pieces.Select(p => p.Piece.Name))} in this pose.");
        _vp.Invalidate();
    }

    static string WornName(GameDrawState s) =>
        s.Gauntlets == Gauntlets.Silver ? "Silver Gauntlets" : s.Gauntlets == Gauntlets.Golden ? "Golden Gauntlets"
        : s.Boots == Boots.Iron ? "Iron Boots" : s.Boots == Boots.Hover ? "Hover Boots"
        : s.Tunic == Tunic.Goron ? "Goron Tunic" : s.Tunic == Tunic.Zora ? "Zora Tunic" : "";

    /// Names the piece and depth under the mouse (the nearest red point within 12 pixels).
    void HoverClip(Point at)
    {
        if (IsDisposed || _clipTip.IsDisposed || !_clips.Checked || _clipPoints.Count == 0) return;
        string? best = null; float bd = 144;
        foreach (var (p, text) in _clipPoints)
            if (_vp.ToScreen(p) is { } s) { float d = (s.X - at.X) * (s.X - at.X) + (s.Y - at.Y) * (s.Y - at.Y); if (d < bd) { bd = d; best = text; } }
        if (best == _clipShown) return;
        _clipShown = best;
        if (best == null) _clipTip.Hide(_vp); else _clipTip.Show(best, _vp, at.X + 14, at.Y + 14);
    }
}
