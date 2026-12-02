using System.Numerics;
using OotModStudio.Import.Write;
using OotModStudio.Preview;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Import.Source;

/// Game models as import sources: swap one character's model onto another's skeleton (Ruto as Link), and fill in
/// textures an imported file lost by taking them from the game character it was made from.
public static class GameModelSource
{
    /// One decoded-texture cache per opened game dump (a new dump gets a new one): imports used to decode the same
    /// game textures again on every fit and every build.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mods.VanillaStore, TextureLibrary> Shared = new();
    const long SharedCap = 384L * 1024 * 1024;

    static TextureLibrary Textures(Studio studio) =>
        studio.Vanilla is { } v
            ? Shared.GetValue(v, store => new TextureLibrary(rel => store.Read(rel), (d, p) => studio.Game.Decompress(d, p), SharedCap))
            : new(rel => studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p));

    /// Reads a vanilla character as a SourceModel: its bind-pose skeleton, every part (LOD0, with second UVs, colours
    /// and extra attributes), and its materials with their albedo images decoded.
    public static SourceModel Load(Studio studio, string romfsPath, IProgress<(double frac, string step)>? progress = null)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Set the game dump (.nup) in Settings first.");
        progress?.Report((0.05, "reading the game model"));
        var raw = studio.Vanilla?.Read(romfsPath) ?? throw new FileNotFoundException($"{romfsPath} isn't in the game dump.");
        var plain = studio.Game.Decompress(raw, romfsPath);
        var pm = PreviewModelLoader.Load(plain, Path.GetFileName(romfsPath).Split('.')[0]);
        var src = new SourceModel { File = romfsPath };
        foreach (var b in pm.Bones) src.Bones.Add(new SourceBone { Name = b.Name, Parent = b.Parent, BindWorld = b.BindWorld });

        progress?.Report((0.3, "reading materials"));
        foreach (var m in pm.Materials)
        {
            // its own render state and base colour texture are "the file's own" (the material resolver copies the
            // texture as it is); a shader colour stands in when the material has no texture to show
            var sm = new SourceMaterial { Name = m.Name, FileTransparency = MaterialLook.TransparencyOf(m), FileCutoff = m.AlphaRef };
            bool has = m.Albedo is { } a && MaterialLook.UsesTexture(m) && studio.Vanilla?.Exists("Tex/" + a + ".bntx.zs") == true;
            if (has) sm.GameTexture = m.Albedo;
            else if (MaterialLook.ConstantColour(m, false) is { } c) sm.BaseColor = new Vector4(c, 1);
            src.Materials.Add(sm);
        }

        progress?.Report((0.7, "reading the parts"));
        var hidden = new HashSet<string>(pm.DefaultHidden, StringComparer.Ordinal);
        foreach (var s in BfresBuilder.ReadShapes(plain))
        {
            if (s.Mesh.Lods.Count == 0) continue;
            var md = Lod0(s.Mesh);
            md.Name = s.Name;
            md.Material = pm.Materials.FindIndex(m => m.Name == s.Material);
            src.Meshes.Add(md);
        }
        if (hidden.Count > 0) src.Warnings.Add($"{hidden.Count} bone(s) are hidden by default in the game (alternate forms); their parts are included.");
        progress?.Report((1, $"{src.Meshes.Count} parts, {src.TriangleCount:N0} triangles"));
        return src;
    }

    /// LOD0 of a shape as a compact mesh (only the vertices LOD0 uses), keeping every attribute.
    static MeshData Lod0(LodMesh lm)
    {
        var m = lm.Mesh; var idx = lm.Lods[0];
        var used = idx.Distinct().OrderBy(x => x).ToArray();
        var map = new Dictionary<uint, uint>(used.Length);
        for (int i = 0; i < used.Length; i++) map[used[i]] = (uint)i;
        T[] Pick<T>(T[] a, int stride = 1)
        {
            var r = new T[used.Length * stride];
            for (int i = 0; i < used.Length; i++) Array.Copy(a, (int)used[i] * stride, r, i * stride, stride);
            return r;
        }
        const int K = MeshData.MaxInfluences;
        var r = new MeshData
        {
            Name = m.Name, Material = m.Material,
            Positions = Pick(m.Positions), Normals = m.Normals.Length == m.VertexCount ? Pick(m.Normals) : [],
            Uv0 = m.Uv0.Length == m.VertexCount ? Pick(m.Uv0) : new Vector2[used.Length],
            Uv1 = m.Uv1?.Length == m.VertexCount ? Pick(m.Uv1) : null,
            Colors = m.Colors?.Length == m.VertexCount ? Pick(m.Colors) : null,
            Tangents = m.Tangents?.Length == m.VertexCount ? Pick(m.Tangents) : null,
            Indices = idx.Select(i => map[i]).ToArray(),
            BoneIndices = Pick(m.BoneIndices, K), Weights = Pick(m.Weights, K),
        };
        foreach (var (k, v) in m.Extra) if (v.Length == m.VertexCount) r.Extra[k] = Pick(v);
        // it's the source character's own game data: never refilled from the target
        if (r.Uv1 != null) r.Origins["_u1"] = AttributeOrigin.Game;
        if (r.Colors != null) r.Origins["_c0"] = AttributeOrigin.Game;
        foreach (var k in r.Extra.Keys) r.Origins[k] = AttributeOrigin.Game;
        return r;
    }

    /// A texture source over the game dump (decoded on demand, cached).
    public static TextureLibrary GameTextures(Studio studio) => Textures(studio);
}
