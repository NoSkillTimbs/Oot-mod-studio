using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// All animations of one .anim.bfres (skeletal, material, bone visibility). Loading parses the file once through
/// <see cref="ResLoader"/>; per clip metadata is available right away and curves are compiled when a clip is sampled.
public sealed class AnimationArchive
{
    public string Name { get; }
    public IReadOnlyList<SkeletalClip> Skeletal { get; }
    public IReadOnlyList<MaterialClip> Material { get; }
    public IReadOnlyList<VisibilityClip> Visibility { get; }
    public ResFile Res { get; }

    AnimationArchive(string name, ResFile res, RawCurveReader raw)
    {
        Name = name;
        Res = res;
        Skeletal = (res.SkeletalAnims ?? []).Select((a, i) => new SkeletalClip(a, raw, i)).ToArray();
        Material = (res.MaterialAnims ?? []).Select(a => new MaterialClip(a, raw)).ToArray();
        Visibility = (res.BoneVisibilityAnims ?? []).Select(a => new VisibilityClip(a, raw)).ToArray();
    }

    /// Loads a decompressed .anim.bfres. Install the external string table (ResLoader.SetExternalStrings) first.
    public static AnimationArchive Load(byte[] plainBfres, string? name = null)
    {
        var res = ResLoader.Load(plainBfres);
        return new AnimationArchive(name ?? res.Name ?? "anim", res, new RawCurveReader(plainBfres));
    }

    public SkeletalClip? FindSkeletal(string name) => Skeletal.FirstOrDefault(c => c.Name == name);
}

public enum ClipKind { Skeletal, Material, Visibility }

/// Name/frames/loop and the bones (skeletal, visibility) or materials (material) a clip touches.
public sealed record ClipInfo(ClipKind Kind, string Name, int FrameCount, bool Loop, IReadOnlyList<string> Targets, MaterialChannelCategory Categories);
