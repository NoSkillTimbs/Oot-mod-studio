using System.Numerics;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import;
using OotModStudio.Import.Item;
using OotModStudio.Preview;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// The preview of an item import: the game's item as a pale wire cage (ghosted), the file's model placed on it in
/// its own colours. One bone, bind pose. Pure: the dialog and the pictures use it.
public static class ItemPreview
{
    public static readonly Vector3 GhostColour = new(0.55f, 0.78f, 0.85f);

    public static PreviewModel Compose(PreviewModel? game, SourceModel src, Placement placed, float gameLength, IReadOnlyList<MeshData>? parts = null)
    {
        var pm = new PreviewModel { Name = "ItemImportPreview" };
        pm.Bones.Add(new PreviewBone { Name = "Root", Parent = -1, Scale = Vector3.One, Rotation = Quaternion.Identity, Translation = Vector3.Zero, BindWorld = Matrix4x4.Identity, InverseBind = Matrix4x4.Identity });
        pm.BoneIndex["Root"] = 0;
        if (game != null)
        {
            pm.Materials.Add(new PreviewMaterial { Name = "GameItemGhost", ConstantAlbedo = GhostColour });
            AddMesh(pm, "GameItem", 0, Cage(game, Math.Max(0.0015f, gameLength * 0.0035f)));
        }
        int first = pm.Materials.Count;
        foreach (var m in src.Materials) pm.Materials.Add(new PreviewMaterial { Name = "Import_" + m.Name, ConstantAlbedo = new Vector3(m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z) });
        if (src.Materials.Count == 0) pm.Materials.Add(new PreviewMaterial { Name = "Import", ConstantAlbedo = new Vector3(0.8f) });
        var turn = placed.Transform; turn.Translation = Vector3.Zero;
        foreach (var m in parts ?? src.Meshes)
        {
            var pos = m.Positions.Select(p => Vector3.Transform(p, placed.Transform)).ToArray();
            var nrm = m.Normals.Length == m.Positions.Length ? m.Normals.Select(n => Norm(Vector3.TransformNormal(n, turn))).ToArray() : Enumerable.Repeat(Vector3.UnitY, pos.Length).ToArray();
            int mat = first + Math.Clamp(m.Material, 0, Math.Max(0, src.Materials.Count - 1));
            AddMesh(pm, "Import_" + m.Name, mat, (pos, nrm, m.Indices));
        }
        return pm;
    }

    static Vector3 Norm(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;

    static void AddMesh(PreviewModel pm, string name, int material, (Vector3[] P, Vector3[] N, uint[] I) g)
    {
        if (g.P.Length == 0) return;
        pm.Meshes.Add(new PreviewMesh
        {
            Name = name, Material = material, Positions = g.P, Normals = g.N, Uv0 = new Vector2[g.P.Length], Indices = g.I,
            Influences = 1, Bones = new int[g.P.Length], Weights = Enumerable.Repeat(1f, g.P.Length).ToArray(),
        });
    }

    /// The game item's edges (its farthest detail level, at most 3000 edges) as thin boxes: a wire cage the import
    /// shows through.
    static (Vector3[], Vector3[], uint[]) Cage(PreviewModel game, float w)
    {
        var edges = new HashSet<(int, int, int)>();
        var list = new List<(Vector3 A, Vector3 B)>();
        for (int mi = 0; mi < game.Meshes.Count; mi++)
        {
            var m = game.Meshes[mi];
            if (!m.Visible) continue;
            var idx = m.IndicesAt(m.LodCount - 1);
            for (int t = 0; t + 2 < idx.Length; t += 3)
                for (int k = 0; k < 3; k++)
                {
                    int a = (int)idx[t + k], b = (int)idx[t + (k + 1) % 3];
                    if (a > b) (a, b) = (b, a);
                    if (a < m.Positions.Length && b < m.Positions.Length && edges.Add((mi, a, b))) list.Add((m.Positions[a], m.Positions[b]));
                }
        }
        int step = Math.Max(1, list.Count / 3000);
        var p = new List<Vector3>(); var n = new List<Vector3>(); var ix = new List<uint>();
        for (int e = 0; e < list.Count; e += step)
        {
            var (a, b) = list[e];
            var d = b - a; if (d.LengthSquared() < 1e-12f) continue;
            d = Vector3.Normalize(d);
            var u = Vector3.Normalize(Vector3.Cross(d, MathF.Abs(d.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)) * w;
            var v = Vector3.Normalize(Vector3.Cross(d, u)) * w;
            uint s = (uint)p.Count;
            foreach (var end in new[] { a, b })
                foreach (var c in new[] { u + v, u - v, -u - v, -u + v }) { p.Add(end + c); n.Add(Vector3.Normalize(c)); }
            for (uint k = 0; k < 4; k++)
            {
                uint k1 = (k + 1) % 4;
                ix.AddRange([s + k, s + k1, s + 4 + k1, s + k, s + 4 + k1, s + 4 + k]);
            }
        }
        return ([.. p], [.. n], [.. ix]);
    }
}

/// "Use my own 3D model" for an item: the file, the preview (the file's model placed on the game item's ghost), the
/// placement controls in plain words (each with Reset), the notes, and "Save to <mod>". Every control changes only the
/// placement and the one uniform scale: the model's own shape is never changed.
public sealed class ItemImportDialog : FooterDialog
{
    public ItemPlacement Placement { get; private set; }
    public bool KeepColours => _colours.Checked;
    public string File { get; private set; }
    /// The model read from <see cref="File"/> (another one when "Choose another file…" was used).
    public SourceModel Source => _src;
    public Button AddButtonControl { get; }
    public ModelViewport? Viewport { get; }
    public Label Notes { get; } = new() { AutoSize = false, UseMnemonic = false };

    readonly ItemPlacement _start;
    readonly GameItemShape _game;
    readonly PreviewModel? _gameModel;
    SourceModel _src;
    readonly ToggleSwitch _auto = new(), _length = new(), _flip = new(), _colours = new(), _nearest = new(), _worn = new();
    readonly List<(NumericUpDown Box, Func<ItemPlacement, float> Get, Action<ItemPlacement, float> Set, float Factor)> _numbers = [];
    readonly Label _fileLabel = new() { AutoSize = true, UseMnemonic = false };
    bool _filling;

    /// <param name="chooseFile">asks for another file and reads it (null: cancelled)</param>
    /// <param name="withViewport">false for captures and tests that run without a GL context</param>
    public ItemImportDialog(string itemName, string modName, string file, SourceModel src, GameItemShape game, PreviewModel? gameModel, ItemPlacement start, bool keepColours,
                            Func<(string File, SourceModel Model)?>? chooseFile = null, bool withViewport = true)
    {
        Text = $"Use my own 3D model for {itemName}";
        WidestInL = 74;
        File = file; _src = src; _game = game; _gameModel = gameModel; _start = start.Clone(); Placement = start.Clone();
        _colours.Checked = keepColours;

        var choose = new Button { Text = "Choose another file…", AutoSize = true, UseMnemonic = false };
        choose.Click += (_, _) => { if (chooseFile?.Invoke() is { } got) { File = got.File; _src = got.Model; Refresh3D(); } };
        choose.Enabled = chooseFile != null;
        var fileRow = new ActionRow(new Label { Text = "File:", AutoSize = true, UseMnemonic = false }, _fileLabel, choose);

        var controls = new TableLayoutPanel { ColumnCount = 3, AutoSize = true, Dock = DockStyle.Fill };
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controls.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        void Switch(string text, ToggleSwitch sw, Func<ItemPlacement, bool>? get, Action<ItemPlacement, bool>? set)
        {
            controls.Controls.Add(new Label { Text = text, AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) });
            controls.Controls.Add(sw);
            controls.Controls.Add(new Label { AutoSize = true });
            if (get != null) sw.Checked = get(Placement);
            sw.CheckedChanged += (_, _) => { if (_filling) return; set?.Invoke(Placement, sw.Checked); Refresh3D(); };
        }
        if (game.MainBoneName == "Head_2") Switch("Wear it on the head, like a hat", _worn, p => p.Worn, (p, v) => p.Worn = v);
        Switch("Place it on the item automatically", _auto, p => p.Auto, (p, v) => p.Auto = v);
        Switch("Make it as long as the game's item", _length, p => p.MatchLength, (p, v) => p.MatchLength = v);
        Switch("Turn it end for end", _flip, p => p.Flip, (p, v) => p.Flip = v);
        Switch("Keep the file's vertex colours", _colours, null, null);
        Switch("Moving parts follow their nearest bone", _nearest, p => p.Weights == "nearest", (p, v) => p.Weights = v ? "nearest" : "main");
        void Number(string text, decimal min, decimal max, int decimals, float factor, Func<ItemPlacement, float> get, Action<ItemPlacement, float> set)
        {
            var box = new NumericUpDown { Minimum = min, Maximum = max, DecimalPlaces = decimals, Increment = decimals > 0 ? 0.5m : 5, Width = 90 };
            int side = Shell2.Metrics.ClickH(this);
            var reset = new Button { Text = "↺", Size = new Size(side, side), UseMnemonic = false, AccessibleName = "Reset " + text, Margin = new Padding(3, 1, 3, 1) };
            Ui.Tip(reset, "Back to what it was when this window opened");
            box.Anchor = AnchorStyles.Left;
            controls.Controls.Add(new Label { Text = text, AutoSize = true, UseMnemonic = false, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 8, 0) });
            controls.Controls.Add(box);
            controls.Controls.Add(reset);
            _numbers.Add((box, get, set, factor));
            box.ValueChanged += (_, _) => { if (_filling) return; set(Placement, (float)box.Value / factor); Refresh3D(); };
            reset.Click += (_, _) => { set(Placement, get(_start)); Fill(); Refresh3D(); };
        }
        Number("Size (%)", 5, 2000, 0, 100, p => p.Scale, (p, v) => p.Scale = v);
        Number("Move along it (cm)", -200, 200, 1, 100, p => p.Along, (p, v) => p.Along = v);
        Number("Move across it (cm)", -200, 200, 1, 100, p => p.Across, (p, v) => p.Across = v);
        Number("Move up (cm)", -200, 200, 1, 100, p => p.Up, (p, v) => p.Up = v);
        Number("Twist (°)", -180, 180, 0, 1, p => p.Twist, (p, v) => p.Twist = v);
        Number("Tip up / down (°)", -180, 180, 0, 1, p => p.TipUpDown, (p, v) => p.TipUpDown = v);
        Number("Tip left / right (°)", -180, 180, 0, 1, p => p.TipLeftRight, (p, v) => p.TipLeftRight = v);
        var resetAll = new Button { Text = "Reset all", AutoSize = true, UseMnemonic = false, MinimumSize = new Size(Shell2.Metrics.ButtonW(this), Shell2.Metrics.ButtonH(this)), Margin = new Padding(0, Shell2.Metrics.S(this), 3, 3) };
        resetAll.Click += (_, _) => { Placement = new ItemPlacement { Worn = _start.Worn }; Fill(); Refresh3D(); };
        controls.Controls.Add(resetAll);
        controls.SetColumnSpan(resetAll, 3);

        var split = new TableLayoutPanel { ColumnCount = 2, RowCount = 1 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Control view;
        if (withViewport)
        {
            Viewport = new ModelViewport { Dock = DockStyle.Fill, Background = ViewportBackground.Gradient, MinimumSize = new Size(200, 200) };
            view = Viewport;
        }
        else view = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, MinimumSize = new Size(200, 200) };
        // the controls scroll on a short screen (1280 x 720: the last rows were cut off)
        controls.Dock = DockStyle.None;
        var scroll = _controlsScroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill };
        scroll.Controls.Add(controls);
        _controls = controls;
        controls.SizeChanged += (_, _) => SizeContent();   // (the rows grow after the window's font did)
        split.Controls.Add(view, 0, 0);
        split.Controls.Add(scroll, 1, 0);
        _split = split;

        Stack(70, (fileRow, 0), (split, 22), (Notes, 6));
        AddButtonControl = AddButton($"Save to {modName}", primary: true);
        AddButtonControl.DialogResult = DialogResult.OK;
        var cancel = AddButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        Fill();
        Refresh3D();
    }

    TableLayoutPanel? _split, _controls;
    Panel? _controlsScroll;

    /// The controls' column as wide as they want (with room for the scroll bar); the 3D view takes the rest.
    protected override void SizeContent()
    {
        if (_split == null || _controls == null || _controlsScroll == null) return;
        int want = _controls.GetPreferredSize(Size.Empty).Width + SystemInformation.VerticalScrollBarWidth + 4 * Shell2.Metrics.S(this);   // no sideways scroll bar
        if (_split.ColumnStyles[1] is { SizeType: SizeType.Absolute } now && (int)now.Width == want) return;
        _split.ColumnStyles[1] = new ColumnStyle(SizeType.Absolute, want);
        // moved aside while the column was narrower: back to the names' first letters
        _split.PerformLayout();
        _controlsScroll.AutoScrollPosition = new Point(0, -_controlsScroll.AutoScrollPosition.Y);
    }

    void Fill()
    {
        _filling = true;
        try
        {
            _worn.Checked = Placement.Worn; _auto.Checked = Placement.Auto; _length.Checked = Placement.MatchLength; _flip.Checked = Placement.Flip; _nearest.Checked = Placement.Weights == "nearest";
            foreach (var (box, get, _, f) in _numbers) box.Value = Math.Clamp((decimal)MathF.Round(get(Placement) * f, box.DecimalPlaces), box.Minimum, box.Maximum);
        }
        finally { _filling = false; }
    }

    /// The placement worked out again (cheap: one transform) and the preview and notes redrawn.
    void Refresh3D()
    {
        _fileLabel.Text = Path.GetFileName(File);
        var placed = ItemImport.Place(ItemImport.Points(_src, Placement).ToList(), _game, Placement);
        var kind = PropClassifier.Classify(_src);
        var lines = new List<string>
        {
            "Placement: " + placed.Rule + ".",
            Placement.Weights == "nearest"
                ? "Each part follows the nearest of the item's own bones (for items with moving parts)."
                : $"The whole model follows the item's main bone ({_game.MainBoneName}): moving parts (a hookshot's chain and tip, a bow's string, a shield's straps) move as one piece.",
            $"The game's item: {_game.Length * 100:F0} cm long, {_game.Bones.Count} bone(s), {_game.Lods} detail level(s). Your model keeps its own shape; only its size and placement change.",
        };
        if (!placed.Confident) lines.Insert(0, "Not sure which end is the handle: check the picture and use “Turn it end for end” if it's the wrong way round.");
        if (kind.Bones > 1) lines.Add($"Your file has {kind.Bones} bones; they aren't used (an item is one rigid piece on the game's own bones).");
        Notes.Text = string.Join("\r\n", lines.Select(l => "• " + l));
        if (Viewport != null)
        {
            PreviewScene.Put(Viewport, ItemPreview.Compose(_gameModel, _src, placed, _game.Length, Placement.Worn ? Headwear.Parts(_src) : null));
            Viewport.FrameModel();
        }
    }
}
