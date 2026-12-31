using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OotModStudio.Gameplay;
using OotModStudio.Gui.Shell2;
using OotModStudio.Preview.Render;
using OotModStudio.Workspace;

namespace OotModStudio.Gui;

// Inspection mode: the viewer's switch, its sign in the context bar, the tray item and the Gameplay view.
// The view is a window of its own, so that it can be watched beside any tab. Nothing here sends anything to a game.
public sealed partial class MainForm
{
    internal const string InspectionOffText = "Inspection mode: off";
    internal const string InspectionOnText = "Inspection mode: on";

    /// Tests give their own game programs and windows.
    [ThreadStatic] internal static IGameProcesses? GameProcessesForTests;

    InspectionMode _inspection = null!;
    GameplaySession _gameplay = null!;
    GameplayPictures _gamePictures = null!;
    StatusPill _inspectPill = null!;
    ToolStripMenuItem? _inspectItem;
    GameplayView? _gameplayView;

    internal InspectionMode Inspection => _inspection;
    internal GameplaySession Gameplay => _gameplay;

    void InitGameplay()
    {
        _inspection = new InspectionMode(_cfg);
        _gamePictures = new GameplayPictures(StudioConfig.RunningUnderTests
            ? Path.Combine(Path.GetTempPath(), "oms-test-gameplay-" + Environment.ProcessId)
            : Path.Combine(AppPaths.Local, "Gameplay"));
        var watcher = new GameWatcher(GameProcessesForTests ?? new SystemGameProcesses(), () => _cfg.Targets.ToList());
        var capture = new GameWindowCapture();
        _gameplay = new GameplaySession(_inspection, watcher, capture, _gamePictures, skeletons: game => PoseSkeleton.Load(_studio, game.ModelFiles));
        // the window going (the app exits) stops the viewer; hiding to the tray doesn't
        Life.Register(() => { _gameplay.Dispose(); capture.Dispose(); });

        InitFindings();   // (MainForm.Findings.cs)

        _inspectPill = new StatusPill { Font = Font, AutoSize = true, Look = PillLook.Quiet };
        _inspectPill.Click += (_, _) => OpenGameplay();
        _contextBar.AddRight(_inspectPill);
        _inspection.Changed += _ => UI(GameplayChanged);
        _gameplay.Updated += () => UI(GameplayChanged);
        _gameplay.PoseMoved += () => UI(() => _gameplayView?.FollowPose());
        GameplayChanged();
        if (_inspection.On) Shown += (_, _) => Toast(Tone.Info, "Inspection mode is on.");
    }

    internal void ToggleInspection() => _inspection.Turn(!_inspection.On);

    void InspectionMenuItem(ToolStripMenuItem item)
    {
        _inspectItem = item;
        GameplayChanged();
    }

    /// The sign, the tray item and the view follow what the viewer is doing. In words, not only in colour.
    void GameplayChanged()
    {
        if (IsDisposed) return;
        bool on = _inspection.On;
        if (_inspectItem != null) (_inspectItem.Text, _inspectItem.Checked) = (on ? InspectionOnText : InspectionOffText, on);
        string says = _gameplay.Says;
        string sign = !on ? "Inspection: off"
            : _gameplay.Game?.Instance is { } i && _gameplay.Status == SessionStatus.Inspecting ? $"● Inspecting {Short(i.ModelName)} in {Short(i.TargetName)}"
            : "● " + says;
        if (_inspectPill.Text != sign)
        {
            (_inspectPill.Text, _inspectPill.Look) = (sign, on ? PillLook.Toned : PillLook.Quiet);
            Ui.Tip(_inspectPill, says + ". Click for the Gameplay view.");
            _contextBar.PerformLayout();
        }
        _gameplayView?.Read();
    }

    static string Short(string name) => name.Length <= 16 ? name : name[..15].TrimEnd() + "…";

    /// Opens the Gameplay view, or brings it forward.
    internal GameplayView OpenGameplay(bool show = true)
    {
        if (_gameplayView is { IsDisposed: false } open) { if (show) open.Activate(); return open; }
        var view = _gameplayView = new GameplayView(this);
        view.FormClosed += (_, _) => _gameplayView = null;
        Theme.Apply(view);
        Loc.Attach(view);
        if (show) view.Show(this);
        view.Read();
        return view;
    }

    /// The live picture beside the same model in the preview, the game and mods, the switch and the kept pictures.
    internal sealed class GameplayView : Form
    {
        readonly MainForm _main;
        readonly ToggleSwitch _switch = new() { AccessibleName = "Inspection mode" };
        readonly Label _says = new() { AutoSize = true, UseMnemonic = false, Margin = new Padding(12, 6, 0, 0) };
        readonly PictureBox _live = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Live picture of the game" };
        readonly Label _none = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };
        readonly PreviewFrame _preview = new() { Dock = DockStyle.Fill };
        readonly Label _where = new() { AutoSize = true, UseMnemonic = false };
        readonly Label _why = new() { AutoSize = true, UseMnemonic = false, Tag = "muted" };
        readonly Label _follows = new() { AutoSize = true, UseMnemonic = false };
        bool _posed;
        readonly Button _keep = new() { Text = "Keep this picture", AutoSize = true };
        readonly ComboBox _models = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = "Models with kept pictures" };
        readonly ListBox _kept = new() { Width = 260, Height = 80, IntegralHeight = false, AccessibleName = "Kept pictures" };
        readonly Button _look = new() { Text = "Look", AutoSize = true };
        readonly Button _delete = new() { Text = "Delete", AutoSize = true };
        readonly Button _deleteAll = new() { Text = "Delete all", AutoSize = true };
        readonly ListBox _found = new() { Width = 480, Height = 110, IntegralHeight = false, HorizontalScrollbar = true, AccessibleName = "What looks wrong in the game" };
        readonly Label _about = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", MaximumSize = new Size(480, 0) };
        readonly Button _fix = new() { Text = "Try this fix", AutoSize = true };
        readonly Button _show = new() { Text = "Show picture", AutoSize = true };
        readonly Button _ignore = new() { Text = "Ignore", AutoSize = true };
        readonly Button _guide = new() { Text = "✦ Guide", AutoSize = true, Margin = new Padding(12, 0, 0, 0) };
        ModelViewport? _viewport;
        string? _model;

        internal enum Part { Switch, Pictures, Found, Keep }
        /// Where the guide points.
        internal Guide.GuideSpot? Spot(Part p) => p switch
        {
            Part.Switch => Guide.GuideSpot.Of(_switch),
            Part.Pictures => Guide.GuideSpot.Of(_live.Parent),
            Part.Found => Guide.GuideSpot.Around(_found, _fix, _show, _ignore),
            _ => Guide.GuideSpot.Around(_keep, _kept, _look, _delete),
        };
        GameFrame? _drawn;

        /// Tells the session whether the live picture can be seen: pictures are taken only then. Asked twice a second too,
        /// as a window hidden along with its owner raises no event.
        readonly System.Windows.Forms.Timer _seen = new() { Interval = 500 };

        void Seen() => _main._gameplay.Watched = !IsDisposed && !Disposing && IsHandleCreated && Visible && WindowState != FormWindowState.Minimized
            && _main.WindowState != FormWindowState.Minimized && IsWindowVisible(Handle);

        [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);

        sealed record Choice<T>(string Text, T Value) { public override string ToString() => Text; }

        public GameplayView(MainForm main)
        {
            _main = main;
            Text = "Gameplay";
            Font = main.Font;
            Icon = main.Icon;
            ClientSize = new Size(1100, 700);
            MinimumSize = new Size(860, 560);   // the findings beside the kept pictures
            StartPosition = FormStartPosition.CenterParent;

            var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(10, 8, 10, 4), WrapContents = false };
            top.Controls.Add(_switch);
            top.Controls.Add(new Label { Text = "Inspection mode", AutoSize = true, Margin = new Padding(6, 6, 0, 0) });
            top.Controls.Add(_says);
            _guide.Click += (_, _) => main.StartLesson(main.InspectionLesson(fromTheWindow: true));
            top.Controls.Add(_guide);

            var pictures = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(10, 4, 10, 4) };
            pictures.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pictures.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            pictures.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var live = new Panel { Dock = DockStyle.Fill };
            live.Controls.Add(_live);
            live.Controls.Add(_none);
            pictures.Controls.Add(live, 0, 0);
            pictures.Controls.Add(_preview, 1, 0);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10, 4, 10, 8), FlowDirection = FlowDirection.TopDown, WrapContents = false };
            var kept = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(0) };
            kept.Controls.Add(new Label { Text = "Kept pictures", AutoSize = true });
            kept.Controls.Add(_models);
            kept.Controls.Add(_kept);
            bottom.Controls.Add(_where);
            bottom.Controls.Add(_why);
            bottom.Controls.Add(_follows);
            bottom.Controls.Add(new ActionRow(_keep) { Dock = DockStyle.None });
            kept.Controls.Add(new ActionRow(_look, _delete, _deleteAll) { Dock = DockStyle.None, KeepAll = true });
            // beside the kept pictures, so the live picture keeps its height; the lines above them have the whole width
            var found = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Margin = new Padding(12, 0, 0, 0) };
            found.Controls.Add(new Label { Text = "What looks wrong in the game", AutoSize = true });
            found.Controls.Add(_found);
            found.Controls.Add(_about);
            found.Controls.Add(new ActionRow(_fix, _show, _ignore) { Dock = DockStyle.None, KeepAll = true });
            var below = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 6, 0, 0) };
            below.Controls.Add(kept);
            below.Controls.Add(found);
            bottom.Controls.Add(below);
            // a long list of mods goes on in a second line instead of out of the window
            void Fit() { foreach (var l in new[] { _where, _why, _follows }) l.MaximumSize = new Size(Math.Max(200, ClientSize.Width - 30), 0); }
            ClientSizeChanged += (_, _) => Fit();
            Fit();

            Controls.Add(pictures);
            Controls.Add(bottom);
            Controls.Add(top);

            _switch.SetQuiet(main._inspection.On);
            _switch.CheckedChanged += (_, _) => main._inspection.Turn(_switch.Checked);
            _keep.Click += (_, _) =>
            {
                if (main._gameplay.KeepPicture() != null) ReadKept();
                else main.Toast(Tone.Warn, "The picture wasn't kept.");
            };
            _models.SelectedIndexChanged += (_, _) => ReadPictures();
            _kept.SelectedIndexChanged += (_, _) => _look.Enabled = _delete.Enabled = _kept.SelectedItem != null;
            _look.Click += (_, _) => Look();
            _delete.Click += (_, _) =>
            {
                if (Chosen is { } of && _kept.SelectedItem is Choice<KeptPicture> p) { main._gamePictures.Delete(of, p.Value.File); ReadKept(); }
            };
            _deleteAll.Click += (_, _) =>
            {
                if (Chosen is { } of && Confirm.Ask(this, "Delete pictures", $"Delete all kept pictures of {of.ModelName} in {of.TargetName}? This can't be undone.", "Delete all") == "Delete all")
                { main._gamePictures.DeleteInstance(of); ReadKept(); }
            };
            _found.SelectedIndexChanged += (_, _) => FoundChosen();
            _fix.Click += async (_, _) => { if (Found is { } f) { _fix.Enabled = false; try { await main.TryFix(f); } finally { if (!IsDisposed) ReadFindings(); } } };
            _show.Click += (_, _) => { if (Found is { } f && main._findings.PicturesOf(f).FirstOrDefault() is { } p) Look(p); };
            _ignore.Click += (_, _) => { if (Found is { } f) main._findings.Ignore(f.Id); };
            Shown += (_, _) => { _viewport = main.CreateViewport(_preview); _model = null; Read(); };
            _seen.Tick += (_, _) => Seen();
            _seen.Start();
            VisibleChanged += (_, _) => Seen();
            Resize += (_, _) => Seen();
            FormClosed += (_, _) => { _seen.Stop(); _main._gameplay.Watched = false; };
            Disposed += (_, _) => { _seen.Dispose(); _main._gameplay.Watched = false; _live.Image?.Dispose(); };
            ReadKept();
            ReadFindings();
        }

        Finding? Found => (_found.SelectedItem as Choice<Finding>)?.Value;

        /// The findings, the newest first. They stay usable while inspection mode is off.
        public void ReadFindings()
        {
            if (IsDisposed) return;
            string? had = Found?.Id;
            var all = _main._findings.All;
            _found.BeginUpdate();
            _found.Items.Clear();
            foreach (var f in all) _found.Items.Add(new Choice<Finding>($"{f.Says}  ({f.Of.ModelName})", f));
            _found.EndUpdate();
            if (all.ToList().FindIndex(f => f.Id == had) is var at and >= 0) _found.SelectedIndex = at;
            FoundChosen();
            ReadKept();
        }

        void FoundChosen()
        {
            var f = Found;
            string? no = f == null ? null : _main.NoFix(f);
            _fix.Enabled = f != null && no == null;
            _show.Enabled = f != null && _main._findings.PicturesOf(f).Count > 0;
            _ignore.Enabled = f != null;
            _about.Text = f == null ? (_found.Items.Count > 0 ? "Pick one to see what can be done." : "Nothing so far. It looks while inspection mode is on and you play.")
                : $"Seen {f.Measured}. {(f.State == FindingState.Corrected ? "Install the mod and play with inspection mode on: it is then checked again." : no ?? "The fix opens in the import; nothing is saved until you save it.")}";
        }

        PictureInstance? Chosen => (_models.SelectedItem as Choice<PictureInstance>)?.Value;

        /// What the view shows now (for tests).
        internal string Shows => _says.Text + " | " + (_none.Visible ? _none.Text : "picture");

        public void Read()
        {
            if (IsDisposed) return;
            var session = _main._gameplay;
            bool on = _main._inspection.On;
            _switch.SetQuiet(on);
            _says.Text = session.Says;
            // no picture is made for a view nobody can see (minimised, or hidden in the tray with the window)
            var frame = on && Visible && WindowState != FormWindowState.Minimized ? session.Latest : null;
            if (!ReferenceEquals(frame, _drawn))
            {
                _drawn = frame;
                var old = _live.Image;
                _live.Image = frame == null ? null : ToBitmap(frame);
                old?.Dispose();
            }
            _none.Visible = frame == null;
            _live.Visible = frame != null;
            _none.Text = !on ? "Inspection mode is off. Turn it on to watch the game."
                : session.Status == SessionStatus.Waiting ? "No game is running."
                : session.Says + ".";
            var game = session.Game;
            _where.Text = game == null ? "" : $"Game: {game.GameName}   ·   Mods there: {(game.Mods.Count > 0 ? string.Join(", ", game.Mods) : "none")}";
            _why.Text = game?.Unsure is { } why ? why + " No picture is kept." : "";
            _keep.Enabled = frame != null && game?.Instance != null;
            _follows.Text = !on || game?.Instance == null ? "" : session.Sample != null ? "Following the game" : "Can't follow the movement here: pictures only";
            // the skeleton that is followed says which of the mod's models is on screen
            if ((session.Sample?.Match.Skeleton.File ?? game?.ModelFile) is { } file && file != _model && _viewport != null) { _model = file; _ = ShowModel(file, game?.ModRomfs); }
        }

        /// Puts the preview model the way the game's joints are.
        public void FollowPose()
        {
            if (IsDisposed || !Visible || WindowState == FormWindowState.Minimized || _viewport is not { IsDisposed: false, Model: { } m } vp) return;
            var sample = _main._gameplay.Sample;
            if (sample != null && sample.Match.Skeleton.File == _model && sample.Joints.Length == m.Bones.Count) { vp.SetPose(LivePose.ToPose(m, sample.Joints)); _posed = true; }
            else if (_posed) { vp.SetPose(Preview.Pose.Bind(m)); _posed = false; }
        }

        async Task ShowModel(string file, string? romfs)
        {
            var model = await _main.LoadPreviewModel(file, "Model/" + Path.GetFileName(file));
            if (IsDisposed || _viewport is not { IsDisposed: false } vp || _model != file) return;
            await _main.ShowInViewport(vp, model, romfs, () => !IsDisposed && _model == file);
        }

        /// The models with kept pictures; a model's pictures are only ever listed by themselves.
        void ReadKept()
        {
            var had = Chosen;
            _models.Items.Clear();
            foreach (var i in _main._gamePictures.Instances()) _models.Items.Add(new Choice<PictureInstance>($"{i.ModelName} in {i.TargetName}", i));
            int at = _models.Items.Cast<Choice<PictureInstance>>().ToList().FindIndex(c => c.Value == had);
            if (_models.Items.Count > 0) _models.SelectedIndex = Math.Max(0, at);
            else ReadPictures();
        }

        void ReadPictures()
        {
            _kept.Items.Clear();
            if (Chosen is { } of)
                foreach (var p in _main._gamePictures.For(of)) _kept.Items.Add(new Choice<KeptPicture>(p.Taken.ToLocalTime().ToString("g") + (p.Kept ? "" : "  (finding)"), p));
            _look.Enabled = _delete.Enabled = false;
            _deleteAll.Enabled = _kept.Items.Count > 0;
        }

        void Look()
        {
            if (_kept.SelectedItem is Choice<KeptPicture> p) Look(p.Value);
        }

        void Look(KeptPicture p)
        {
            if (!File.Exists(p.Path)) return;
            using var picture = Image.FromStream(new MemoryStream(File.ReadAllBytes(p.Path)));
            using var window = new Form { Text = "Kept picture", ClientSize = new Size(960, 560), StartPosition = FormStartPosition.CenterParent, Icon = Icon, ShowInTaskbar = false };
            window.Controls.Add(new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, Image = picture });
            Loc.Attach(window);
            window.ShowDialog(this);
        }

        static Bitmap ToBitmap(GameFrame f)
        {
            var picture = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppRgb);
            var data = picture.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            Marshal.Copy(f.Bgra, 0, data.Scan0, f.Bgra.Length);
            picture.UnlockBits(data);
            return picture;
        }
    }
}
