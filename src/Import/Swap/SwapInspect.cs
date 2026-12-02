using OotModStudio.Restbl;

namespace OotModStudio.Import.Swap;

/// Read-backs of what a swap wrote, as plain values (for checks and tests that don't reference the BFRES library).
public static class SwapInspect
{
    public sealed record ModelSummary(string FileName, string Model, int Bones, int Smooth, int Rigid, IReadOnlyList<string> Shapes, IReadOnlyList<string> Materials, IReadOnlyList<int> MatrixToBone);
    public sealed record ArchiveSummary(string FileName, string Name, IReadOnlyList<string> Clips, IReadOnlyList<string> Models);

    public static ModelSummary Model(byte[] plainBfres)
    {
        var m = Preview.ResLoader.Load(plainBfres).Models[0];
        var b = m.Skeleton.Bones;
        return new(BfresNames.FileName(plainBfres) ?? "", m.Name, b.Count, b.Count(x => x.SmoothMatrixIndex >= 0), b.Count(x => x.RigidMatrixIndex >= 0),
            m.Shapes.Select(s => s.Name).ToList(), m.Materials.Select(s => s.Name).ToList(), m.Skeleton.MatrixToBoneList.Select(x => (int)x).ToList());
    }

    /// What decides how a material looks: its texture names (sampler order), shader options and parameter block.
    public sealed record MaterialLook(string Name, IReadOnlyList<string> Textures, IReadOnlyList<string> Options, string ParamsSha256);
    public sealed record ModelLooks(int Bones, IReadOnlyList<string> Shapes, IReadOnlyList<int> ShapeMaterials, IReadOnlyList<MaterialLook> Materials);

    public static ModelLooks Looks(byte[] plainBfres)
    {
        var m = Preview.ResLoader.Load(plainBfres).Models[0];
        var mats = m.Materials.Select(x => new MaterialLook(x.Name, x.TextureRefs?.ToList() ?? [],
            x.ShaderAssign is { } sa ? Enumerable.Range(0, sa.ShaderOptions.Count).Select(i => $"{sa.ShaderOptionDict.GetKey(i)}={sa.ShaderOptions[i]}").ToList() : [],
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(x.ShaderParamData ?? [])))).ToList();
        return new(m.Skeleton.Bones.Count, m.Shapes.Select(s => s.Name).ToList(), m.Shapes.Select(s => (int)s.MaterialIndex).ToList(), mats);
    }

    /// Every bone track name the archive's skeletal clips have.
    public static IReadOnlySet<string> Tracks(byte[] plainBfres) =>
        Preview.ResLoader.Load(plainBfres).SkeletalAnims.SelectMany(a => a.BoneAnims.Select(b => b.Name)).ToHashSet(StringComparer.Ordinal);

    public static ArchiveSummary Archive(byte[] plainBfres)
    {
        var r = Preview.ResLoader.Load(plainBfres);
        return new(BfresNames.FileName(plainBfres) ?? "", r.Name, r.SkeletalAnims.Select(s => s.Name).ToList(), r.Models.Select(x => x.Name).ToList());
    }

    /// Runs the RESTBL generator over a mod folder without writing: (entries it would write, its warnings).
    public static (IReadOnlyList<string> Entries, IReadOnlyList<string> Warnings) Restbl(Studio studio, string modRoot)
    {
        var r = studio.Game.Generator.Generate(modRoot, studio.Version, write: false);
        return (r.Entries.Select(e => e.Name).ToList(), r.Warnings.ToList());
    }
}
