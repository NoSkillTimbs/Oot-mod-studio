using System.Numerics;
using OotModStudio.Preview;

namespace OotModStudio.Import.Swap;

public static partial class ModelColours
{
    /// The preview's textures with the painted copies on top of <see cref="Inner"/>'s (nothing is written).
    public sealed class Textures(ITextureSource? inner) : ITextureSource
    {
        public ITextureSource? Inner { get; } = inner;
        public IReadOnlyDictionary<string, DecodedTexture> Painted { get; set; } = new Dictionary<string, DecodedTexture>();
        public DecodedTexture? Get(string textureName) => Painted.GetValueOrDefault(textureName) ?? Inner?.Get(textureName);
    }

    /// Names of painted preview pictures hold this, so the viewport can let go of them.
    public const string PreviewMark = "~colour";

    /// What a choice looks like: the painted pictures, and each material's textures, eyes and base colour. Made off the
    /// window's thread; <see cref="Show"/> puts it on a model.
    public sealed record Look(Dictionary<string, DecodedTexture> Pictures,
        List<(string Material, Dictionary<string, string> Textures, EyeLayers.EyeLook? Eyes, Vector3? Colour)> Materials);

    /// <paramref name="turn"/> makes each picture's name new, so an older one on screen isn't reused.
    public static Look Preview(Sheet s, Choice c, int turn = 0, CancellationToken cancel = default)
    {
        var work = Plan(s, c, $"{PreviewMark}{turn}");
        var pictures = new Dictionary<string, DecodedTexture>(StringComparer.Ordinal);
        foreach (var copy in work.Copies)
        {
            cancel.ThrowIfCancellationRequested();
            var was = s.Pictures[copy.From].Picture;
            pictures[copy.Name] = was with { Name = copy.Name, Rgba = Pixels(was.Rgba, copy.Paint) };
        }
        var mats = new List<(string, Dictionary<string, string>, EyeLayers.EyeLook?, Vector3?)>();
        for (int i = 0; i < s.Model.Materials.Count; i++)
        {
            var m = s.Model.Materials[i];
            var textures = new Dictionary<string, string>(m.Textures, StringComparer.Ordinal);
            foreach (var ((mat, slot), name) in work.Slots)
                if (mat == i)
                    foreach (var key in m.Textures.Where(t => t.Value == s.Slots[(mat, slot)]).Select(t => t.Key)) textures[key] = name;
            var eyes = m.EyeLook;
            if (eyes != null && work.Params.TryGetValue((i, EyeLayers.LookParam), out var iris)) eyes = eyes with { Iris = iris };
            var colour = m.ParamColor0;
            if (work.Params.TryGetValue((i, "ns_param_color0"), out var c0)) colour = new(c0.X, c0.Y, c0.Z);
            mats.Add((m.Name, textures, eyes, colour));
        }
        return new(pictures, mats);
    }

    /// Puts <paramref name="look"/> on <paramref name="model"/> (the character's model; a neutral look puts it back).
    public static void Show(PreviewModel model, Look look)
    {
        foreach (var (name, textures, eyes, colour) in look.Materials)
            if (model.Materials.FirstOrDefault(m => m.Name == name) is { } m)
            {
                foreach (var (k, v) in textures) m.Textures[k] = v;
                m.EyeLook = eyes; m.ParamColor0 = colour;
            }
    }
}
