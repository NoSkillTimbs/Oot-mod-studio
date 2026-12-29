using System.Numerics;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Preview.GameDraw;

/// A model posed by copying the wearer's bones of the same names (the game's SameBoneModelBind: worn armour).
public sealed class BoundModel
{
    public required PreviewModel Model { get; init; }
    /// Its materials the game hides in this state.
    public HashSet<string> HiddenMaterials { get; init; } = new(StringComparer.Ordinal);
    public bool Visible { get; set; } = true;
    /// Set for a second character with a pose of its own (<see cref="BoneBind.Skin(PreviewModel, Pose)"/>); null: worn by
    /// the character shown and posed with it.
    public Matrix4x4[]? Posed { get; set; }
}

public static class BoneBind
{
    /// Skinning matrices of a model in a pose of its own.
    public static Matrix4x4[] Skin(PreviewModel model, Pose pose)
    {
        var w = new Matrix4x4[model.Bones.Count];
        for (int i = 0; i < w.Length; i++) { var l = PreviewModel.Local(pose.Scale[i], pose.Rotation[i], pose.Translation[i]); w[i] = model.Bones[i].Parent is >= 0 and var p ? l * w[p] : l; }
        for (int i = 0; i < w.Length; i++) w[i] = model.Bones[i].InverseBind * w[i];
        return w;
    }

    /// World matrices for <paramref name="armour"/> on <paramref name="wearer"/> posed as <paramref name="wearerWorld"/>:
    /// every armour bone the wearer also has takes the wearer bone's rotation and position (RotTrans) with its own
    /// scale; the others hang from their armour parent by their own bind transform. Bones come parent-first.
    /// For the armour on Link these are the armour's own bind matrices at Link's bind pose (they share his skeleton).
    public static Matrix4x4[] World(PreviewModel armour, PreviewModel wearer, IReadOnlyList<Matrix4x4> wearerWorld)
    {
        var w = new Matrix4x4[armour.Bones.Count];
        for (int i = 0; i < w.Length; i++)
        {
            var b = armour.Bones[i];
            int j = wearer.Bone(b.Name);
            if (j >= 0 && j < wearerWorld.Count && Matrix4x4.Decompose(wearerWorld[j], out _, out var r, out var t))
                w[i] = Matrix4x4.CreateScale(b.Scale) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
            else
            {
                var l = PreviewModel.Local(b.Scale, b.Rotation, b.Translation);
                w[i] = b.Parent >= 0 && b.Parent < i ? l * w[b.Parent] : l;
            }
        }
        return w;
    }

    /// Skinning matrices (inverse bind * world) for <see cref="World"/>.
    public static Matrix4x4[] Skin(PreviewModel armour, PreviewModel wearer, IReadOnlyList<Matrix4x4> wearerWorld)
    {
        var w = World(armour, wearer, wearerWorld);
        for (int i = 0; i < w.Length; i++) w[i] = armour.Bones[i].InverseBind * w[i];
        return w;
    }

    /// Armour bones the wearer has whose armour parent chain passes through a bone the wearer lacks: the only bones where
    /// copying world matrices and copying local transforms would differ (none on the game's gauntlets and boots).
    public static List<string> SharedUnderUnshared(PreviewModel armour, PreviewModel wearer)
    {
        var res = new List<string>();
        for (int i = 0; i < armour.Bones.Count; i++)
        {
            if (wearer.Bone(armour.Bones[i].Name) < 0) continue;
            for (int p = armour.Bones[i].Parent; p >= 0; p = armour.Bones[p].Parent)
                if (wearer.Bone(armour.Bones[p].Name) < 0) { res.Add(armour.Bones[i].Name); break; }
        }
        return res;
    }
}

/// The pose the game shows: the clip's pose with the helper bones driven by the game's rule (when there is one).
public static class GamePose
{
    /// A copy of <paramref name="pose"/> with <paramref name="helper"/> applied (the input is left alone); the input
    /// itself when there is no rule.
    public static Pose Apply(PreviewModel model, Pose pose, HelperBones? helper)
    {
        if (helper == null || pose.Rotation.Length != model.Bones.Count) return pose;
        var p = new Pose(model.Bones.Count);
        p.CopyFrom(pose);
        helper.Apply(p);
        return p;
    }
}

/// A resolved plan with its models loaded, ready for a viewport.
public sealed class GameDrawScene
{
    public required GameDrawPlan Plan { get; init; }
    public required PreviewModel Wearer { get; init; }
    public List<BoundModel> Bound { get; } = [];
    public HelperBones? Helper { get; init; }
    public List<string> Notes { get; } = [];

    /// Loads the plan's armour models (<paramref name="load"/>: romfs path -> model, null when missing) for
    /// <paramref name="wearer"/> (the wearer's model, already loaded by the caller).
    public static GameDrawScene Make(GameDrawPlan plan, PreviewModel wearer, Func<string, PreviewModel?> load)
    {
        HelperBones? helper = null;
        bool player = GameDrawModel.IsPlayer(plan.Actor);
        // in play the players' Head_2 (the face hangs from it) goes back to the Head joint
        try { if (plan.HelperDoc != null) helper = HelperBones.From(plan.HelperDoc, wearer, GameDrawModel.WearsArmourActors(plan.Actor) ? null : b => !InStrand(wearer, b), player ? "Head_2" : null); } catch (Exception) { }
        string? left = null;
        if (helper != null && !player)
        {
            left = !helper.Understood ? "an input of its helper-bone rule isn't known" : !helper.HoldsBind() ? "its helper-bone rule doesn't fit this model at rest" : null;
            if (left != null) helper = null;
        }
        var s = new GameDrawScene { Plan = plan, Wearer = wearer, Helper = helper };
        s.Notes.AddRange(plan.Notes);
        if (left != null) s.Notes.Add($"{plan.Actor}: {left}; the clip's stored helper tracks play.");
        foreach (var d in plan.Models.Skip(1))
        {
            PreviewModel? m = null;
            try { m = load(d.RomfsPath); } catch (Exception e) { s.Notes.Add($"{d.RomfsPath}: {e.Message}"); }
            if (m == null) { s.Notes.Add($"{d.Actor}: {d.RomfsPath} could not be read; not drawn."); continue; }
            s.Bound.Add(new BoundModel { Model = m, HiddenMaterials = new HashSet<string>(d.HiddenMaterials, StringComparer.Ordinal) });
        }
        return s;
    }

    /// A bone of a hanging strand (hair, skirt): in play the cloth has the last word on those, and so has the preview's
    /// (ClothSim), which the rule would hold still.
    static bool InStrand(PreviewModel m, string bone)
    {
        static bool Physics(string n) => n.StartsWith("Ph_", StringComparison.Ordinal) && !new[] { "Assist", "Support", "Pred", "Knee", "Elbow", "Calf", "Wrist" }.Any(n.Contains);
        int i = m.Bone(bone);
        return Physics(bone) && (m.Bones[i].Parent is >= 0 and var p && Physics(m.Bones[p].Name) || m.Bones.Any(b => b.Parent == i && Physics(b.Name)));
    }

    /// The meshes of <paramref name="m"/> drawn when <paramref name="hidden"/> materials are hidden.
    public static IEnumerable<PreviewMesh> Drawn(PreviewModel m, IReadOnlySet<string> hidden) =>
        m.Meshes.Where(x => x.Visible && !(x.Material >= 0 && x.Material < m.Materials.Count && hidden.Contains(m.Materials[x.Material].Name)));

    /// Puts the scene on a viewport whose Model is <see cref="Wearer"/>.
    public void Apply(ModelViewport vp)
    {
        vp.HiddenMaterials.Clear();
        vp.HiddenMaterials.UnionWith(Plan.Wearer.HiddenMaterials);
        vp.BoundModels.Clear();
        vp.BoundModels.AddRange(Bound);
        vp.DetailLevel = Plan.DetailLevel;
        vp.HelperRule = Helper;
    }

    /// Takes everything this module put on a viewport off it again (the default picture).
    public static void Clear(ModelViewport vp)
    {
        vp.HiddenMaterials.Clear();
        vp.BoundModels.Clear();
        vp.DetailLevel = 0;
        vp.HelperRule = null;
    }
}
