using System.Numerics;
using OotModStudio.Import;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Mesh;
using OotModStudio.Preview;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// One part's surface: click it in the preview (or its line in the Materials list) to pick the borrowed game material,
/// transparency and which way it faces.
public sealed partial class ImportScreen
{
    /// The fitted part whose row is open; null: none.
    string? _openPart;
    Point _pressedAt;
    // parts the automatic fix has had its go at, or the user has set: it leaves them alone from then on
    readonly HashSet<string> _holesTried = new(StringComparer.Ordinal);
    // the model built from the fit, with the parts under their own names (the finished preview comes later)
    PreviewModel? _quickParts;

    void HookPartPicking()
    {
        if (_vp == null) return;
        _vp.MouseDown += (_, e) => _pressedAt = e.Location;
        _vp.MouseUp += async (_, e) =>
        {
            // a press that moved is the camera's; with the skeleton shown every click is the joint editor's
            if (e.Button != MouseButtons.Left || Math.Abs(e.X - _pressedAt.X) + Math.Abs(e.Y - _pressedAt.Y) > 3) return;
            if (_vp.ShowSkeleton || _showingGame || _outfitShown != null || _saving || _session.Plan is not { } plan) return;
            await OpenPart(PartAt(e.Location), plan);
        };
    }

    /// The fitted part under a point of the preview, or null.
    string? PartAt(Point at)
    {
        if (_vp?.Model is not { } shown || _quickParts is not { } model) return null;
        // the quick preview has the parts under their own names; the pose shown is carried over bone by bone
        var skin = model.Bones.Select(b => shown.Bone(b.Name) is var i and >= 0 && i < _vp.BoneWorld.Count ? b.InverseBind * _vp.BoneWorld[i] : Matrix4x4.Identity).ToArray();
        int mesh = Pick(model, skin, _vp.ToScreen, _vp.Camera.Eye, at, _vp.HiddenParts);
        return mesh < 0 ? null : model.Meshes[mesh].Name;
    }

    /// The nearest mesh whose triangle covers <paramref name="at"/> on the screen; -1: none.
    internal static int Pick(PreviewModel model, Matrix4x4[] skin, Func<Vector3, PointF?> toScreen, Vector3 eye, PointF at, IReadOnlySet<string> hidden)
    {
        int best = -1; float nearest = float.MaxValue;
        var off = model.DefaultHidden.ToHashSet(StringComparer.Ordinal);
        for (int m = 0; m < model.Meshes.Count; m++)
        {
            var x = model.Meshes[m];
            if (!x.Visible || hidden.Contains(x.Name)) continue;
            var screen = new PointF?[x.Positions.Length];
            var depth = new float[x.Positions.Length];
            for (int v = 0; v < x.Positions.Length; v++)
            {
                var p = Vector3.Zero; float sum = 0;
                for (int k = 0; k < x.Influences; k++)
                {
                    int s = v * x.Influences + k;
                    if (s >= x.Weights.Length || x.Weights[s] <= 0 || x.Bones[s] < 0 || x.Bones[s] >= skin.Length) continue;
                    p += x.Weights[s] * Vector3.Transform(x.Positions[v], skin[x.Bones[s]]); sum += x.Weights[s];
                }
                if (sum <= 0) p = x.Positions[v];
                screen[v] = toScreen(p); depth[v] = Vector3.Distance(p, eye);
            }
            for (int i = 0; i + 2 < x.Indices.Length; i += 3)
            {
                int a = (int)x.Indices[i], b = (int)x.Indices[i + 1], c = (int)x.Indices[i + 2];
                if (screen[a] is not { } pa || screen[b] is not { } pb || screen[c] is not { } pc) continue;
                int bone = a * x.Influences < x.Bones.Length ? x.Bones[a * x.Influences] : -1;
                if (bone >= 0 && bone < model.Bones.Count && off.Contains(model.Bones[bone].Name)) continue;
                float area = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
                if (MathF.Abs(area) < 1e-6f) continue;
                float wa = ((pb.X - at.X) * (pc.Y - at.Y) - (pb.Y - at.Y) * (pc.X - at.X)) / area;
                float wb = ((pc.X - at.X) * (pa.Y - at.Y) - (pc.Y - at.Y) * (pa.X - at.X)) / area;
                float wc = 1 - wa - wb;
                if (wa < 0 || wb < 0 || wc < 0) continue;
                float d = wa * depth[a] + wb * depth[b] + wc * depth[c];
                if (d < nearest) { nearest = d; best = m; }
            }
        }
        return best;
    }

    /// Opens a part's row and marks the part in the preview (null: closes it).
    internal async Task OpenPart(string? part, ImportPlan plan)
    {
        if (part == null && _openPart == null) return;
        _openPart = part;
        if (part != null)
        {
            _whatItDid.Open = true;
            _session.ShowQuick();   // the part is marked on the quick preview, which stays while its row is open
            await ShowMyModel();
        }
        if (IsDisposed || !ReferenceEquals(_session.Plan, plan)) return;
        ShowMaterials(plan);
        if (part != null && _vp != null && _session.Preview is { } model)
        {
            // at rest and still, so the mark stays on and the next click lands on what is seen
            StopTestClip();
            _vp.SetPose(Pose.Bind(model));
            ShowingNow($"Showing \u201c{part}\u201d, at rest");
        }
        MarkPart();
        // the row may be far down the panel
        if (part != null && _materials.Controls.OfType<FlowLayoutPanel>().FirstOrDefault() is { } row) Side.ScrollControlIntoView(row);
    }

    void MarkPart()
    {
        if (_vp?.Model is not { } model) return;
        float[]?[]? mark = null;
        for (int i = 0; _openPart != null && i < model.Meshes.Count; i++)
            if (model.Meshes[i].Name == _openPart)
            {
                mark ??= new float[]?[model.Meshes.Count];
                Array.Fill(mark[i] = new float[model.Meshes[i].Positions.Length], -1f);   // the viewport's picked mark
            }
        _vp.SetHighlight(mark);
        _vp.Invalidate();
    }

    static readonly string[] SurfaceWords = ["As in the file", "Turned over", "Wrong-facing pieces turned", "Both sides"];   // SurfaceMode's order

    /// The target's materials as the list names them: what each is, and where several are the same thing, which one.
    internal static List<string> MaterialLabels(IReadOnlyList<string> names)
    {
        var words = names.Select(MaterialWord).ToList();
        return [.. names.Select((n, i) => words.Count(w => w == words[i]) == 1 ? words[i] : $"{words[i]}, {Which(n, words[i])}")];
    }

    // the game's name without its prefix, and without saying what it is a second time
    static string Which(string name, string word)
    {
        var all = (name.StartsWith("Mt_", StringComparison.Ordinal) ? name[3..] : name).ToLowerInvariant().Split('_');
        var rest = all.Where(p => p != word).ToArray();
        return string.Join(' ', rest.Length > 0 ? rest : all);
    }

    static string MaterialWord(string name) => MaterialResolver.RoleOf(name) switch
    {
        MaterialResolver.Role.None => "other",
        MaterialResolver.Role.Face => "skin",
        MaterialResolver.Role.EyeOuter or MaterialResolver.Role.EyeShadow => "eye",
        var r => r.ToString().ToLowerInvariant(),
    };

    /// The open part's choices: material, transparency with its cut-off, surface, and back to automatic.
    Control PartRow(ImportPlan plan, int index)
    {
        var mesh = plan.Fitted.Meshes[index];
        var now = plan.Materials.For(index);
        var chosen = _session.Settings.PartFixes.GetValueOrDefault(mesh.Name) ?? new PartFix();
        var row = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BackColor = Color.Transparent, Margin = new Padding(Px(14), 0, 0, Px(4)) };
        var why = new Label { AutoSize = true, MaximumSize = new Size(Px(290), 0), UseMnemonic = false, Tag = "warn", Visible = false };
        ComboBox Combo(string name, IEnumerable<string> items, int selected)
        {
            var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Px(280), AccessibleName = name };
            foreach (var i in items) c.Items.Add(i);
            c.SelectedIndex = selected;
            row.Controls.Add(new Label { Text = name, AutoSize = true, Tag = "muted" });
            row.Controls.Add(c);
            return c;
        }
        Task Set(Func<PartFix, PartFix> edit) => Choose(s =>
        {
            _holesTried.Add(mesh.Name);
            var d = new Dictionary<string, PartFix>(s.PartFixes, StringComparer.Ordinal);
            var fix = edit(d.GetValueOrDefault(mesh.Name) ?? new PartFix());
            if (fix.IsAutomatic) d.Remove(mesh.Name); else d[mesh.Name] = fix;
            return s with { PartFixes = d };
        });

        var targets = plan.TargetMaterials.ToList();
        var no = targets.Select(t => MaterialResolver.Unsafe(t, mesh, now.Name, now.MadeFromMaterial)).ToList();
        int current = targets.FindIndex(t => t.Name == now.Borrowed);
        var labels = MaterialLabels([.. targets.Select(t => t.Name)]);
        var material = Combo("Material", labels.Select((l, i) => no[i] is { } r ? $"{l} - can't: {r}" : l), current);
        var tip = new OwnedToolTip();
        material.Disposed += (_, _) => tip.Dispose();
        if (current >= 0) tip.SetToolTip(material, $"The game's {targets[current].Name}");
        material.SelectionChangeCommitted += async (_, _) =>
        {
            int i = material.SelectedIndex;
            if (i < 0) return;
            if (no[i] is { } r) { why.Text = $"{labels[i]} can't be used: {r}."; why.Visible = true; material.SelectedIndex = current; return; }
            await Set(f => f with { Material = targets[i].Name });
        };
        row.Controls.Add(why);
        var look = Combo("Transparency", ["Solid", "Cut-out", "See-through"], (int)Array.IndexOf([Transparency.Solid, Transparency.CutOut, Transparency.SeeThrough], now.Transparency));
        look.SelectionChangeCommitted += async (_, _) => await Set(f => f with { Transparency = new[] { Transparency.Solid, Transparency.CutOut, Transparency.SeeThrough }[look.SelectedIndex] });
        if (now.Transparency == Transparency.CutOut)
        {
            var cut = new NumericUpDown { Minimum = 0.05m, Maximum = 0.95m, DecimalPlaces = 2, Increment = 0.05m, Width = Px(80), Value = Math.Clamp((decimal)now.Cutoff, 0.05m, 0.95m), AccessibleName = "Cut-off" };
            row.Controls.Add(new Label { Text = "Cut-off", AutoSize = true, Tag = "muted" });
            row.Controls.Add(cut);
            cut.ValueChanged += async (_, _) => await Set(f => f with { Cutoff = (float)cut.Value });
        }
        var surface = Combo("Surface", SurfaceWords, (int)chosen.Surface);
        surface.SelectionChangeCommitted += async (_, _) => await Set(f => f with { Surface = (SurfaceMode)surface.SelectedIndex });
        var back = new Button { Text = "Back to automatic", AutoSize = true, Enabled = !chosen.IsAutomatic, Margin = new Padding(0, Px(4), 0, 0) };
        back.Click += async (_, _) => { await Set(_ => new PartFix()); _holesTried.Remove(mesh.Name); };
        row.Controls.Add(back);
        return row;
    }
}
