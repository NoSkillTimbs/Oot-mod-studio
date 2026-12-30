namespace OotModStudio.Import.Materials;

/// One texture the build writes: a game texture copied as is under another name (<see cref="CopyOf"/>), else a new
/// image (encoded BC7), else a flat neutral map.
/// <param name="Alpha">the transparency of the material that draws <see cref="Image"/> (null: not known; the colour
/// pipeline then treats any alpha as see-through). A cut-out keeps its coverage at <see cref="Cutoff"/> on every mip.</param>
public sealed record TextureWrite(string Name, RgbaImage? Image, string? CopyOf, NeutralMap? Neutral, bool Srgb, (byte R, byte G, byte B, byte A)? Flat = null,
                                  Preview.Transparency? Alpha = null, float Cutoff = 0.5f, LightRamp? Ramp = null);

/// Gives every texture of a <see cref="MaterialPlan"/> the name it goes under (Q9), when the build runs (the names
/// depend on which game parts the build keeps). Identical content shares one name.
///
/// The game loads a texture by the name its material lists (each texture is its own Tex/&lt;name&gt;.bntx.zs, and the
/// installed size table covers new files): the reference mods ship names no game model uses (one reference mod's
/// Mt_Cloth_Npc_Hylia_WN_Malon_Adult_Goron_Alb, another's six tunic textures), and the swap's tunic textures
/// depend on it too (IMP-C1). So the target's own names that no other model uses go out first, by importance (base
/// colours, then the neutral maps the plan needs, then the made-from character's AO, normal and other maps, then the
/// averaged masks), and what is left goes under new names (Mt_Imp{n}_&lt;model&gt;…). Nothing falls back to a flat map
/// for lack of a name: that brought back the flat black mask and mid-grey roughness the colour fix removed (IMP-C2).
public static class TextureNaming
{
    /// Sets <see cref="SlotPlan.TextureName"/> on every slot of every material that is written (not
    /// <see cref="ResolvedMaterial.UseGameMaterial"/>) and returns the textures to write.
    /// <param name="targetRefs">every texture name the target's own materials reference: those load for this character,
    /// so a made-from texture of the same name is referenced as it is</param>
    /// <param name="notes">gets one line when textures went under new names (information, not a problem)</param>
    /// <param name="existingNeutral">a shared game texture the target already references that is exactly this flat map
    /// (e.g. the common flat eye normal), used instead of writing one; null = none</param>
    public static List<TextureWrite> Assign(MaterialPlan plan, IReadOnlyList<GameMaterial> target, TextureNamePool pool, ISet<string> targetRefs, List<string> notes,
                                            Func<NeutralMap, string?>? existingNeutral = null)
    {
        var writes = new List<TextureWrite>();
        var byKey = new Dictionary<string, string>(StringComparer.Ordinal);
        var written = plan.Materials.Where(m => !m.UseGameMaterial).ToList();

        // names referenced as they are must never be handed out for something else
        var direct = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in written)
            foreach (var s in r.Slots)
            {
                if (s.Source == SlotSource.Keep && s.GameTexture != null) direct.Add(s.GameTexture);
                if (s.Source == SlotSource.MadeFrom && s.GameTexture != null && targetRefs.Contains(s.GameTexture)) direct.Add(s.GameTexture);
                if (s.Source == SlotSource.BaseColour && r.BaseColourGameTexture is { } bg && targetRefs.Contains(bg)) direct.Add(bg);
            }
        var neutralName = new Dictionary<NeutralMap, string>();
        foreach (NeutralMap n in Enum.GetValues<NeutralMap>()) if (existingNeutral?.Invoke(n) is { } en) { neutralName[n] = en; direct.Add(en); }
        pool.Reserve(direct);

        var borrowedOf = written.ToDictionary(r => r, r => target.First(t => t.Name == r.Borrowed));
        string? Own(ResolvedMaterial r, SlotPlan s) => borrowedOf[r].Texture(s.Sampler);

        // 1) base colour textures
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.BaseColour))
            {
                if (r.BaseColourGameTexture is { } bg && direct.Contains(bg)) { s.TextureName = bg; continue; }
                s.TextureName = Name(r.BaseColourGameTexture != null ? "game:" + r.BaseColourGameTexture : "img:" + r.BaseColour.Hash + (r.Strands ? FormattableString.Invariant($"@{r.Cutoff:0.##}") : ""), Own(r, s), "_Alb",
                    // the image too: written if the game texture can't be copied; with its material's alpha rule (a
                    // cut-out keeps its coverage on every mip; the first material to use an image decides, but layered hair with a cut of its own goes apart from the brows on its sheet)
                    n => new TextureWrite(n, r.BaseColour, r.BaseColourGameTexture, null, true, Alpha: r.Transparency, Cutoff: r.Cutoff));
            }

        // 1b) glow images (the file's emissive, sRGB like the game's *_Emc)
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.Emissive && r.Emissive != null))
                s.TextureName = Name("emc:" + r.Emissive!.Hash, Own(r, s), "_Emc", n => new TextureWrite(n, r.Emissive, null, null, true, Alpha: Preview.Transparency.Solid));

        // 1c) the file's own normal maps
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.Normal && r.Normal != null))
                s.TextureName = Name("nrm:" + r.Normal!.Hash, Own(r, s), "_Nrm", n => new TextureWrite(n, r.Normal, null, null, false, Alpha: Preview.Transparency.Solid));

        // 1d) its folds and roughness
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.Shading && s.Picture != null))
                s.TextureName = Name("shd:" + s.Picture!.Hash, Own(r, s), Suffix(s.Sampler, Own(r, s)), n => new TextureWrite(n, s.Picture, null, null, false, Alpha: Preview.Transparency.Solid));

        // 1e) colour ramps, under a name of the model's and of what is in it: two mods never take each other's
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.Ramp && s.Ramp != null))
            {
                s.TextureName = $"Mt_Ramp{s.Ramp!.Hash}_{pool.Model}{Suffix(s.Sampler, Own(r, s))}";
                if (writes.All(w => w.Name != s.TextureName)) writes.Add(new TextureWrite(s.TextureName, null, null, null, false, Ramp: s.Ramp));
            }

        // 2) neutral maps, then the made-from maps, most important first
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.Neutral && s.Neutral != NeutralMap.Average))
                s.TextureName = NeutralName(r, s, s.Neutral);
        foreach (var (r, s) in written.SelectMany(r => r.Slots.Where(s => s.Source == SlotSource.MadeFrom && !direct.Contains(s.GameTexture!)).Select(s => (r, s)))
                                      .OrderByDescending(c => Priority(c.s.Sampler)))
            s.TextureName = Name("game:" + s.GameTexture, Own(r, s), Suffix(s.Sampler, s.GameTexture), n => new TextureWrite(n, null, s.GameTexture, null, false));

        // 3) averaged maps (a mask's or roughness's usual level, flat)
        foreach (var r in written)
            foreach (var s in r.Slots.Where(s => s.Source == SlotSource.Neutral && s.Neutral == NeutralMap.Average))
                s.TextureName = Name($"neutral:Average:{s.Flat}", Own(r, s), Suffix(s.Sampler, Own(r, s)), n => new TextureWrite(n, null, null, NeutralMap.Average, false, s.Flat));
        foreach (var r in written)
            foreach (var s in r.Slots)
                if (s.Source == SlotSource.Keep) s.TextureName = s.GameTexture;
                else if (s.Source == SlotSource.MadeFrom && direct.Contains(s.GameTexture!)) s.TextureName = s.GameTexture;

        if (pool.Fresh > 0)
            notes.Add($"{pool.Fresh} texture(s) went under new names (the character has too few of its own that no other model uses); " +
                      "the game loads them by the name the model gives, and the mod ships each one.");
        return writes;

        string NeutralName(ResolvedMaterial r, SlotPlan s, NeutralMap kind) => neutralName.TryGetValue(kind, out var en) ? en
            : Name("neutral:" + kind, Own(r, s), Suffix(s.Sampler, Own(r, s)), n => new TextureWrite(n, null, null, kind, false));

        string Name(string key, string? preferred, string suffix, Func<string, TextureWrite> make)
        {
            if (byKey.TryGetValue(key, out var n)) return n;
            n = pool.Take(preferred, suffix);
            byKey[key] = n;
            writes.Add(make(n));
            return n;
        }
    }

    /// Which made-from map gets the target's own names first (the rest get new ones): ambient occlusion, then normal
    /// maps, then the rest.
    /// AO first: its flat stand-in is white (no shadow anywhere), so a skin, face or hair without its AO lights up
    /// in daylight (Malon as Young Link looked too bright with three AO maps dropped), while a flat normal only loses
    /// small bumps.
    static int Priority(string sampler)
    {
        string s = sampler.TrimStart('_');
        return s.StartsWith("ao") ? 3 : s.StartsWith("n") ? 2 : 1;
    }

    /// The name suffix kind of a slot (_Alb, _Nrm, _AO, …), from the texture it replaces when known.
    static string Suffix(string sampler, string? like)
    {
        if (like != null && like.LastIndexOf('_') is int u and > 0) return like[u..];
        string s = sampler.TrimStart('_');
        return s.StartsWith("ao") ? "_AO" : s.StartsWith("n") ? "_Nrm" : s.StartsWith("rgh") ? "_Rgh" : s.StartsWith("mt") ? "_Mtl" : s.StartsWith("th") ? "_Thc" : s.StartsWith("gn") ? "_Gn" : "_Tex";
    }
}
