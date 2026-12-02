using System.Numerics;

namespace OotModStudio.Preview.Animation;

/// Finds animations that would stretch or pull apart a model: clips authored for a differently proportioned skeleton
/// (an adult clip on a child, another species' set) carry bone translations that move joints away from where this
/// model's mesh expects them. Rotation-only differences never change bone lengths, so the check is purely geometric:
/// sample a few frames and compare each body bone's distance to its parent against the bind pose.
public static class ClipHealth
{
    /// Above this the preview treats a clip as broken for the model (25% longer/shorter bone, or a joint popped off).
    public const float Threshold = 0.25f;

    static bool Skip(string n) =>
        n is "Root" or "Skl_Root" or "Trans" || n.Contains("Weapon") || n.Contains("Pod") || n.Contains("Effect") || n.Contains("Camera") ||
        // physics strands are free to move in the game too (hair, skirts) - except face bones named Ph_ (eyelids, brows)
        (n.StartsWith("Ph_", StringComparison.Ordinal) && !Face(n));

    /// Face rig bones: tiny, so judged by how far they move (cm) rather than by percentage.
    static bool Face(string n) =>
        n.Contains("Eye") || n.Contains("Teeth") || n.Contains("Tongue") || n.Contains("Jaw") || n.Contains("Mouth") || n.Contains("Lip") ||
        n.Contains("Cheek") || n.Contains("Brow") || n.Contains("Nose") || n.Contains("Chin");

    /// Bones whose length is free to change (root/trans, weapons, effects, cameras, physics strands): never judged.
    public static bool IsFree(string bone) => Skip(bone);

    /// Small face rig bones, judged by distance moved rather than by percentage.
    public static bool IsFace(string bone) => Face(bone);

    /// 0 = bone lengths kept; 0.3 = some body bone 30% off its modelled length; larger = joints pulled apart.
    public static float Distortion(SkeletalClip clip, ClipBinding binding, PreviewModel model, int samples = 6)
    {
        int n = model.Bones.Count;
        var bind = model.Bones.Select(b => b.BindWorld.Translation).ToArray();
        int root = new[] { "Skl_Root", "Waist", "Root" }.Select(model.Bone).FirstOrDefault(b => b >= 0, 0);
        float scale = Math.Max(0.3f, bind[root].Y / 0.9f);
        // bones the clip drives (only those can be distorted by it), with a parent that isn't the free-moving root
        var check = new List<(int bone, int parent, float len, bool face)>();
        var driven = new HashSet<int>(binding.Bones.Where(b => b.TargetBone >= 0).Select(b => b.TargetBone));
        for (int i = 0; i < n; i++)
        {
            int p = model.Bones[i].Parent;
            if (p < 0 || !driven.Contains(i) || Skip(model.Bones[i].Name) || Skip(model.Bones[p].Name)) continue;
            check.Add((i, p, Vector3.Distance(bind[i], bind[p]), Face(model.Bones[i].Name)));
        }
        if (check.Count == 0) return 0;
        var pose = Pose.Bind(model);
        float worst = 0;
        int frames = Math.Max(1, clip.FrameCount);
        for (int s = 0; s < samples; s++)
        {
            float f = samples == 1 ? 0 : s * (frames - 1) / (float)(samples - 1);
            binding.ResetUnbound(pose);
            clip.Sample(f, pose, binding);
            var w = model.World(pose);
            foreach (var (i, p, len, face) in check)
            {
                float now = Vector3.Distance(w[i].Translation, w[p].Translation);
                // Body: relative length change (a joint on its parent counts against 2 cm). Face: change measured against
                // 4 cm, so lips/eyelids moving a few mm are fine but a face rig built for another head (1.5 cm+ off) is not.
                float d = MathF.Abs(now - len) / Math.Max(len, (face ? 0.04f : 0.02f) * scale);
                if (face && MathF.Abs(now - len) < 0.006f * scale) d = 0;
                if (d > worst) worst = d;
            }
        }
        return worst;
    }
}
