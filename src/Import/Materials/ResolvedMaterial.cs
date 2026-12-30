using OotModStudio.Preview;

namespace OotModStudio.Import.Materials;

/// Where a part's base colour texture came from (Q2/Q5 order).
public enum BaseColourSource
{
    /// The file's own image (tinted when the file also sets a Base Color).
    FileImage,
    /// The same-named base colour texture of the made-from character (tinted when the file sets a Base Color).
    MadeFrom,
    /// The made-from material's constant colour (its shader takes the colour from a parameter).
    MadeFromColour,
    /// The file's material colour as a solid image.
    FileColour,
    /// Nothing usable: neutral grey (a warning in Checks).
    Grey,
    /// Same-character edit: the game's own base colour texture, unchanged.
    Game,
}

/// What a texture slot of the borrowed material gets.
public enum SlotSource
{
    /// The base colour texture of the part.
    BaseColour,
    /// Keep the borrowed material's own reference: shared engine textures (LUTs, tiled detail), or the game's own
    /// maps on a same-character edit.
    Keep,
    /// The made-from character's texture for this slot (referenced directly when the target already uses that name,
    /// else copied under one of the target's free names).
    MadeFrom,
    /// A flat neutral map (flat normal, white AO, no masks).
    Neutral,
    /// The part's own glow (emission colour) image: <see cref="ResolvedMaterial.Emissive"/>.
    Emissive,
    /// The file's own normal map: <see cref="ResolvedMaterial.Normal"/>.
    Normal,
    /// One of the file's shading pictures (<see cref="FileShading"/>): <see cref="SlotPlan.Picture"/>.
    Shading,
    /// A colour ramp of its own instead of the game's: <see cref="SlotPlan.Ramp"/>.
    Ramp,
}

// Thin: a thickness of 0.05 (see MaterialResolver.IsThickness). Average: one flat value, the borrowed material's own
// map averaged (SlotPlan.Flat): its masks and roughness at their usual level without the layout of the game's UVs
public enum NeutralMap { FlatNormal, White, Black, Grey, Thin, Average }

public sealed class SlotPlan
{
    public required string Sampler { get; init; }
    /// What the slot gets.
    public required SlotSource Source { get; init; }
    /// Keep: the borrowed material's texture; MadeFrom: the made-from character's texture name.
    public string? GameTexture { get; init; }
    public NeutralMap Neutral { get; init; }
    /// <see cref="NeutralMap.Average"/>: the flat value (RGBA as stored, linear data).
    public (byte R, byte G, byte B, byte A)? Flat { get; init; }
    /// <see cref="SlotSource.Shading"/>: the picture (linear data).
    public RgbaImage? Picture { get; init; }
    public LightRamp? Ramp { get; init; }
    /// The texture name written into the material (set by <see cref="TextureNaming"/> when the build runs).
    public string? TextureName { get; set; }
    public override string ToString() => $"{Sampler}={Source}{(GameTexture != null ? ":" + GameTexture : Source == SlotSource.Neutral ? ":" + Neutral + (Flat is { } f ? $"({f.R},{f.G},{f.B},{f.A})" : "") : "")}{(TextureName != null ? "→" + TextureName : "")}";
}

/// Everything decided about one material of the import, once, in one place. The preview and the build only read it.
public sealed class ResolvedMaterial
{
    /// The file's material name (user-facing).
    public required string Name { get; init; }
    /// Index of the file's material (SourceModel / FittedModel.Materials).
    public int FileMaterial { get; init; }
    /// The target character's game material this part uses for its shader and render settings.
    public required string Borrowed { get; init; }
    public string BorrowedWhy { get; init; } = "";
    /// The final base colour image (always present).
    public required RgbaImage BaseColour { get; set; }
    /// Set when <see cref="BaseColour"/> is exactly this game texture: it's copied as is (or referenced) rather than re-encoded.
    public string? BaseColourGameTexture { get; init; }
    public BaseColourSource BaseFrom { get; init; }
    public string BaseNote { get; init; } = "";
    public Transparency Transparency { get; init; }
    public float Cutoff { get; init; } = 0.5f;
    /// Hair of soft layers with a cut of its own (<see cref="StrandCut"/>).
    public bool Strands { get; init; }
    public string TransparencyFrom { get; init; } = "";
    /// The made-from character's matching material, and how it matched ("same name", "role: skin").
    public string? MadeFromMaterial { get; init; }
    public string MatchedBy { get; init; } = "";
    /// The made-from character's pictures don't fit this part's layout (<see cref="MadeFromLayout"/>): it was decided without her.
    public bool OwnLayout { get; init; }
    /// Every texture slot of the borrowed material, in its order.
    public List<SlotPlan> Slots { get; } = [];
    /// Shader parameter values to write (from the made-from material): name → raw bytes.
    public Dictionary<string, byte[]> Params { get; } = new(StringComparer.Ordinal);
    /// Same-character edit with nothing to change: the parts use the game material as it is.
    public bool UseGameMaterial { get; init; }
    /// Same-character edit: flat detail maps instead of the game's (the part was re-UV'd).
    public bool FlatDetail { get; init; }
    /// Names of the parts using this material.
    public List<string> Parts { get; } = [];
    /// The copy draws both sides of its parts, though the borrowed material draws only the front (<see cref="Mesh.OpenSurfaces"/>).
    public bool BothSides { get; set; }
    /// False when the borrowed material has no base colour slot (an eye's cornea): the image isn't written or shown.
    public bool ShowsBaseColour { get; set; } = true;
    /// The colour the borrowed shader takes from a parameter instead of a texture (after the made-from's parameters), or null.
    public System.Numerics.Vector3? ConstantColour { get; set; }
    /// The hair or skin shading colours (LUT, transmission, scatter) were matched to this part's own colour: which game
    /// material they come from (see <see cref="ShadingMatch"/>), else null.
    public string? ShadingFrom { get; set; }
    /// The file's glow image (sRGB) going into the borrowed material's emission colour slot, or null.
    public RgbaImage? Emissive { get; set; }
    /// The file's normal map as the game reads it (<see cref="NormalDirection"/>), or null.
    public RgbaImage? Normal { get; set; }
    /// What of the file's shading pictures is used, in words; null: nothing.
    public string? ShadingPictures { get; set; }
    /// The file keeps the holes of this material's colours in a picture of their own (<see cref="OpacityPictures"/>).
    public bool HolesApart { get; set; }
    public bool IsGreyFallback => BaseFrom == BaseColourSource.Grey;
}

/// The resolver's result for one import.
public sealed class MaterialPlan
{
    public List<ResolvedMaterial> Materials { get; } = [];
    /// Per fitted part (FittedModel.Meshes order): index into <see cref="Materials"/>.
    public int[] PartMaterial { get; init; } = [];
    /// The target's game materials by name: a part is drawn with the render settings of the one it borrows.
    public Dictionary<string, GameMaterial> Games { get; } = new(StringComparer.Ordinal);
    /// Same-character edits only: per part name, whether it uses flat detail maps (the switch's state) and whether it
    /// was found re-UV'd (the switch's default).
    public Dictionary<string, (bool Flat, bool ReUv)> DetailSwitches { get; } = new(StringComparer.Ordinal);
    public bool SameCharacter { get; init; }
    public string? MadeFrom { get; init; }
    /// Whether the model has its own pictures instead of the made-from character's: everywhere, on some parts (null), nowhere.
    public bool? OwnPictures => !Materials.Any(m => m.OwnLayout) ? false : Materials.Any(m => m.MadeFromMaterial != null) ? null : true;
    /// The file's pictures say it is from a cel-shaded game (<see cref="FileShading.IsCelShaded"/>), and whether its shadows are made hard.
    public bool CelShaded { get; init; }
    public bool HardShadows { get; init; }
    public List<string> Warnings { get; } = [];
    /// Which of the file's shading pictures went where, and which didn't: for the build's log.
    public List<string> Notes { get; } = [];

    public ResolvedMaterial For(int part) => Materials[PartMaterial[part]];

    /// One line per part for the import screen's Materials list.
    public IEnumerable<string> Lines(IReadOnlyList<MeshData> parts)
    {
        for (int i = 0; i < parts.Count && i < PartMaterial.Length; i++)
        {
            var r = For(i);
            string baseFrom = r.BaseFrom switch
            {
                BaseColourSource.FileImage => "the file's image" + (r.BaseNote.Length > 0 ? $" ({r.BaseNote})" : ""),
                BaseColourSource.MadeFrom => $"made-from {r.MadeFromMaterial}" + (r.BaseNote.Length > 0 ? $" ({r.BaseNote})" : ""),
                BaseColourSource.MadeFromColour => r.OwnLayout ? $"the mean of {MadeFrom ?? "the made-from character"}'s" : $"made-from {r.MadeFromMaterial}'s colour",
                BaseColourSource.FileColour => "the file's colour",
                BaseColourSource.Game => "the game's own",
                _ => "⚠ grey (no usable image)",
            };
            string tr = r.Transparency switch { Transparency.CutOut => $"cut-out {r.Cutoff:0.##}", Transparency.SeeThrough => "see-through", _ => "solid" };
            string detail = r.UseGameMaterial ? "game material unchanged"
                : r.Normal != null ? "the file's normal map"
                : r.FlatDetail ? (DetailSwitches.TryGetValue(parts[i].Name, out var sw) && sw.ReUv ? "flat detail maps (UVs differ from the game's)" : "flat detail maps")
                : r.Slots.Any(s => s.Source == SlotSource.MadeFrom) ? "made-from detail maps"
                : r.Slots.Any(s => s.Source == SlotSource.Keep && s.Sampler != "_a0") && SameCharacter ? "game detail maps" : "flat detail maps";
            yield return $"{parts[i].Name}: base colour from {baseFrom}; borrows {r.Borrowed}; {tr} ({r.TransparencyFrom}); {detail}{(r.ShadingFrom != null ? $"; shading colours like {r.ShadingFrom}" : "")}{(r.Slots.FirstOrDefault(s => s.Source == SlotSource.Ramp) is { } own ? own.Ramp!.IsStepped ? "; hard shadows" : "; light and shade without the game's tint" : "")}{(r.Emissive != null ? "; its glow goes into the material's emission slot" : "")}{(r.ShadingPictures != null ? "; " + r.ShadingPictures : "")}";
        }
    }
}
