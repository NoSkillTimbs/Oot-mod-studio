using System.Numerics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

/// Animation tracks a swapped model must not get through the game's retargeting. The engine puts a retargeted
/// clip's rotation on a bone of the same name as it is; for the main body that works (the rigs share axes), but a
/// helper bone can rest turned around on the new model: Saria's Hair_Root rests 180° from Link's, so Link's clips
/// (which animate Hair_Root in nearly every clip) stood her hair upside down. Such tracks are renamed in the
/// animation set copies so they bind to no bone; the bone keeps its rest and its own cloth or helper bones move it.
public static class SwapTracks
{
    /// Beyond this difference between the two rest rotations (local, degrees) a copied rotation points the bone elsewhere.
    public const float Limit = 90;

    /// Bones both skeletons have whose local rest rotations differ by more than <see cref="Limit"/>, other than the main
    /// body, the face rig (eyelids rest mirrored between rigs, yet the working reference mods keep those tracks and
    /// blink fine) and equipment attach points (Weapon_*: the swaps place them where the game expects).
    public static List<string> Turned(PreviewModel animSkeleton, PreviewModel model)
    {
        var res = new List<string>();
        foreach (var b in model.Bones)
        {
            int a = animSkeleton.Bone(b.Name);
            if (a < 0 || Preview.Animation.ClipBinding.IsMainBody(b.Name) || Preview.Animation.ClipBinding.IsFaceName(b.Name) || b.Name.StartsWith("Weapon", StringComparison.Ordinal)) continue;
            float dot = MathF.Abs(Quaternion.Dot(Quaternion.Normalize(animSkeleton.Bones[a].Rotation), Quaternion.Normalize(b.Rotation)));
            if (2 * MathF.Acos(Math.Min(1f, dot)) * 180 / MathF.PI > Limit) res.Add(b.Name);
        }
        return res;
    }

    /// <see cref="Turned(PreviewModel, PreviewModel)"/> from two plain model files; none when either can't be read as
    /// a preview model (a few equipment models such as masks).
    public static List<string> Turned(byte[] animSkeletonPlain, byte[] modelPlain)
    {
        try { return Turned(PreviewModelLoader.Load(animSkeletonPlain), PreviewModelLoader.Load(modelPlain)); }
        catch (Exception) { return []; }
    }

    /// The face rig of the animations' skeleton (Face_Root, its non-Ph_ descendants, other face-named bones) that the
    /// model has too: tracks the swap leaves out when the model's own face clips drive its face.
    public static List<string> Face(byte[] animSkeletonPlain, byte[] modelPlain)
    {
        try
        {
            var a = PreviewModelLoader.Load(animSkeletonPlain); var m = PreviewModelLoader.Load(modelPlain);
            var face = Preview.Animation.ClipBinding.FaceBoneNames(a);
            return a.Bones.Select(b => b.Name).Where(n => face.Contains(n) && m.Bone(n) >= 0).ToList();
        }
        catch (Exception) { return []; }
    }

    /// Garment bones both skeletons have (skirt, dress, robe, apron by name; not the main body) where the model's garment
    /// is long: the bone's chain in the model reaches below the knees while the skeleton's ends above them. The
    /// skeleton's clips animate its own short garment there (Link's tunic skirt flares in every step, run and jump), and
    /// the game would put those turns on the top of the long dress (young Malon's and young Zelda's Ph_Skirt_1_* rings),
    /// throwing the hem out; the dress's own cloth and helper bones move it instead.
    public static List<string> Garment(PreviewModel animSkeleton, PreviewModel model)
    {
        var res = new List<string>();
        float Knee(PreviewModel m) => m.Bone("Leg_2_L") is var k and >= 0 ? m.Bones[k].BindWorld.Translation.Y : float.NaN;
        float Lowest(PreviewModel m, int b)
        {
            float lo = m.Bones[b].BindWorld.Translation.Y;
            var stack = new Stack<int>(); stack.Push(b);
            while (stack.Count > 0)
            {
                int x = stack.Pop();
                lo = Math.Min(lo, m.Bones[x].BindWorld.Translation.Y);
                for (int c = 0; c < m.Bones.Count; c++) if (m.Bones[c].Parent == x) stack.Push(c);
            }
            return lo;
        }
        float km = Knee(model), ks = Knee(animSkeleton);
        if (float.IsNaN(km) || float.IsNaN(ks)) return res;
        foreach (var b in model.Bones)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(b.Name, "Skirt|Dress|Robe|Apron", System.Text.RegularExpressions.RegexOptions.IgnoreCase) || Preview.Animation.ClipBinding.IsMainBody(b.Name)) continue;
            int s = animSkeleton.Bone(b.Name), i = model.Bone(b.Name);
            if (s < 0 || i < 0) continue;
            if (Lowest(model, i) < km && Lowest(animSkeleton, s) > ks) res.Add(b.Name);
        }
        return res;
    }

    public static List<string> Garment(byte[] animSkeletonPlain, byte[] modelPlain)
    {
        try { return Garment(PreviewModelLoader.Load(animSkeletonPlain), PreviewModelLoader.Load(modelPlain)); }
        catch (Exception) { return []; }
    }

    /// The renames that leave those tracks unbound (a name no skeleton has).
    public static Dictionary<string, string> Unbind(IEnumerable<string> tracks) =>
        tracks.ToDictionary(t => t, t => t + "_NotRetargeted", StringComparer.Ordinal);

    /// An animation archive renamed (<see cref="BfresNames.Rename"/>) with the given tracks unbound; names the
    /// archive doesn't have are skipped.
    public static byte[] RenameArchive(byte[] plain, string fileName, IReadOnlyDictionary<string, string>? unbind)
    {
        if (unbind is not { Count: > 0 }) return BfresNames.Rename(plain, fileName);
        var pool = new BfresImage(plain).StringPool();
        var present = unbind.Where(kv => pool.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        return BfresNames.Rename(plain, fileName, null, present.Count > 0 ? present : null);
    }
}
