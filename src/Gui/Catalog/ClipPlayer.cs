using System.Diagnostics;
using OotModStudio.Catalog;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// What a clip player needs from the window it lives in.
public interface IClipHost
{
    /// An animation set as the game has it, or (with <paramref name="useMods"/>) as the mods change it; null
    /// when it couldn't be read (the host has said why).
    Task<AnimationArchive?> LoadSet(AnimArchive set, bool useMods);
    void Log(string text);
    void Status(string text);
}

/// The frame counter of a player bar ("12 / 80"). It paints itself on the preview frame's own colour: a
/// transparent label there asks the whole frame to repaint under it every time its text changes, which while a
/// clip plays is every frame.
public sealed class FrameCounter : Control
{
    string _text = "";

    public FrameCounter()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false);
        Size = new Size(92, 28);
        TabStop = false;
    }

    /// How many times the text actually changed (tests).
    public int Changes { get; private set; }

    public void Set(int frame, int frames) => SetText($"{frame} / {frames}");
    public void Clear() => SetText("");

    void SetText(string text)
    {
        if (text == _text) return;
        _text = text; Changes++;
        Invalidate();
    }

    public string Shown => _text;

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Sky.On) Sky.PaintBehind(this, e.Graphics); else e.Graphics.Clear(Theme.Back);   // Dark: over the sky
        TextRenderer.DrawText(e.Graphics, _text, Font, new Rectangle(4, 0, Width - 4, Height), Theme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

/// Plays a character's clips on a model in a 3D preview: the one animation player behind the Characters, Items
/// and Models tabs. It owns the playback state (clip, binding, pose, frame, cloth) and the controls that drive it
/// (the bar under the preview, the Animate switches); the tab shows a model with <see cref="Show"/> and starts
/// a clip with <see cref="Play"/>.
///
/// Results that arrive after the tab moved on are dropped here, once: a clip whose set finished loading after
/// another clip was picked or another model was shown is never applied.
public sealed class ClipPlayer
{
    readonly IClipHost _host;
    readonly Button _playPause = new() { Text = "▶", Width = 44, Height = 28, Margin = new Padding(0, 2, 2, 0) };
    readonly TrackBar _scrub = new() { TickStyle = TickStyle.None, Minimum = 0, Maximum = 1, Height = 30, Width = 170, Margin = new Padding(4, 2, 4, 0) };
    readonly FrameCounter _counter = new() { Margin = new Padding(3, 3, 3, 0) };
    readonly ComboBox _speed = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70, Margin = new Padding(4, 4, 4, 0) };
    readonly ToggleField _loop = new("Loop", true) { Margin = new Padding(6, 4, 0, 0) };
    readonly ToggleField _eyes = new("Eye movement", true), _mouth = new("Mouth movement", true), _face = new("Facial expressions", true), _cloth = new("Hair & cloth sway", true);
    readonly Stopwatch _clock = new();
    static readonly float[] Speeds = [0.25f, 0.5f, 1f, 2f];

    SkeletalClip? _clip; ClipBinding? _binding; MaterialClip? _faceClip; VisibilityClip? _vis;
    Pose? _pose; ClothSim? _clothSim;
    GameClothPlayer? _hair;            // the shown model's hair and collar by its own cloth file, once that is read
    Func<ClipBinding>? _bindAgain;     // another binding of the clip, for the hair: it samples on a worker
    IReadOnlyCollection<string> _pieces = [];
    double _lastTick;
    int _loading;
    int _generation;   // bumps whenever what should be on screen changes: a result from an older generation is dropped
    EventHandler? _tick;

    public ClipPlayer(IClipHost host)
    {
        _host = host;
        _speed.Items.AddRange(["0.25×", "0.5×", "1×", "2×"]); _speed.SelectedIndex = 2;
        _playPause.Click += (_, _) =>
        {
            // nothing picked yet: the tab plays the first animation in its list instead of doing nothing
            if (_clip == null) { PlayRequested?.Invoke(); return; }
            SetPlaying(!Playing);
        };
        _scrub.Scroll += (_, _) => { SetPlaying(false); Frame = _scrub.Value; ApplyFrame(); };
        foreach (var t in new[] { _eyes, _mouth, _face }) t.CheckedChanged += (_, _) => ApplyFrame();
        BallForm.Visible = false;
        BallForm.CheckedChanged += (_, _) => ApplyForm();
        Bar = BuildBar();
        AnimateSwitches = BuildSwitches();
        // as tall as its words, and no room at all without any
        void FitNote()
        {
            Note.Visible = Note.Text.Length > 0;
            if (Note.AutoEllipsis || Note.Width < 40 || Note.Text.Length == 0) return;
            int h = TextRenderer.MeasureText(Note.Text, Note.Font, new Size(Note.Width, 0), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + 2;
            if (Note.Height != h) Note.Height = h;
        }
        Note.TextChanged += (_, _) => FitNote(); Note.SizeChanged += (_, _) => FitNote(); Note.FontChanged += (_, _) => FitNote();
        FitNote();
    }

    // ------------------------------------------------------------------ what the tab places

    /// Play / pause, scrub, frame, speed, loop: goes along the bottom of the preview frame (36 px; reserve 38).
    public Control Bar { get; }
    /// Eyes, mouth, face, cloth: a 2 × 2 grid of switches.
    public Control AnimateSwitches { get; }
    public ToggleField BallForm { get; } = new("Curled up (alternate form)", false);
    /// One or two lines about the clip that plays: what it is retargeted onto, how well, whether it stretches.
    public Label Note { get; } = new() { Dock = DockStyle.Top, Height = 34, Tag = "muted" };

    /// Shown while the hair is moved by the character's own cloth file.
    public Label HairNote { get; } = new() { Dock = DockStyle.Top, Height = 20, Tag = "muted", UseMnemonic = false, AutoEllipsis = true, Text = GameClothPlayer.Approximate, Visible = false };

    /// The name of the character clips are retargeted onto, for the note.
    public Func<string>? PlayOnName { get; set; }
    /// Whether the clips are the player's (Link's): a swap onto the player leaves his face tracks out.
    public Func<bool>? PlayerCharacter { get; set; }
    /// A frame of the clip is on screen (a second character dances along, <see cref="DuoPartner"/>).
    public event Action? FrameShown;
    /// Play was pressed with no clip chosen.
    public event Action? PlayRequested;
    /// A clip started: its worst bone stretch on this model (the clip lists remember it).
    public event Action<ClipRef, float>? Measured;

    // ------------------------------------------------------------------ state

    public ModelViewport? Viewport { get; private set; }
    /// The model clips play on.
    public PreviewModel? Model { get; private set; }
    /// The model the clips were made for (the selected character's): the same as <see cref="Model"/> unless
    /// they are played on another character.
    public PreviewModel? MadeFor { get; private set; }
    public bool Retargeted => !ReferenceEquals(Model, MadeFor);
    /// How the game plays the clips on <see cref="Model"/> (its own sets, a swap's retarget, another body).
    public ClipPlayback Playback { get; private set; } = ClipPlayback.Own;
    public ClipRef? Current { get; private set; }
    public bool HasClip => _clip != null;
    public bool Playing { get; private set; }
    public float Frame { get; private set; }
    public int FrameCount => _clip?.FrameCount ?? 0;

    // ------------------------------------------------------------------ operations

    /// The preview this player drives. The viewport animates only while a clip plays, so a paused or hidden
    /// preview costs nothing.
    public void Attach(ModelViewport? vp)
    {
        if (ReferenceEquals(vp, Viewport)) return;
        if (Viewport != null && _tick != null) { Viewport.BeforeRender -= _tick; if (!Viewport.IsDisposed) Viewport.Animate = false; }
        if (Viewport != null) { Viewport.JointGrabbed -= OnJointGrabbed; Viewport.PlayToggleRequested -= OnPlayToggle; Viewport.ClipState = null; }
        Viewport = vp;
        if (vp == null) return;
        _tick = (_, _) => Tick();
        vp.BeforeRender += _tick;
        // the skeleton editor: grabbing a joint pauses on this frame; a move applies to this frame only when the user paused
        vp.JointGrabbed += OnJointGrabbed;
        vp.PlayToggleRequested += OnPlayToggle;
        vp.ClipState = () => _clip == null ? (null, false) : ((int)Frame, !Playing && !_grabPaused);
        vp.Animate = Playing;
    }

    /// A model is on screen (or none): playback stops, the clip is forgotten and anything still loading for the
    /// previous model is dropped. <paramref name="madeFor"/>: the model the clips belong to when it isn't this one.
    /// <paramref name="playback"/>: how the game plays them on it; by default worked out from the two models (a model
    /// marked as a mod's swap plays as the game retargets it, see <see cref="ClipPlayback"/>).
    /// <paramref name="modClips"/>: it plays the animations as the mods change them (a mod's model does, whose sets are
    /// fitted to it), else the game's own. It belongs to the model: the game's clips stretch a model a mod fitted its sets to.
    /// <paramref name="cloth"/>: reads the cloth files it moves with in the game (on a worker), for its hair and collar; null, or
    /// a model without any: all of it sways as <see cref="ClothSim"/> has it.
    public void Show(PreviewModel? model, bool modClips, PreviewModel? madeFor = null, ClipPlayback? playback = null, Func<IReadOnlyList<byte[]>>? cloth = null)
    {
        ModClips = modClips;
        _generation++;
        SetPlaying(false);
        Model = model; MadeFor = madeFor ?? model;
        Playback = playback ?? ClipPlayback.For(model, MadeFor, PlayerCharacter?.Invoke() == true);
        _clip = null; _binding = null; _faceClip = null; _vis = null; _clothSim = null; Current = null;
        _hair = null; _bindAgain = null; _pieces = []; SayHair(false);
        if (Viewport != null) { Viewport.TextureOverride = null; Viewport.MapOverride = null; }   // the last clip's face belongs to the last model
        _pose = model != null ? Pose.Bind(model) : null;
        Frame = 0;
        _scrub.Value = 0;
        _counter.Clear();
        BallForm.Visible = model?.HasAlternateForm == true;
        ApplyForm();
        if (model != null && cloth != null) HairLoading = LoadHair(model, cloth);
    }

    /// The last reading of a shown model's cloth (tests wait for it).
    internal Task HairLoading { get; private set; } = Task.CompletedTask;

    async Task LoadHair(PreviewModel model, Func<IReadOnlyList<byte[]>> cloth)
    {
        GameClothPlayer? made;
        try { made = await Task.Run(() => GameClothPlayer.Load(model, cloth())); }
        catch (Exception e) when (Import.Check.DressCheck.Expected(e)) { _host.Log($"The hair sways as before: its cloth couldn't be read ({e.Message})"); return; }
        if (made == null || !ReferenceEquals(model, Model)) return;
        _hair = made;
        made.Wear(_pieces);
        made.Started += () => { if (Viewport is { IsDisposed: false, IsHandleCreated: true } vp) vp.BeginInvoke(ShowStanding); };
        UseHair();
        ShowStanding();
    }

    /// What <see cref="Wear"/> was last given for the shown model.
    public IReadOnlyCollection<string> OnBack => _pieces;

    /// The equipment shown on the back, by its shapes' names in cloth files: the hair rests on it (<see cref="GameClothPlayer.Wear"/>).
    public void Wear(IReadOnlyCollection<string> pieces) { _pieces = pieces; _hair?.Wear(pieces); ShowStanding(); }

    void ShowStanding() { if (!Playing && _hair != null && Viewport is { IsDisposed: false }) ApplyFrame(); }

    /// The clip that plays, given to the hair with a binding of its own.
    void UseHair()
    {
        if (_clip is { } clip && _bindAgain?.Invoke() is { } bind) _hair?.Use(new((f, p) => { bind.ResetUnbound(p); clip.Sample(f, p, bind); }, clip.FrameCount, clip.Loop));
        else _hair?.Use(null);
    }

    bool _hairSaid;
    internal bool HairSaid => _hairSaid;
    internal int HairSteps => _hair?.Steps ?? 0;
    void SayHair(bool played) { if (_hairSaid == played) return; _hairSaid = played; HairNote.Visible = played; }

    /// Whose animations the shown model plays (<see cref="Show"/>).
    public bool ModClips { get; private set; } = true;

    /// Loads the clip's set and plays the clip on the model. False when it wasn't started: no model, the clip
    /// isn't in the set, or the tab moved on (another clip or model) while the set was loading.
    public async Task<bool> Play(ClipRef r)
    {
        var model = Model;
        if (model == null || Viewport == null) return false;
        int mine = ++_generation;
        _host.Status($"Loading {CatalogRules.ShortArchive(r.Archive.Name)}…");
        _loading++;
        AnimationArchive? arc;
        try { arc = await _host.LoadSet(r.Archive, ModClips); }
        finally { if (--_loading == 0) _host.Status(""); }
        if (mine != _generation || !ReferenceEquals(model, Model)) return false;   // another clip was picked or another model is shown
        var clip = arc?.FindSkeletal(r.Clip.Name);
        if (clip == null) { if (arc != null) _host.Log($"{r.Clip.Name} isn't a skeletal animation in {r.Archive.Name}."); return false; }
        var playback = Playback;
        bool same = playback.Mode == ClipPlayback.Kind.Own;
        _clip = clip;
        Current = r;
        Viewport.JointEdits.UseClip(JointKey(r.Archive.Path, clip.Name), clip.Loop ? clip.FrameCount : 0);   // one-frame joint edits belong to their clip
        _binding = playback.Bind(clip, model, r.Archive);
        _bindAgain = () => playback.Bind(clip, model, r.Archive);
        UseHair();
        // Face texture swaps of the same name (or the archive's first) drive eyes/mouth when the clip has none of its own.
        _faceClip = arc!.Material.FirstOrDefault(m => m.Name == clip.Name && m.HasTexturePatterns) ?? (same ? arc.Material.FirstOrDefault(m => m.HasTexturePatterns) : null);
        _vis = arc.Visibility.FirstOrDefault(x => x.Name == clip.Name);
        _pose = Pose.Bind(model);
        // Physics bones the clip leaves still get the preview cloth simulation.
        var animated = new HashSet<int>();
        for (int j = 0; j < _binding.Bones.Count; j++)
            if (_binding.Bones[j].TargetBone >= 0 && clip.Tracks[j].IsAnimated && !clip.Tracks[j].Name.StartsWith("Ph_", StringComparison.Ordinal)) animated.Add(_binding.Bones[j].TargetBone);
            else if (_binding.Bones[j].TargetBone >= 0 && clip.Tracks[j].AnimatesRotation) animated.Add(_binding.Bones[j].TargetBone);
        _clothSim = new ClothSim(model, animated) { Horse = ClothSim.HorseFor(clip.Name, model) };   // riding clips: skirts drape over the (unseen) horse
        Frame = 0;
        _scrub.Maximum = Math.Max(1, clip.FrameCount);
        Note.Text = NoteFor(clip, _binding, playback, r.Archive.Cutscene != null, PlayOnName?.Invoke() ?? model.Name);
        float dist = ClipHealth.Distortion(clip, _binding, model);
        Measured?.Invoke(r, dist);
        if (dist > ClipHealth.Threshold) Note.Text += $"  ⚠ This animation stretches this model's bones by up to {dist:P0}; it was made for a different body.";
        SetPlaying(true);
        return true;
    }

    /// Pauses the clip on a frame of it.
    public void PauseAt(float frame)
    {
        SetPlaying(false);
        Frame = Math.Clamp(frame, 0, Math.Max(0, FrameCount));
        _scrub.Value = Math.Clamp((int)Frame, _scrub.Minimum, _scrub.Maximum);
        ApplyFrame();
    }

    /// Plays a clip that is in no set yet on the model: the chooser of "Swap animation…" shows a retargeted clip
    /// this way before it is written, bound as the list will play it once it is. False without a model or a preview.
    public bool PlayClip(SkeletalClip clip, string note, bool cutscene = false)
    {
        var model = Model;
        if (model == null || Viewport == null) return false;
        ++_generation;
        _clip = clip;
        Current = null;
        Viewport.JointEdits.UseClip(JointKey("", clip.Name), clip.Loop ? clip.FrameCount : 0);
        _binding = Playback.Bind(clip, model, cutscene);
        var how = Playback;
        _bindAgain = () => how.Bind(clip, model, cutscene);
        UseHair();
        _faceClip = null; _vis = null;
        _pose = Pose.Bind(model);
        var animated = new HashSet<int>();
        for (int j = 0; j < _binding.Bones.Count; j++)
            if (_binding.Bones[j].TargetBone >= 0 && (clip.Tracks[j].IsAnimated || clip.Tracks[j].AnimatesRotation)) animated.Add(_binding.Bones[j].TargetBone);
        _clothSim = new ClothSim(model, animated) { Horse = ClothSim.HorseFor(clip.Name, model) };
        Frame = 0;
        _scrub.Maximum = Math.Max(1, clip.FrameCount);
        Note.Text = note;
        SetPlaying(true);
        return true;
    }

    /// The line under the preview about how the clip plays.
    internal static string NoteFor(SkeletalClip clip, ClipBinding b, ClipPlayback playback, bool cutscene, string onto)
    {
        string missing = b.Unmatched.Count > 0 ? $" (missing: {string.Join(", ", b.Unmatched.Take(4))}{(b.Unmatched.Count > 4 ? "…" : "")})" : "";
        return playback.Mode switch
        {
            ClipPlayback.Kind.Own => $"{clip.Name}: plays on its own skeleton.",
            ClipPlayback.Kind.Swapped when cutscene => $"{clip.Name}: a cutscene clip; the game plays it as stored (a swap ships it re-fitted).",
            ClipPlayback.Kind.Swapped => $"{clip.Name}: retargeted as the game plays the swap: {b.MatchScore:P0} of the body bones match{missing}" +
                                         (playback.LeftOut.Count > 0 ? $"; {playback.LeftOut.Count} track(s) the swap leaves out stay at rest." : "."),
            _ when cutscene => $"Retargeted onto {onto} (cutscene: each bone moves from its own rest): {b.MatchScore:P0} of the body bones match{missing}.",
            _ => $"Retargeted onto {onto} as the game would play it after a swap: {b.MatchScore:P0} of the body bones match{missing}" + (b.FaceIncluded ? ", face included." : "."),
        };
    }

    /// The pose of <paramref name="clip"/> at <paramref name="frame"/> on <paramref name="model"/> by the rule the
    /// player uses (unbound bones at rest): what <see cref="ApplyFrame"/> shows before the face switches and cloth.
    public static Pose PoseAt(SkeletalClip clip, ClipBinding binding, float frame)
    {
        var p = Pose.Bind(binding.Target);
        binding.ResetUnbound(p);
        clip.Sample(frame, p, binding);
        return p;
    }

    /// The name one-frame joint edits are kept under: the game's set and the clip.
    internal static string JointKey(string set, string clip) => $"{set}|{clip}";

    /// The clip was paused by grabbing a joint (not by the user): a move then still applies to every frame.
    bool _grabPaused;

    void OnJointGrabbed(object? sender, EventArgs e)
    {
        if (!Playing) return;
        SetPlaying(false);
        _grabPaused = true;
    }

    void OnPlayToggle(object? sender, EventArgs e)
    {
        if (_clip == null) { PlayRequested?.Invoke(); return; }
        SetPlaying(!Playing);
    }

    public void SetPlaying(bool on)
    {
        _grabPaused = false;
        Playing = on && _clip != null;
        _playPause.Text = Playing ? "❚❚" : "▶";
        if (Playing) { _clock.Restart(); _lastTick = 0; }
        if (Viewport is { IsDisposed: false } vp) vp.Animate = Playing;
    }

    /// Called every frame by the viewport while it animates: advance time, sample, push the pose.
    public void Tick()
    {
        if (!Playing || _clip == null) return;
        double now = _clock.Elapsed.TotalSeconds, dt = now - _lastTick;
        _lastTick = now;
        Advance(dt);
    }

    /// Moves the clip on by <paramref name="seconds"/> at the chosen speed (30 frames a second) and shows the frame.
    public void Advance(double seconds)
    {
        if (!Playing || _clip == null) return;
        float speed = Speeds[Math.Clamp(_speed.SelectedIndex, 0, Speeds.Length - 1)];
        Frame += (float)(seconds * 30.0 * speed);   // BFRES animations are authored at 30 fps
        if (Frame >= _clip.FrameCount)
        {
            if (_loop.Checked) Frame %= Math.Max(1, _clip.FrameCount);
            else { Frame = _clip.FrameCount; SetPlaying(false); }
        }
        ApplyFrame((float)(seconds * speed));
    }

    /// Shows the current frame: pose, face textures, visibility, the scrub bar and the counter.
    public void ApplyFrame(float simDt = 0)
    {
        if (_clip == null || _binding == null || _pose == null || Model == null || Viewport == null) return;
        var m = Model;
        // Unbound bones (e.g. physics bones on a retarget) start from rest every frame; the cloth sim adds to that.
        _binding.ResetUnbound(_pose);
        _clip.Sample(Frame, _pose, _binding);
        if (_cloth.Checked && _clothSim != null && simDt > 0) _clothSim.Step(_pose, simDt);
        // the hair and collar the game's way, over the sway; the rest is ClothSim's
        SayHair(_cloth.Checked && _hair != null && _hair.Put(_pose, Frame, still: simDt <= 0) && _hair.Hair);
        // Eyes / Mouth / Face toggles: put those bones back to rest when switched off.
        if (!_eyes.Checked || !_mouth.Checked || !_face.Checked)
            for (int i = 0; i < m.Bones.Count; i++)
            {
                string n = m.Bones[i].Name;
                bool eye = n.Contains("Eye", StringComparison.Ordinal), mouth = n.StartsWith("Lip", StringComparison.Ordinal) || n.Contains("Mouth") || n.StartsWith("Teeth") || n.StartsWith("Tongue") || n.StartsWith("Chin");
                bool face = ClipBinding.IsFaceName(n);
                if ((eye && !_eyes.Checked) || (mouth && !_mouth.Checked) || (face && !eye && !mouth && !_face.Checked))
                { _pose.Scale[i] = m.Bones[i].Scale; _pose.Rotation[i] = m.Bones[i].Rotation; _pose.Translation[i] = m.Bones[i].Translation; }
            }
        Viewport.SetPose(_pose);
        var cats = (_eyes.Checked ? MaterialChannelCategory.Eyes : 0) | (_mouth.Checked ? MaterialChannelCategory.Mouth : 0) | (_face.Checked ? MaterialChannelCategory.Face | MaterialChannelCategory.Other : 0);
        Viewport.TextureOverride = _faceClip?.AlbedoOverride(Frame, cats);
        Viewport.MapOverride = _faceClip?.MapOverride(Frame, cats);
        // Visibility: the model's defaults on every frame, then what the clip's visibility track lists.
        Viewport.HiddenBones.Clear();
        Viewport.HiddenBones.UnionWith(m.PreviewHidden(BallForm.Checked));
        _vis?.ApplyOver(Viewport.HiddenBones, Frame);
        int f = (int)Frame;
        if (_scrub.Value != Math.Min(f, _scrub.Maximum)) _scrub.Value = Math.Clamp(f, 0, _scrub.Maximum);
        _counter.Set(f, _clip.FrameCount);
        FrameShown?.Invoke();
    }

    /// The model's normal or alternate (curled up) form: which bones' meshes are hidden.
    public void ApplyForm()
    {
        if (Viewport == null || Model == null) return;
        Viewport.HiddenBones.Clear();
        foreach (var b in Model.PreviewHidden(BallForm.Checked)) Viewport.HiddenBones.Add(b);
        Viewport.Invalidate();
    }

    // ------------------------------------------------------------------ controls

    /// The bar is centred under the preview; the scrub slider gives up width first so Loop is never cut off.
    Control BuildBar()
    {
        var row = new Panel { Dock = DockStyle.Bottom, Height = 36, BackColor = Color.Transparent };
        var player = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Color.Transparent };
        player.Controls.AddRange([_playPause, _scrub, _counter, _speed, _loop]);
        // on one middle line, whatever each one's height
        foreach (Control c in player.Controls) { c.Anchor = AnchorStyles.None; c.Margin = new Padding(c.Margin.Left, 0, c.Margin.Right, 0); }
        row.Controls.Add(player);
        void Fit()
        {
            int frame = row.ClientSize.Width < 400 ? 56 : 92;   // the frame counter gives way too
            if (_counter.Width != frame) _counter.Width = frame;
            int fixedWidth = player.Controls.Cast<Control>().Where(c => c != _scrub).Sum(c => c.Width + c.Margin.Horizontal);
            int scrub = Math.Clamp(row.ClientSize.Width - fixedWidth - _scrub.Margin.Horizontal - 4, 48, 220);
            if (_scrub.Width != scrub) _scrub.Width = scrub;
            player.Location = new Point(Math.Max(0, (row.ClientSize.Width - player.Width) / 2), Math.Max(0, (row.ClientSize.Height - player.Height) / 2));
        }
        row.Resize += (_, _) => Fit(); player.SizeChanged += (_, _) => Fit(); _loop.SizeChanged += (_, _) => Fit();
        Fit();
        return row;
    }

    Control BuildSwitches()
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Top, ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = new Padding(0), Padding = new Padding(0, 2, 0, 2) };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50)); grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.Controls.Add(_eyes, 0, 0); grid.Controls.Add(_mouth, 1, 0);
        grid.Controls.Add(_face, 0, 1); grid.Controls.Add(_cloth, 1, 1);
        // under each other where half the width would cut the words
        ToggleField[] all = [_eyes, _mouth, _face, _cloth];
        void Fit()
        {
            if (grid.Width < 40) return;
            int across = all.Max(t => t.GetPreferredSize(Size.Empty).Width + t.Margin.Horizontal) * 2 <= grid.ClientSize.Width - grid.Padding.Horizontal ? 2 : 1;
            if (grid.ColumnCount == across) return;
            grid.SuspendLayout();
            grid.ColumnCount = across; grid.RowCount = 4 / across;
            grid.ColumnStyles[1].Width = across == 2 ? 50 : 0;
            for (int i = 0; i < all.Length; i++) grid.SetCellPosition(all[i], new TableLayoutPanelCellPosition(i % across, i / across));
            grid.ResumeLayout(true);
        }
        grid.Layout += (_, _) => Fit();
        var tips = new OwnedToolTip();   // the switches' grid owns it (disposed with it; nothing is given a tip after)
        tips.SetToolTip(_eyes, "Plays the eyes' animation (blinks, looking around)");
        tips.SetToolTip(_mouth, "Plays the mouth's animation (talking, expressions)");
        tips.SetToolTip(_face, "Plays the rest of the face's material animation (brows, cheeks, effects)");
        tips.SetToolTip(_cloth, "Hair and cloth sway: a preview approximation of the game's physics");
        grid.Disposed += (_, _) => tips.Dispose();
        return grid;
    }
}
