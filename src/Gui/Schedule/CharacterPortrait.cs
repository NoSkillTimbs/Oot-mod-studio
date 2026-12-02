using System.Security.Cryptography;
using System.Text;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Render;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Gui.Schedule;

/// The character the Schedules tab is working on, shown beside the timeline: a headshot of its model (as the mod
/// chosen for edits has it, else the game's), and its name under it.
///
/// The headshot is a picture, not a live 3D view: the first time a model is shown it is rendered once (head and
/// shoulders, textured) into a PNG under %LOCALAPPDATA%\OotModStudio\headshots, named after the model file it was
/// made from (which copy, its time and size) and the theme's colours, so a mod that changes the model, or another
/// theme, gets a new one. After that the picture is read from the file: switching characters is instant and no
/// OpenGL view stays open on the tab.
///
/// The model comes from the character's actor (ModelInfo FmdbName / ModelProjectName, looked up in
/// <see cref="ActorIndex"/>); characters without a model of their own show only the name. Loading runs in the
/// background, and a character chosen while another was loading wins. Rendering needs OpenGL on the program's main
/// thread; without it (or off it: tests) a headshot made earlier still shows, else just the name.
public sealed class CharacterPortrait : UserControl
{
    readonly Studio _studio;
    readonly Label _name = new() { Dock = DockStyle.Bottom, Height = 22, TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true };
    readonly Label _note = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Tag = "muted" };
    readonly PictureBox _picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Visible = false };
    TextureLibrary? _textures;
    string? _texturesFor = "\0";
    int _asked;
    (string? Actor, string? Display, string? Mod) _shown;

    /// Pixels of a headshot (square; shown at about half that, so it stays sharp on high-DPI screens).
    const int Px = 320;
    /// Bumped when the framing or the look changes, so older pictures are made again.
    const string Look = "v3";

    public static string Folder => Path.Combine(OotModStudio.Schedule.ScheduleFiles.Folder, "headshots");

    public CharacterPortrait(Studio studio)
    {
        _studio = studio;
        Padding = new Padding(0, 0, 6, 0);
        Controls.Add(_picture);
        Controls.Add(_note);
        Controls.Add(_name);
        Theme.Apply(this);
        OnTheme();
        Theme.Changed += OnTheme;
    }

    /// Without the name under the picture (the Schedules header says it beside it).
    public bool ShowName { get => _name.Visible; set => _name.Visible = value; }

    /// The headshot shown now (tests); null while loading or when the character has none.
    internal Image? Picture => _picture.Visible ? _picture.Image : null;
    /// The romfs path of the model being shown or loaded (tests).
    internal string? ModelPath { get; private set; }
    /// The file the headshot shown now was read from (tests).
    internal string? PicturePath { get; private set; }
    internal Task Loading { get; private set; } = Task.CompletedTask;

    void OnTheme()
    {
        _name.ForeColor = Theme.Text;
        BackColor = Theme.Back;
        _picture.BackColor = Theme.Back;
        // the picture carries the theme's stage colours: the other theme's picture is made (or read) again
        if (_shown.Actor != null && IsHandleCreated) Show(_shown.Actor, _shown.Display, _shown.Mod);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Theme.Changed -= OnTheme;
            var old = _picture.Image; _picture.Image = null; old?.Dispose();
        }
        base.Dispose(disposing);
    }

    /// Shows a character (its actor name, e.g. "Npc_Hylia_Malon_Child"), or nothing.
    /// <paramref name="modRoot"/>: the mod whose copies come first (the one edits go into).
    /// What a switched-on mod shows in a character's place (Catalog.ModelOverrides): the headshot is of that model,
    /// read through the mod that holds it. Null, or no answer: the character's own model.
    public Func<string, Catalog.ModelOverride?>? OverrideOf { get; set; }

    public void Show(string? actor, string? display, string? modRoot)
    {
        int ask = ++_asked;
        _shown = (actor, display, modRoot);
        _name.Text = display ?? "";
        _note.Text = actor == null ? "" : "…";
        SetPicture(null, null);
        ModelPath = null;
        if (actor == null) { Loading = Task.CompletedTask; return; }
        Loading = LoadPortrait(ask, actor, modRoot);
    }

    void SetPicture(Image? image, string? path)
    {
        var old = _picture.Image;
        _picture.Image = image;
        _picture.Visible = image != null;
        PicturePath = image != null ? path : null;
        if (!ReferenceEquals(old, image)) old?.Dispose();
    }

    /// The theme's stage colours, as the picture is drawn with them (part of its file name).
    static (Color Center, Color Edge, Color Rim, Color Outside) Stage() =>
        (Theme.StageCenter, ControlPaint.Dark(Theme.StageCenter, 0.35f), Color.FromArgb(235, Theme.StageRim), Theme.Back);

    static string FileFor(string modelPath, string stamp)
    {
        var s = Stage();
        string key = $"{Look}|{modelPath}|{stamp}|{s.Center.ToArgb()}|{s.Edge.ToArgb()}|{s.Rim.ToArgb()}|{s.Outside.ToArgb()}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..20];
        string name = Path.GetFileName(modelPath).Split('.')[0];
        return Path.Combine(Folder, $"{name}-{hash}.png");
    }

    /// Finds the model off the window thread; a headshot made before is read from its file, else the model and its
    /// textures are read and the picture is rendered once on the window thread (handed back by hand: a host without
    /// a Windows Forms context would otherwise touch the controls from a pool thread).
    Task LoadPortrait(int ask, string actor, string? modRoot)
    {
        // a mod that shows another model in the character's place: that model, read through that mod
        var ov = OverrideOf?.Invoke(actor);
        string? overridePath = ov?.ModelPath;
        if (overridePath != null) modRoot = ov!.ModRoot;
        if (_texturesFor != modRoot || _textures == null)
        {
            string? root = modRoot;
            _textures = new TextureLibrary(rel => ModdedRomfs.Read(_studio, rel, root)?.Plain, null, 128L * 1024 * 1024);
            _texturesFor = modRoot;
        }
        var textures = _textures;
        bool canRender = Program.MainThreadId == Environment.CurrentManagedThreadId;
        var done = new TaskCompletionSource();
        Task.Run(() =>
        {
            var r = new Found();
            try
            {
                if (!_studio.EnsureExternalStrings()) { r.Why = "No game dump"; return r; }
                // the actor as the mod has it (its own pack, if it changed it), else the game's: the one actor index
                string? modelPath = overridePath;
                if (modelPath == null)
                {
                    if (ActorIndex.Read(_studio, actor, modRoot) is not { } info) { r.Why = "No actor pack"; return r; }
                    if (info.ModelPath is not { } own) { r.Why = "No model"; return r; }
                    modelPath = own;
                }
                r.Path = modelPath;
                r.File = FileFor(modelPath, ModdedRomfs.Stamp(_studio, modelPath, modRoot));
                if (File.Exists(r.File))
                {
                    try { r.Image = ReadPng(r.File); return r; } catch { File.Delete(r.File); }
                }
                if (!canRender) { r.Why = ""; return r; }   // nothing made before, and no OpenGL here: the name alone
                var file = ModdedRomfs.Read(_studio, modelPath, modRoot);
                r.Model = file == null ? null : PreviewModelLoader.Load(file.Plain, Path.GetFileName(modelPath));
                if (r.Model == null) { r.Why = "No model"; return r; }
                try { textures.PrefetchAsync(r.Model.Materials.Select(m => m.Albedo).OfType<string>().Distinct().ToList()).Wait(); } catch { }
            }
            catch (Exception e) { r.Why = e.Message; }
            return r;
        }).ContinueWith(t =>
        {
            if (IsDisposed || Disposing || !IsHandleCreated) { t.Result.Image?.Dispose(); done.TrySetResult(); return; }
            try { BeginInvoke(() => { try { Show(t.Result); } finally { done.TrySetResult(); } }); }
            catch (InvalidOperationException) { done.TrySetResult(); }
        }, TaskScheduler.Default);
        return done.Task;

        void Show(Found r)
        {
            if (IsDisposed || ask != _asked) { r.Image?.Dispose(); return; }
            ModelPath = r.Path;
            if (r.Image == null && r.Model != null && r.File != null)
            {
                try
                {
                    Directory.CreateDirectory(Folder);
                    Render(r.Model, textures, r.File);
                    r.Image = ReadPng(r.File);
                }
                catch (Exception e) { r.Why = "No picture (" + e.Message + ")"; }
            }
            if (r.Image == null) { _note.Text = r.Why ?? "No model"; return; }
            _note.Text = "";
            SetPicture(r.Image, r.File);
        }
    }

    sealed class Found
    {
        public string? Path, File, Why;
        public PreviewModel? Model;
        public Image? Image;
    }

    /// A PNG read into memory (the file is not kept open, so it can be made again or cleared).
    static Image ReadPng(string file)
    {
        using var ms = new MemoryStream(File.ReadAllBytes(file));
        using var img = Image.FromStream(ms);
        return new Bitmap(img);
    }

    /// A window that shows without taking the focus from the one the user is in.
    sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }

    /// Renders the head and shoulders into a PNG, once, in a window off the screen (OpenGL; the main thread only).
    static void Render(PreviewModel model, ITextureSource textures, string png)
    {
        using var form = new QuietForm { ShowInTaskbar = false, FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), Size = new Size(Px, Px) };
        var stage = Stage();
        var vp = new ModelViewport
        {
            Dock = DockStyle.Fill, Background = ViewportBackground.Vignette, ShowGrid = false, Textures = textures,
            VignetteCenter = stage.Center, VignetteEdge = stage.Edge, VignetteRim = stage.Rim, VignetteFeather = 0.022f, VignetteOutside = stage.Outside,
        };
        form.Controls.Add(vp);
        form.Show();
        Application.DoEvents();
        vp.Model = model;
        foreach (var b in model.DefaultHidden) vp.HiddenBones.Add(b);
        FrameHeadAndShoulders(vp, model);
        string tmp = png + ".tmp";
        vp.SavePng(tmp, Px, Px);
        File.Move(tmp, png, overwrite: true);
        form.Close();
    }

    /// A headshot: the head and a little of the neck, square. Framed on the head bone (Head, else Head_1 / Head_Root /
    /// Neck): from a bit below it to the top of the model, as wide as that is tall. A model without such a bone gets
    /// the top quarter of its height.
    static void FrameHeadAndShoulders(ModelViewport view, PreviewModel model)
    {
        view.FrameModel();
        if (model.Meshes.Count == 0) return;
        var (min, max) = model.Bounds();
        if (!float.IsFinite(min.X) || !float.IsFinite(max.X)) return;
        float h = max.Y - min.Y;
        if (h <= 0) return;
        var head = new[] { "Head", "Head_1", "Head_Root", "Neck" }.Select(model.Bone).FirstOrDefault(i => i >= 0, -1);
        System.Numerics.Vector3 c;
        float span;
        if (head >= 0 && model.Bones[head].BindWorld.Translation is var hp && hp.Y < max.Y && hp.Y > min.Y + h * 0.3f)
        {
            // the head bone sits at the base of the skull: the head runs from there to the top
            float top = max.Y, skull = top - hp.Y;
            span = Math.Clamp(skull * 1.25f, h * 0.10f, h * 0.5f);
            c = new System.Numerics.Vector3(hp.X, top - span * 0.5f, hp.Z);
        }
        else
        {
            span = h * 0.27f;
            c = new System.Numerics.Vector3((min.X + max.X) / 2, max.Y - span / 2, (min.Z + max.Z) / 2);
        }
        // the camera fits a sphere round the box: flat front to back, so the face fills the square
        var half = new System.Numerics.Vector3(span / 2, span / 2, span * 0.08f);
        view.Camera.Frame(c - half, c + half, 1f);
    }

}
