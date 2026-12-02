using OotModStudio.Import.Anim;
using OotModStudio.Mods;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui.Schedule;

/// "Import animation": a clip from another game or tool (FBX, GLB/glTF, DAE, .blend, Skyrim HKX) or from
/// another game character, retargeted onto a character, previewed on it the way the Characters tab plays clips,
/// then written into the mod's copy of the character's animation archive (as a new clip or replacing one).
public sealed class AnimImportForm : Form
{
    readonly Studio _studio;
    readonly Func<string?> _modRoot;
    readonly Action<string> _log;
    readonly TextBox _source = new() { Width = 420 };
    readonly Button _browse = new() { Text = "Browse…", AutoSize = true };
    readonly ComboBox _clip = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDown };
    readonly TextBox _skeleton = new() { Width = 320, PlaceholderText = "for .hkx: found next to the animation when empty" };
    readonly Button _browseSkeleton = new() { Text = "Browse…", AutoSize = true };
    readonly Button _convertHkx = new() { Text = "Convert HKX to FBX / Blend…", AutoSize = true };
    readonly TextBox _sourceModel = new() { Width = 420, PlaceholderText = "for a game clip: the model it was made for (Model/….bfres.zs)" };
    readonly ComboBox _target = new() { Width = 420, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly ComboBox _archive = new() { Width = 420, DropDownStyle = ComboBoxStyle.DropDownList };
    readonly RadioButton _asNew = new() { Text = "Add as a new clip named", AutoSize = true, Checked = true };
    readonly TextBox _newName = new() { Width = 200 };
    readonly RadioButton _asReplace = new() { Text = "Replace the clip", AutoSize = true };
    readonly ComboBox _replace = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDown, AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems };
    readonly CheckBox _loop = new() { Text = "Loop", AutoSize = true, Checked = true };   // on by default, as in every animation menu
    readonly CheckBox _inPlace = new() { Text = "In place (no travel)", AutoSize = true };
    readonly CheckBox _matchRest = new() { Text = "Match rest pose", AutoSize = true };
    readonly Button _build = new() { Text = "Retarget and preview", AutoSize = true };
    readonly Button _write = new() { Text = "Save to mod…", AutoSize = true, Enabled = false };
    readonly Button _writeOther = WorkingModWrite.Arrow();   // "▾": the other mods
    /// Why Write is greyed out (Windows shows no tooltip on a disabled button, so it is said here).
    readonly Label _why = new() { AutoSize = true, MaximumSize = new Size(760, 0), Tag = "muted", UseMnemonic = false, Visible = false };
    readonly TextBox _notes = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font("Consolas", 9f) };
    readonly TrackBar _scrub = new() { Dock = DockStyle.Bottom, TickStyle = TickStyle.None, Height = 30 };
    readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    ModelViewport? _vp;
    AnimImportResult? _result;
    /// The set the result was built for: it is written there.
    string? _builtArchive;
    /// The request the result was built from: Write is on only while the form still matches it (see RefreshWrite),
    /// and it is built again on the chosen mod's copy of the set when needed.
    AnimImportRequest? _builtRequest;
    bool _writing, _building;
    ClipBinding? _binding;
    Pose? _pose;
    float _frame;

    /// The game clip the window was opened to replace ("Swap animation… › From a file…"): the set and the clip are
    /// chosen and "Replace the clip" is ticked, with the clip's own loop setting.
    public sealed record ReplacePreset(string Archive, string Clip, bool Loop);

    /// A set was written into a mod: the file, the set (romfs path) and the mod.
    public event Action<string, string, ModTarget>? Wrote;

    /// <param name="initialFile">An animation (.fbx/.glb/.gltf/.dae/.blend/.hkx) to open as the source right away
    /// (a skeleton-only .hkx fills the HKX skeleton slot instead).</param>
    /// <param name="replace">Open set to replace this clip of the character (see <see cref="ReplacePreset"/>).</param>
    public AnimImportForm(Studio studio, Func<string?> modRoot, Action<string> log, string? targetModel = null, string? initialFile = null, ReplacePreset? replace = null)
    {
        _studio = studio; _modRoot = modRoot; _log = log;
        Text = replace != null ? $"Import animation: replace {replace.Clip}" : "Import animation";
        // never larger than the screen's working area (a 1366×768 screen leaves about 728 px)
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Width = Math.Min(1300, area.Width); Height = Math.Min(860, area.Height);
        StartPosition = FormStartPosition.CenterParent;
        Font = Theme.UiFont(9.5f);

        var form = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Padding = new Padding(10) };
        void Row(string label, params Control[] cs)
        {
            form.Controls.Add(new Label { Text = label, AutoSize = true, Padding = new Padding(0, 6, 8, 0) });
            var f = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            f.Controls.AddRange(cs);
            form.Controls.Add(f);
        }
        Row("Source", _source, _browse);
        Row("Animation", _clip);
        Row("HKX skeleton", _skeleton, _browseSkeleton, _convertHkx);
        Row("Made for", _sourceModel);
        Row("Character", _target);
        Row("Archive", _archive);
        Row("Clip", _asNew, _newName, _asReplace, _replace);
        Row("Options", _loop, _inPlace, _matchRest, _build, _write, _writeOther);
        _write.Text = WorkingModWrite.Label(WorkingModWrite.Of(_modRoot));
        _writeOther.Height = _write.PreferredSize.Height;
        _writeOther.Margin = new Padding(0, _write.Margin.Top, _write.Margin.Right, _write.Margin.Bottom);
        Row("", _why);
        form.Controls.Add(new Label { AutoSize = true });
        form.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new Size(760, 0), ForeColor = Theme.Muted,
            Text = "The game plays clips by name from its sequences: replacing a clip changes what the character does everywhere that clip plays. " +
                   "A clip under a new name plays only once a sequence names it: to use it in a schedule, go to the Schedules tab, pick the character, " +
                   "open Imported in Storage and use New node (it binds the clip to a spare sequence). Skyrim .hkx animations are read directly (their skeleton.hkx " +
                   "is looked up next to the animation; Match rest pose is ticked for them). Files can be dropped onto this window.",
        });

        var left = new Panel { Dock = DockStyle.Left, Width = 780 };
        left.Controls.Add(_notes);
        left.Controls.Add(form);
        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
        right.Controls.Add(_scrub);
        Controls.Add(right);
        Controls.Add(left);
        Load += (_, _) =>
        {
            try { _vp = new ModelViewport { Dock = DockStyle.Fill, Background = ViewportBackground.Vignette }; right.Controls.Add(_vp); _vp.BringToFront(); EnableDrop(_vp); }
            catch (Exception ex) { _notes.Text = "3D preview unavailable: " + ex.Message; }
        };

        _browse.Click += (_, _) => Browse();
        _browseSkeleton.Click += (_, _) =>
        {
            using var dlg = new OpenFileDialog { Filter = "Havok skeleton (skeleton*.hkx)|*.hkx|All files|*.*", Title = "The race's skeleton.hkx" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            _skeleton.Text = dlg.FileName;
            if (IsHkx(_source.Text)) ReadSource();
        };
        _skeleton.Leave += (_, _) => { if (IsHkx(_source.Text)) ReadSource(); };
        _convertHkx.Click += async (_, _) => await ConvertHkxAsync();
        AllowDrop = true;
        DragEnter += (_, e) => e.Effect = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += (_, e) => DropFiles(DroppedFiles(e));
        _source.Leave += (_, _) => ReadSource();
        _target.SelectedIndexChanged += (_, _) => { FillArchives(); RefreshWrite(); };
        _target.Leave += (_, _) => { FillArchives(); RefreshWrite(); };
        _archive.SelectedIndexChanged += (_, _) => { FillClips(); RefreshWrite(); };
        // every other input the preview was built from: a change makes the preview out of date
        foreach (var c in new Control[] { _source, _clip, _skeleton, _sourceModel, _target, _newName, _replace }) c.TextChanged += (_, _) => RefreshWrite();
        foreach (var rb in new[] { _asNew, _asReplace }) rb.CheckedChanged += (_, _) => RefreshWrite();
        foreach (var cb in new[] { _loop, _inPlace, _matchRest }) cb.CheckedChanged += (_, _) => RefreshWrite();
        _build.Click += async (_, _) => await BuildAsync();
        _write.Click += (_, _) => WriteMod();
        _writeOther.Click += (_, _) => { if (_write.Enabled) ModPicker.Show(_writeOther, _studio, "Write the animation into which mod?", async mod => await WriteInto(mod)); };
        _timer.Tick += (_, _) => Step(1);
        _scrub.Scroll += (_, _) => { _timer.Stop(); _frame = _scrub.Value; Step(0); };
        FormClosed += (_, _) => _timer.Dispose();

        var van = studio.Vanilla;
        if (van != null)
            _target.Items.AddRange(van.Paths.Where(p => p.StartsWith("Model/", StringComparison.Ordinal) && p.EndsWith(".bfres.zs", StringComparison.Ordinal) && !p.Contains(".anim.", StringComparison.Ordinal) && !p.Contains("Skeleton"))
                                      .OrderBy(p => p, StringComparer.Ordinal).Cast<object>().ToArray());
        if (targetModel != null) { _target.Text = targetModel; FillArchives(); }
        if (replace != null)
        {
            // the clip's set may be one the character shares (not found by its name): it is offered too
            if (!_archive.Items.Contains(replace.Archive)) _archive.Items.Add(replace.Archive);
            _archive.SelectedItem = replace.Archive;
            _asReplace.Checked = true;
            _replace.Text = replace.Clip;
            _loop.Checked = replace.Loop;
        }
        RefreshWrite();
        Theme.Apply(this);
        EnableDrop(this);
        if (initialFile != null) Shown += (_, _) => DropFiles([initialFile]);
    }

    void Browse()
    {
        using var dlg = new OpenFileDialog { Filter = $"Animations ({Import.FileIdentification.AnimationPatterns})|{Import.FileIdentification.AnimationPatterns}|All files|*.*" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        _source.Text = dlg.FileName;
        ReadSource();
    }

    void ReadSource()
    {
        string s = _source.Text.Trim();
        _clip.Items.Clear();
        if (s.Length == 0) return;
        try
        {
            if (!File.Exists(s) && s.EndsWith(".anim.bfres.zs", StringComparison.OrdinalIgnoreCase) && _studio.Vanilla?.Read(s) is { } raw && _studio.EnsureExternalStrings())
            {
                var arc = AnimationArchive.Load(_studio.Game.Decompress(raw, s));
                _clip.Items.AddRange(arc.Skeletal.Select(c => (object)c.Name).ToArray());
            }
            else
            {
                var sk = SourceAnimationReader.Load(s, null, SkeletonPath());
                _clip.Items.AddRange(sk.Clips.Select(c => (object)c.Name).ToArray());
                _notes.Text = $"{Path.GetFileName(s)}: {sk.Joints.Count} joints, {sk.Clips.Count} animation(s) ({sk.Space})\r\n" + string.Join("\r\n", sk.Clips.Select(c => $"  {c.Name}: {c.FrameCount} frames ({c.Seconds:0.##} s)"))
                              + (sk.Warnings.Count > 0 ? "\r\n" + string.Join("\r\n", sk.Warnings) : "");
                // a Skyrim rest pose isn't the character's: retarget by where the limbs point
                if (IsHkx(s)) _matchRest.Checked = true;
            }
            if (_clip.Items.Count > 0) _clip.SelectedIndex = 0;
            if (_newName.Text.Length == 0 && _clip.Text.Length > 0) _newName.Text = AnimImporter.Sanitize(_clip.Text);
        }
        catch (Exception ex) { _notes.Text = ex.Message; }
    }

    static bool IsHkx(string f) => f.Trim().EndsWith(".hkx", StringComparison.OrdinalIgnoreCase);
    string? SkeletonPath() => _skeleton.Text.Trim().Length > 0 ? _skeleton.Text.Trim() : null;

    static string[] DroppedFiles(DragEventArgs e) =>
        e.Data?.GetData(DataFormats.FileDrop) is string[] files
            ? files.Where(f => File.Exists(f) && Import.FileIdentification.IsAnimationFile(f)).ToArray()
            : [];

    /// Every child accepts drops too (WinForms raises drag events on the control under the mouse, not its form).
    void EnableDrop(Control root)
    {
        foreach (Control c in root.Controls) EnableDrop(c);
        if (root == this) return;
        try { root.AllowDrop = true; } catch (InvalidOperationException) { return; }
        root.DragEnter += (_, e) => e.Effect = DroppedFiles(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        root.DragDrop += (_, e) => DropFiles(DroppedFiles(e));
    }

    /// Dropped (or opened-with) files: an animation becomes the source; a skeleton-only .hkx fills the HKX skeleton
    /// slot (and re-reads the source when that's an .hkx animation).
    public void DropFiles(string[] files)
    {
        string? anim = null, skeleton = null;
        foreach (var f in files)
        {
            if (IsHkx(f) && IsSkeletonOnly(f)) skeleton ??= f;
            else anim ??= f;
        }
        if (skeleton != null) _skeleton.Text = skeleton;
        if (anim != null) _source.Text = anim;
        if (anim != null || skeleton != null && IsHkx(_source.Text)) ReadSource();
        else if (skeleton != null) _notes.Text = $"{Path.GetFileName(skeleton)} is a skeleton (no animation): it's used for the .hkx animation you open next.";
    }

    static bool IsSkeletonOnly(string hkx)
    {
        try { var f = Import.Anim.Hkx.HkxFile.Load(hkx); return f.Animations.Count == 0 && f.Skeletons.Count > 0; }
        catch { return false; }
    }

    /// "Convert HKX to FBX / Blend…": asks for the animation (the current source when that's an .hkx), the skeleton
    /// only when it can't be found, and where to write (.fbx, .blend or .glb).
    async Task ConvertHkxAsync()
    {
        string hkx = IsHkx(_source.Text) && File.Exists(_source.Text.Trim()) ? _source.Text.Trim() : "";
        if (hkx.Length == 0)
        {
            using var dlg = new OpenFileDialog { Filter = "Havok animation (*.hkx)|*.hkx|All files|*.*", Title = "HKX animation to convert" };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            hkx = dlg.FileName;
        }
        string? skeleton = SkeletonPath();
        try
        {
            var f = Import.Anim.Hkx.HkxFile.Load(hkx);
            if (f.Animations.Count == 0) { _notes.Text = $"{Path.GetFileName(hkx)} has no animation (it holds {string.Join(", ", f.ClassCounts().Select(c => c.Class).Take(5))})."; return; }
            if (skeleton == null)
            {
                try { Import.Anim.Hkx.HkxSkeletonFinder.Resolve(f, hkx, null); }
                catch (FileNotFoundException ex)
                {
                    MessageBox.Show(this, ex.Message + "\n\nChoose the skeleton.hkx it was made for.", "Skeleton not found", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    using var dlg = new OpenFileDialog { Filter = "Havok skeleton (skeleton*.hkx)|*.hkx|All files|*.*", Title = "Skeleton for " + Path.GetFileName(hkx) };
                    if (dlg.ShowDialog(this) != DialogResult.OK) return;
                    skeleton = dlg.FileName;
                    _skeleton.Text = skeleton;
                }
            }
        }
        catch (Exception ex) { _notes.Text = "Couldn't read " + Path.GetFileName(hkx) + ": " + ex.Message; return; }
        string output;
        using (var save = new SaveFileDialog
        {
            Filter = "FBX (*.fbx)|*.fbx|Blender (*.blend)|*.blend|glTF binary (*.glb)|*.glb", FileName = Path.GetFileNameWithoutExtension(hkx),
            Title = "Convert " + Path.GetFileName(hkx) + " to", OverwritePrompt = true,
        })
        {
            if (save.ShowDialog(this) != DialogResult.OK) return;
            output = save.FileName;
            string want = save.FilterIndex switch { 2 => ".blend", 3 => ".glb", _ => ".fbx" };
            if (!output.EndsWith(want, StringComparison.OrdinalIgnoreCase)) output = Path.ChangeExtension(output, want);
        }
        _convertHkx.Enabled = false;
        _notes.Text = $"Converting {Path.GetFileName(hkx)}" + (output.EndsWith(".glb", StringComparison.OrdinalIgnoreCase) ? "…" : " (Blender runs in the background; this takes a few seconds)…");
        try
        {
            var res = await Task.Run(() => Import.Anim.Hkx.HkxConvert.Convert(hkx, output, new Import.Anim.Hkx.HkxConvert.Options { Skeleton = skeleton }));
            string msg = $"Wrote {res.Output}";
            _notes.Text = string.Join("\r\n", res.Notes) + "\r\n" + msg;
            _log(msg);
        }
        catch (Exception ex) { _notes.Text = "Couldn't convert " + Path.GetFileName(hkx) + ": " + ex.Message; }
        finally { _convertHkx.Enabled = true; }
    }

    /// Write is on only while the preview matches the form. Any change after "Retarget and preview" (the source, its
    /// clip, the clip name, Add new / Replace, the options, the character or set) would otherwise write the old
    /// result under the old name and options, so Write waits for the next preview and the line under it says why.
    void RefreshWrite()
    {
        string why = WhyNoWrite();
        _write.Enabled = _writeOther.Enabled = why.Length == 0 && !_writing && !_building && _result != null;
        _why.Text = why;
        _why.Visible = why.Length > 0;
    }

    string WhyNoWrite()
    {
        if (_writing || _building) return "";
        if (_result == null || _builtRequest == null) return "Retarget and preview first: Save to mod… saves what the preview shows.";
        var now = Inputs();
        if (now.TargetModel != _builtRequest.TargetModel || now.TargetArchive != _builtRequest.TargetArchive)
            return "The character or animation set changed: retarget and preview again before writing.";
        return SameSettings(now, _builtRequest) ? "" : "Settings changed since the preview: retarget and preview again before writing.";
    }

    /// The inputs the form sets (HeightRatio and BoneOverrides aren't on it).
    static bool SameSettings(AnimImportRequest a, AnimImportRequest b) =>
        a.Source == b.Source && a.SourceClip == b.SourceClip && a.SourceModel == b.SourceModel && a.HkxSkeleton == b.HkxSkeleton &&
        a.TargetModel == b.TargetModel && a.TargetArchive == b.TargetArchive && a.Replace == b.Replace && a.Name == b.Name &&
        a.Loop == b.Loop && a.InPlace == b.InPlace && a.MatchRestPose == b.MatchRestPose;

    void FillArchives()
    {
        _archive.Items.Clear();
        if (_target.Text.Trim().Length == 0) return;
        try { _archive.Items.AddRange(AnimImporter.ArchivesFor(_studio, _target.Text.Trim()).Cast<object>().ToArray()); } catch { }
        if (_archive.Items.Count > 0) _archive.SelectedIndex = _archive.Items.Count > 1 ? 1 : 0;
    }

    void FillClips()
    {
        _replace.Items.Clear();
        if (_archive.SelectedItem is not string a || _studio.Vanilla?.Read(a) is not { } raw) return;
        try
        {
            var img = new Import.Write.BfresImage(_studio.Game.Decompress(raw, a));
            _replace.Items.AddRange(Fska.ReadAll(img).Select(c => (object)c.Name).ToArray());
        }
        catch { }
    }

    AnimImportRequest Request() => _archive.SelectedItem is string ? Inputs() : throw new ArgumentException("Choose the character's animation archive.");

    /// What the form asks for now (no archive picked yet reads as "").
    internal AnimImportRequest Inputs() => new()
    {
        Source = _source.Text.Trim(), SourceClip = _clip.Text.Length > 0 ? _clip.Text : null, SourceModel = _sourceModel.Text.Trim().Length > 0 ? _sourceModel.Text.Trim() : null,
        HkxSkeleton = SkeletonPath(),
        TargetModel = _target.Text.Trim(), TargetArchive = _archive.SelectedItem as string ?? "",
        Replace = _asReplace.Checked ? _replace.Text.Trim() : null, Name = _asNew.Checked ? _newName.Text.Trim() : null,
        Loop = _loop.Checked, InPlace = _inPlace.Checked, MatchRestPose = _matchRest.Checked,
    };

    /// A finished "Retarget and preview": the result and what it was built from.
    internal void Built(AnimImportRequest q, AnimImportResult r)
    {
        _result = r;
        _builtArchive = q.TargetArchive; _builtRequest = q;
        RefreshWrite();   // inputs changed while it was building: out of date already
    }

    internal bool WriteEnabled => _write.Enabled;
    internal string WhyText => _why.Text;

    async Task BuildAsync()
    {
        _build.Enabled = false; _building = true; RefreshWrite(); _timer.Stop();
        _notes.Text = "Retargeting…";
        try
        {
            var q = Request();
            string? mod = _modRoot();
            var r = await Task.Run(() => AnimImporter.Build(_studio, q, mod));
            _notes.Text = string.Join("\r\n", r.Notes) + $"\r\nstretch while playing: {r.Stretch:P1}";
            if (_vp != null)
            {
                _vp.Textures ??= MainForm.GameTextureLibrary(_studio);   // the window's game textures (one shared budget, decoded once)
                _vp.Model = r.Target;
                foreach (var b in r.Target.DefaultHidden) _vp.HiddenBones.Add(b);
                _vp.FrameModel();
            }
            _binding = ClipBinding.Same(r.Loaded, r.Target);   // the Characters tab's path for a clip on its own character
            _pose = Pose.Bind(r.Target);
            _scrub.Maximum = Math.Max(1, r.Loaded.FrameCount);
            _frame = 0;
            _timer.Start();
            _building = false;
            Built(q, r);
        }
        catch (Exception ex) { _notes.Text = ex.Message; _builtRequest = null; }   // the shown preview isn't what the form asks for any more
        finally { _build.Enabled = true; _building = false; RefreshWrite(); }
    }

    /// Renders the window offscreen after an import (screenshots for docs): the form, with the 3D preview drawn into it.
    public static void SaveScreenshot(Studio studio, AnimImportRequest q, string png, float frame)
    {
        using var f = new AnimImportForm(studio, () => null, _ => { }, q.TargetModel)
        { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), FormBorderStyle = FormBorderStyle.None };
        f.Show();
        Application.DoEvents();
        f._source.Text = q.Source; f._clip.Text = q.SourceClip ?? ""; f._sourceModel.Text = q.SourceModel ?? "";
        f._archive.SelectedItem = q.TargetArchive;
        if (q.Replace != null) { f._asReplace.Checked = true; f._replace.Text = q.Replace; } else f._newName.Text = q.Name ?? "";
        f._loop.Checked = q.Loop; f._inPlace.Checked = q.InPlace; f._matchRest.Checked = q.MatchRestPose;
        var r = AnimImporter.Build(studio, q);
        f._notes.Text = string.Join("\r\n", r.Notes) + $"\r\nstretch while playing: {r.Stretch:P1}";
        f.Built(f.Inputs(), r);   // built from what the form shows, so Write and its "why" line agree in the shot
        string? shot = null;
        if (f._vp != null)
        {
            f._vp.Textures = MainForm.GameTextureLibrary(studio);
            ((Preview.Textures.TextureLibrary)f._vp.Textures).PrefetchAsync(r.Target.Materials.Select(m => m.Albedo).OfType<string>()).Wait();
            f._vp.Model = r.Target;
            foreach (var b in r.Target.DefaultHidden) f._vp.HiddenBones.Add(b);
            f._vp.FrameModel();
            f._binding = ClipBinding.Same(r.Loaded, r.Target);
            f._pose = Pose.Bind(r.Target);
            f._scrub.Maximum = Math.Max(1, r.Loaded.FrameCount);
            f._frame = frame; f.Step(0); f._scrub.Value = Math.Clamp((int)frame, 0, f._scrub.Maximum);
            shot = Path.Combine(Path.GetTempPath(), "animimport_vp_" + Guid.NewGuid().ToString("N") + ".png");
            f._vp.SavePng(shot, f._vp.Width, f._vp.Height);
        }
        Application.DoEvents();
        using var bmp = new Bitmap(f.Width, f.Height);
        f.DrawToBitmap(bmp, new Rectangle(Point.Empty, f.Size));
        if (shot != null && f._vp != null)
        {
            using var g = Graphics.FromImage(bmp);
            using var img = Image.FromFile(shot);
            var at = f.PointToClient(f._vp.PointToScreen(Point.Empty));
            g.DrawImage(img, at.X, at.Y, f._vp.Width, f._vp.Height);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(png))!);
        bmp.Save(png, System.Drawing.Imaging.ImageFormat.Png);
        f.Close();
        if (shot != null) try { File.Delete(shot); } catch { }
    }

    void Step(float df)
    {
        if (_result == null || _binding == null || _pose == null || _vp == null) return;
        var clip = _result.Loaded;
        _frame += df;
        if (_frame > clip.FrameCount) _frame = clip.Loop ? 0 : clip.FrameCount;
        _binding.ResetUnbound(_pose);
        clip.Sample(_frame, _pose, _binding);
        _vp.SetPose(_pose);
        if (df != 0) _scrub.Value = Math.Clamp((int)_frame, 0, _scrub.Maximum);
    }

    /// "Write to mod…": the mod is chosen here (the same menu as every other "which mod" question). The clip is
    /// added to that mod's copy of the set: when the preview was built on another copy (the game's, or another
    /// mod's), it is built again on the chosen mod's first, so the imports already in that mod's set are kept.
    void WriteMod()
    {
        if (_result == null || _writing) return;
        if (WorkingModWrite.Of(_modRoot) is { } working) { _ = WriteInto(working); return; }
        ModPicker.Show(_write, _studio, "Write the animation into which mod?", async mod => await WriteInto(mod));
    }

    async Task WriteInto(ModTarget mod)
    {
        if (_result == null || _builtArchive == null || _writing) return;
        _writing = true; RefreshWrite(); _build.Enabled = false;
        try
        {
            string archive = _builtArchive;
            var result = _result;
            if (!AnimImporter.CanWriteTo(result, archive, mod.Root, out _) && _builtRequest is { } q)
            {
                _notes.AppendText($"\r\nAdding it to {mod.Name}'s copy of {Path.GetFileName(archive).Split('.')[0]}, so the animations already imported there are kept…");
                result = await Task.Run(() => AnimImporter.Build(_studio, q, mod.Root));
                _result = result;
            }
            // in a write session: installs and the install check wait for it; a throw fails it
            var f = await WorkingModWrite.InSessionAsync(_studio, mod, $"the animation import into {Path.GetFileName(archive).Split('.')[0]}",
                                                         _ => Task.Run(() => AnimImporter.Write(_studio, result, archive, mod)));
            string msg = $"Wrote {f} into {mod.Name}" + (result.BackedUp != null ? $" (previous copy backed up to {result.BackedUp})" : "");
            _notes.AppendText("\r\n" + msg);
            _log(msg);
            if (_builtRequest?.Replace == null) _log("  " + AnimImporter.NewNameNote);
            // a replace is recorded beside the mod (its ⇄ mark in the lists): one that couldn't be is said here
            else if (result.RecordProblem is { } unrecorded)
            {
                string said = $"The clip was replaced, but not recorded as a swap, so the lists won't mark it: {unrecorded}";
                _notes.AppendText("\r\n" + said);
                _log(said);
            }
            Wrote?.Invoke(f, archive, mod);
        }
        catch (Exception ex) { _notes.AppendText("\r\nCouldn't write: " + ex.Message); }
        finally
        {
            _writing = false;
            if (!IsDisposed) { _build.Enabled = true; RefreshWrite(); }
        }
    }
}
