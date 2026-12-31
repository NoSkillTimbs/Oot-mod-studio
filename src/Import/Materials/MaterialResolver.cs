using System.Numerics;
using OotModStudio.Import.Mesh;
using OotModStudio.Preview;

namespace OotModStudio.Import.Materials;

/// What the resolver works from: the file's materials and parts, the target character's game materials (to borrow),
/// the made-from character's (null = made from scratch), and ways to see game textures.
public sealed class ResolveInput
{
    public required IReadOnlyList<SourceMaterial> Materials { get; init; }
    public required IReadOnlyList<MeshData> Parts { get; init; }
    public required IReadOnlyList<GameMaterial> Target { get; init; }
    /// The made-from character's materials; null = "Nothing (made from scratch)".
    public IReadOnlyList<GameMaterial>? MadeFrom { get; init; }
    public string? MadeFromName { get; init; }
    /// The parts laid out differently from the made-from character's (<see cref="MadeFromLayout"/>): her pictures would land
    /// in the wrong places on them.
    public IReadOnlySet<string> OwnLayout { get; init; } = new HashSet<string>();
    /// Made-from character == target character (an edit of Malon onto Malon).
    public bool SameCharacter { get; init; }
    /// Decoded game texture by name, or null when the game doesn't have it.
    public Func<string, RgbaImage?> GameImage { get; init; } = _ => null;
    /// True when the game ships a texture of that name.
    public Func<string, bool> GameHas { get; init; } = _ => false;
    /// Shared engine textures (LUTs, tiled detail normals) that belong to no character.
    public Func<string, bool> IsCommon { get; init; } = t => t.Contains("CmnTex", StringComparison.Ordinal);
    /// The target's game parts with their material names (same-character edits: to tell re-UV'd parts).
    public IReadOnlyList<(string Material, MeshData Mesh)> GameParts { get; init; } = [];
    /// Same-character edits: the user's "flat detail maps" switch per part name (missing = the default: on when re-UV'd).
    public IReadOnlyDictionary<string, bool>? FlatDetail { get; init; }
    /// The user's choices for single parts (material, transparency, cut-off).
    public IReadOnlyDictionary<string, Mesh.PartFix>? PartFixes { get; init; }
    /// Parts that bend once they are built, though the fit left them on one bone: a tail's joints get their bones back only
    /// when its movement is set up.
    public IReadOnlySet<string>? Bending { get; init; }
    /// The file's shading pictures per material (<see cref="FileShading.Read"/>); null: none, or the user doesn't want them.
    public IReadOnlyList<FileShading?>? Shading { get; init; }
    /// The target's bones that are its head or hang from it; null: not known.
    public bool[]? OnHead { get; init; }
    /// Light turns to shade at a hard edge (<see cref="LightRamp.Stepped"/>), as in the cel-shaded game the file is from.
    public bool HardShadows { get; init; }
    public bool CelShaded { get; init; }
    /// Image file reader (tests can replace it).
    public Func<string, (RgbaImage? Image, string? Error)> LoadFile { get; init; } = f => (ImageFiles.Load(f, out var e), e);
}

/// The material resolver: decides, once and in one place, every part's borrowed material, base colour image,
/// transparency, detail maps and colour parameters. ImportPipeline runs it after the source is read and the
/// made-from character is known; FittedPreview and BfresBuilder only consume its <see cref="MaterialPlan"/>.
///
/// Rules (the settled design):
///   base colour  — the file's image (Base Color tints it, in linear space) → the made-from character's same-named
///                  base colour texture (tinted likewise) → the file's colour as a solid image → grey + warning.
///                  Never the target's texture.
///   transparency — the file's own setting (glTF alphaMode/alphaCutoff, FBX opacity; a game source's render state)
///                  → the made-from material → opaque for a glTF that names none (its format's rule) → a guess (cut-out
///                  when the image has transparent texels and that doesn't hide most of a skin).
///   borrowed     — a target material with the same transparency: same name, else the same role (skin, hair,
///                  cloth, eye, …), else a generic one; never a constant-colour shader.
///   detail maps  — each slot of the borrowed material: the made-from matching material's texture (same name, else
///                  same role), else a flat neutral map (masks and roughness: the borrowed map's average, never black);
///                  shared engine textures stay. Never the target's own maps.
///   parameters   — colour parameters (ns_param_color*) from the made-from material.
///   shading      — hair and skin shaders' colour LUT and transmission/scatter colours the made-from material doesn't
///                  give: from the game material whose base colour is nearest the part's (ShadingMatch), not Link's.
///                  On an import's own colours without their tint, but for real skin (OwnRamps).
///   own layout   — a part that isn't laid out as the made-from character's (another model that borrows from her): all of
///                  the above as with "Nothing". Her pictures, their transforms, cut-off and colours fit her UVs only. A
///                  part with no picture or colour of its own gets the mean of hers.
///   same character — each matching game material stays untouched unless the file's image differs or the part was
///                  re-UV'd (then flat detail maps, switchable).
public static class MaterialResolver
{
    public const double SameImageThreshold = 6;   // mean abs difference (0..255) below which two images are "the same picture"

    public static MaterialPlan Resolve(ResolveInput input)
    {
        var warnings = new List<string>(); var notes = new List<string>();
        // ---- the file's images, read once
        var fileImages = new RgbaImage?[input.Materials.Count]; var holes = new OpacityPictures.Use?[input.Materials.Count];
        for (int i = 0; i < input.Materials.Count; i++)
        {
            var sm = input.Materials[i];
            if (sm.GameTexture != null) fileImages[i] = input.GameImage(sm.GameTexture);
            else if (sm.EmbeddedAlbedo is { } e) fileImages[i] = new RgbaImage(e.W, e.H, e.Rgba);
            else if (sm.AlbedoFile != null)
            {
                var (img, err) = input.LoadFile(sm.AlbedoFile);
                fileImages[i] = img;
                if (img == null) warnings.Add($"{sm.Name}: couldn't read its image {Path.GetFileName(sm.AlbedoFile)} ({err}); it uses the next base colour in line instead.");
                else if (sm.OpacityFile != null) { (fileImages[i], holes[i], var not) = OpacityPictures.Apply(img, sm.OpacityFile, input.LoadFile(sm.OpacityFile).Image, [.. input.Parts.Where(p => p.Material == i)]); if (not != null) notes.Add($"{sm.Name}: {not}"); }
            }
        }

        // the file's normal maps, as the game reads them (all together: the model's other maps tell for one that says little)
        var normals = NormalDirection.ForGame([.. input.Materials.Select(m => m.EmbeddedNormal is { } n ? new RgbaImage(n.W, n.H, n.Rgba) : m.NormalFile != null ? input.LoadFile(m.NormalFile).Image is { } f ? Write.ColourPipeline.FitGame(f, Write.TextureUse.Normal, Write.AlphaUse.Data, Write.ColourPipeline.MaxNormalTexels) : null : null)]);

        // ---- per part: its material, and (same character) its detail-map switch
        var keyOf = new (int Mat, bool Flat, Mesh.PartFix? Fix, bool Own)[input.Parts.Count];
        var switches = new Dictionary<string, (bool, bool)>(StringComparer.Ordinal);
        for (int p = 0; p < input.Parts.Count; p++)
        {
            var part = input.Parts[p];
            int mi = Math.Clamp(part.Material, 0, Math.Max(0, input.Materials.Count - 1));
            bool flat = false, own = OwnLayout(input, part, mi, fileImages);
            if (!own && input.SameCharacter && input.MadeFrom != null && input.Materials.Count > 0)
            {
                var (m, _) = MatchMadeFrom(input.Materials[mi].Name, [part.Name], input.MadeFrom, null);
                bool reUv = m == null || IsReUvd(part, input.GameParts.Where(g => g.Material == m.Name).Select(g => g.Mesh).ToList());
                flat = input.FlatDetail != null && input.FlatDetail.TryGetValue(part.Name, out var user) ? user : reUv;
                switches[part.Name] = (flat, reUv);
            }
            // parts with different choices are different materials (the surface is the mesh's, not the material's)
            var fix = input.PartFixes?.GetValueOrDefault(part.Name) is { } f && f with { Surface = Mesh.SurfaceMode.AsFile } is { IsAutomatic: false } look ? look : null;
            keyOf[p] = (mi, flat, fix, own);
        }

        var plan = new MaterialPlan { PartMaterial = new int[input.Parts.Count], SameCharacter = input.SameCharacter, MadeFrom = input.MadeFromName, CelShaded = input.CelShaded, HardShadows = input.HardShadows }; plan.Notes.AddRange(notes);
        foreach (var kv in switches) plan.DetailSwitches[kv.Key] = kv.Value;
        foreach (var t in input.Target) plan.Games[t.Name] = t;
        var index = new Dictionary<(int, bool, Mesh.PartFix?, bool), int>();
        if (input.Materials.Count == 0) return plan;
        for (int p = 0; p < input.Parts.Count; p++)
        {
            if (!index.TryGetValue(keyOf[p], out int at))
            {
                var parts = Enumerable.Range(0, input.Parts.Count).Where(q => keyOf[q] == keyOf[p]).Select(q => input.Parts[q].Name).ToList();
                var r = ResolveOne(input, keyOf[p].Mat, keyOf[p].Flat, keyOf[p].Fix, keyOf[p].Own, parts, fileImages[keyOf[p].Mat], holes[keyOf[p].Mat], () => SolidBut(input, fileImages, keyOf[p].Mat), warnings);
                // what the viewer will show of the borrowed shader: its base colour slot, or the constant it uses
                var bm = input.Target.First(t => t.Name == r.Borrowed);
                r.ShowsBaseColour = bm.AlbedoSampler != null && bm.ConstantAlbedo == null;
                if (bm.ConstantAlbedo is { } bc)
                    r.ConstantColour = bm.AlbedoParam != null && r.Params.TryGetValue(bm.AlbedoParam, out var pv) && pv.Length >= 12
                        ? new Vector3(BitConverter.ToSingle(pv, 0), BitConverter.ToSingle(pv, 4), BitConverter.ToSingle(pv, 8)) : bc;
                r.HolesApart = holes[keyOf[p].Mat] != null;
                CarryNormal(r, normals[keyOf[p].Mat]);
                // (an edit of the same character keeps the game's maps)
                if ((!input.SameCharacter || keyOf[p].Own) && input.Shading?[keyOf[p].Mat] is { } shading) CarryShading(r, shading, bm, plan.Notes);
                r.Parts.AddRange(parts);
                at = plan.Materials.Count;
                plan.Materials.Add(r);
                index[keyOf[p]] = at;
            }
            plan.PartMaterial[p] = at;
        }
        OwnRamps(plan, input);
        // materials no part uses still resolve (nothing reads them, but the list stays complete for the UI)
        plan.Warnings.AddRange(warnings.Distinct());
        // the preview shows the picture as it is there
        if (plan.Materials.Where(r => r.MadeFromMaterial == null && r.Transparency == Transparency.CutOut && r.BaseFrom != BaseColourSource.Game && plan.Games.GetValueOrDefault(r.Borrowed)?.PlainColour == false).ToList() is { Count: > 0 } reckoned)
            plan.Notes.Add($"{string.Join(", ", reckoned.SelectMany(r => r.Parts))}: on {string.Join(", ", reckoned.Select(r => r.Borrowed).Distinct())}, which the game darkens: a light picture is darker in game than in the preview");
        var apart = plan.Materials.Where(r => r.OwnLayout).ToList(); string who = input.MadeFromName ?? "the made-from character";
        if (apart.Count > 0) plan.Notes.Add($"borrowing from {who}: its cloth and voice; its pictures not on {(plan.OwnPictures == true ? "any part, the model has its own" : string.Join(", ", apart.SelectMany(r => r.Parts)) + ", laid out in their own way")}");
        if (apart.Where(r => r.BaseFrom == BaseColourSource.MadeFromColour).SelectMany(r => r.Parts).ToList() is { Count: > 0 } bare)
            plan.Notes.Add($"no picture of their own, so the mean colour of {who}'s: {string.Join(", ", bare)}");
        return plan;
    }

    /// The part goes its own way: not laid out as hers, and not painted with her picture either. An edit of the same
    /// character with her material's own name stays one: it has its switch for the detail maps.
    static bool OwnLayout(ResolveInput input, MeshData part, int mi, RgbaImage?[] images)
    {
        if (input.MadeFrom == null || input.Materials.Count == 0 || !input.OwnLayout.Contains(part.Name)) return false;
        var sm = input.Materials[mi]; var (made, how) = MatchMadeFrom(sm.Name, [part.Name], input.MadeFrom, sm.FileTransparency);
        if (made == null) return false;   // nothing of hers is used anyway
        if (input.SameCharacter && (how == "same name" || input.FlatDetail?.ContainsKey(part.Name) == true)) return false;
        if (ExportedEyes.Unchanged(sm, images[mi], made, input.GameImage, out _)) return false;
        return images[mi] is not { } own || made.Albedo is not { } a || made.ConstantAlbedo != null || input.GameImage(a) is not { } hers || ColourMath.Difference(own, hers) >= SameImageThreshold;
    }

    /// The parts of the other materials that nothing shows through.
    static List<MeshData> SolidBut(ResolveInput input, RgbaImage?[] images, int mi)
    {
        var solid = input.Materials.Select((m, i) => i != mi && m.OpacityFile == null && (m.FileTransparency == Transparency.Solid || m.FileTransparency == null && (images[i] == null || !images[i]!.HasTransparency()))).ToArray();
        return [.. input.Parts.Where(p => p.Material >= 0 && p.Material < solid.Length && solid[p.Material])];
    }

    static ResolvedMaterial ResolveOne(ResolveInput input, int mi, bool flat, Mesh.PartFix? fix, bool ownLayout, List<string> partNames, RgbaImage? fileImage, OpacityPictures.Use? holes, Func<IReadOnlyList<MeshData>> solid, List<string> warnings)
    {
        var sm = input.Materials[mi];
        var (made, matchedBy) = input.MadeFrom != null ? MatchMadeFrom(sm.Name, partNames, input.MadeFrom, sm.FileTransparency) : (null, "");
        // laid out its own way: nothing of hers but a colour for a part that has none. Its name says the kind of surface as well
        // as hers does, and by hers a tunic on a part named "Body" would count as skin
        var lent = ownLayout ? made : null; if (ownLayout) (made, matchedBy) = (null, "");
        // eyes as this app exported them, not painted on since: the game's own (ExportedEyes)
        if (made != null && ExportedEyes.Unchanged(sm, fileImage, made, input.GameImage, out var own)) { fileImage = own; sm = ExportedEyes.AsGame(sm); }
        Vector4? tint = ColourMath.IsUnset(sm.BaseColor) ? null : sm.BaseColor;
        string tintNote = tint is { } tn ? $"tinted ({tn.X:0.##}, {tn.Y:0.##}, {tn.Z:0.##})" : "";

        // ---- base colour (Q2 / Q5)
        RgbaImage baseImg; string? baseGame = null; BaseColourSource from; string note = "";
        RgbaImage? madeImg = made?.Albedo is { } ma && made.ConstantAlbedo == null ? input.GameImage(ma) : null;
        if (fileImage != null)
        {
            baseImg = tint is { } t ? ColourMath.Tint(fileImage, t) : fileImage; from = BaseColourSource.FileImage; note = tintNote;
            if (tint == null && sm.GameTexture != null) baseGame = sm.GameTexture;   // a game model's own texture: copied as it is
            // the file's image is the made-from character's texture (exported from the game): copy that as it is, which
            // keeps its quality and, when the target uses the same texture (common eyes, teeth), costs no texture name
            else if (tint == null && madeImg != null && ColourMath.Difference(fileImage, madeImg) < SameImageThreshold) { baseGame = made!.Albedo; baseImg = madeImg; }
        }
        else if (made?.ConstantAlbedo is { } ca) { baseImg = ColourMath.Solid(tint is { } t ? ca * new Vector3(t.X, t.Y, t.Z) : ca); from = BaseColourSource.MadeFromColour; }
        else if (madeImg != null) { baseImg = tint is { } t ? ColourMath.Tint(madeImg, t) : madeImg; baseGame = tint == null ? made!.Albedo : null; from = BaseColourSource.MadeFrom; note = tintNote; }
        else if (made != null && made.Albedo != null && made.ParamColor0 is { } pc)   // referenced but never shipped (Young Link's hair)
        { baseImg = ColourMath.Solid(pc); from = BaseColourSource.MadeFromColour; }
        else if (tint == null && MeanOf(lent, input) is { } mean) { baseImg = ColourMath.Solid(mean); from = BaseColourSource.MadeFromColour; }
        else if (tint is { } t2) { baseImg = ColourMath.Solid(t2); from = BaseColourSource.FileColour; }
        // Blender's untouched 0.8 grey with nothing else to go by: that light grey is the part's colour (COL-TINT)
        else if (ColourMath.IsDefaultGrey(sm.BaseColor)) { baseImg = ColourMath.Solid(sm.BaseColor); from = BaseColourSource.FileColour; note = "Blender's default grey"; }
        else
        {
            baseImg = RgbaImage.Solid(128, 128, 128); from = BaseColourSource.Grey;
            warnings.Add($"{string.Join(", ", partNames.Take(3))}{(partNames.Count > 3 ? "…" : "")}: material {sm.Name} has no usable image or colour{(input.MadeFrom != null ? $" and {input.MadeFromName ?? "the made-from character"} has no material like it" : "")}; it's grey.");
        }

        // ---- transparency (Q6)
        Transparency tr; float cutoff = 0.5f; string trFrom;
        // its own picture of holes says it best, over a picture of the game's or a converter's setting
        if (holes is { } h && from == BaseColourSource.FileImage && baseGame == null)
        {
            (tr, trFrom) = h.Seen ? (Transparency.CutOut, $"the file's {h.File}") : (Transparency.Solid, $"the file's {h.File}: no holes where the model shows it");
            if (h.Seen) cutoff = OpacityPictures.Cut;
        }
        else if (sm.FileTransparency is { } ft)
        {
            tr = ft; cutoff = sm.FileCutoff ?? 0.5f; trFrom = "the file";
            // the file's own image with soft alpha: a cut-off that keeps the area it shows in Blender
            if (tr == Transparency.CutOut && fileImage != null && from == BaseColourSource.FileImage)
            {
                // a copy of the made-from character's cut-out (same layout): the cut-off that matches her strands;
                // otherwise one that keeps the image's own soft coverage
                var match = madeImg != null && made?.Transparency == Transparency.CutOut ? baseImg.MatchingCutoff(madeImg, made.Cutoff) : (Cutoff: 0f, Overlap: 0f);
                float cov = baseImg.CoverageCutoff();
                if (match.Overlap >= 0.6f && Math.Abs(match.Cutoff - cutoff) > 0.02f) { cutoff = match.Cutoff; trFrom = $"the file; {match.Cutoff:0.##} matches {made!.Name}'s strands ({match.Overlap:P0} overlap)"; }
                else if (cov < cutoff - 0.02f) { cutoff = cov; trFrom = $"the file; lowered to {cov:0.##} so its soft edges keep their coverage"; }
            }
        }
        else if (made != null) { tr = made.Transparency; cutoff = made.Cutoff; trFrom = $"made-from {made.Name}"; }
        else (tr, trFrom) = Guess(input, sm, baseImg, partNames, warnings);

        // hair of many soft cards needs a lower cut, or the skin shows through; not where the file or the game says one
        // (blended layers of it come in no order in the game: a file that says "see-through" gets the cut as well)
        bool strands = false;
        if (tr != Transparency.Solid && from == BaseColourSource.FileImage && baseGame == null && sm.GameTexture == null && (holes != null || made == null && (sm.FileTransparency == null || sm.CutoffLeftOpen || tr == Transparency.SeeThrough))
            && StrandCut.For(baseImg, [.. input.Parts.Where(p => p.Material == mi)], solid) is { } fuller && fuller < cutoff - 0.06f) { tr = Transparency.CutOut; cutoff = fuller; strands = true; trFrom += "; cut lower, for its soft strands cover the head only together"; }

        if (fix?.Transparency is { } chosen) { tr = chosen; trFrom = "your choice"; }
        if (fix?.Cutoff is { } at) { cutoff = at; trFrom = "your choice"; strands = false; }

        // ---- borrowed material
        var meshes = input.Parts.Where(p => partNames.Contains(p.Name)).ToList();
        bool onOneBone = meshes.Count > 0 && meshes.All(m => HangsOnOneBone(m) && input.Bending?.Contains(m.Name) != true);
        // two eyeballs on two eye bones: the game's own one-bone material of this name is right for them, no other one is
        bool ownStands = meshes.Count > 0 && meshes.All(m => StandsOnItsOwn(m, sm.Name, input.Target) && input.Bending?.Contains(m.Name) != true);
        var (borrowed, why) = PickBorrowed(input.Target, tr, sm.Name, made?.Name, partNames, ShadingMatch.MeanLinear(baseImg), onOneBone, ownStands, sm.Clothes, made == null && IsBareHead(input, mi, baseImg), made == null && tr == Transparency.CutOut && IsHeadHair(input, sm, partNames, strands));
        // only the skin shader takes a ramp; it has no cut-out and no glow
        if (input.HardShadows && made == null && sm.GameTexture == null && tr == Transparency.Solid && !borrowed.Slots.Any(s => s.Sampler.StartsWith("_ec", StringComparison.Ordinal)) && HardMaterial(input.Target) is { } hard) (borrowed, why) = (hard, "hard shadows");
        bool picked = false;
        if (fix?.Material is { } wanted && input.Target.FirstOrDefault(t => t.Name == wanted) is { } choice)
        {
            if (Unsafe(choice, onOneBone || ownStands && SameName(choice.Name, sm.Name), sm.Name, made?.Name, partNames) is { } no) warnings.Add($"{string.Join(", ", partNames.Take(3))}: {wanted} can't be used here ({no}); it borrows {borrowed.Name}.");
            else { borrowed = choice; why = "your choice"; picked = true; }
        }

        // ---- same-character edit (Q4 / Q11): keep the game material unless something actually changed
        if (input.SameCharacter && made != null && (onOneBone || !made.OneBoneOnly || ownStands && SameName(made.Name, sm.Name)))
        {
            var game = input.Target.FirstOrDefault(t => t.Name == made.Name) ?? made;
            var gameImg = game.Albedo is { } ga ? input.GameImage(ga) : null;
            bool imageDiffers = fileImage != null && (gameImg == null || ColourMath.Difference(baseImg, gameImg) > SameImageThreshold);
            bool sameRender = !picked && fix?.Transparency == null && fix?.Cutoff == null && (sm.FileTransparency == null || sm.FileTransparency == game.Transparency);
            if (sameRender) { borrowed = game; why = "the game's own material"; tr = game.Transparency; cutoff = game.Cutoff; trFrom = "the game's material"; }
            if (!imageDiffers && tint == null && !flat && sameRender)
            {
                var keep = new ResolvedMaterial
                {
                    Name = sm.Name, FileMaterial = mi, Borrowed = game.Name, BorrowedWhy = why, BaseColour = gameImg ?? baseImg, BaseColourGameTexture = game.Albedo,
                    BaseFrom = BaseColourSource.Game, Transparency = game.Transparency, Cutoff = game.Cutoff, TransparencyFrom = "the game's material",
                    MadeFromMaterial = made.Name, MatchedBy = matchedBy, UseGameMaterial = true,
                };
                foreach (var (s, t) in game.Slots) keep.Slots.Add(new SlotPlan { Sampler = s, Source = s == game.AlbedoSampler ? SlotSource.BaseColour : SlotSource.Keep, GameTexture = t });
                return keep;
            }
            if (!imageDiffers && fileImage != null) { baseImg = tint is { } t ? ColourMath.Tint(gameImg!, t) : gameImg!; baseGame = tint == null ? game.Albedo : null; from = BaseColourSource.Game; note = tintNote; }
            var edit = new ResolvedMaterial
            {
                Name = sm.Name, FileMaterial = mi, Borrowed = borrowed.Name, BorrowedWhy = why, BaseColour = baseImg, BaseColourGameTexture = baseGame, BaseFrom = from, BaseNote = note,
                Transparency = tr, Cutoff = cutoff, Strands = strands, TransparencyFrom = trFrom, MadeFromMaterial = made.Name, MatchedBy = matchedBy, FlatDetail = flat,
            };
            WriteCutoff(edit, borrowed);
            foreach (var (s, t) in borrowed.Slots)
                edit.Slots.Add(s == borrowed.AlbedoSampler || IsColourSlot(s) ? new SlotPlan { Sampler = s, Source = SlotSource.BaseColour }
                    : !flat && borrowed.Name == game.Name || input.IsCommon(t) || IsThickness(s) && input.GameHas(t) ? new SlotPlan { Sampler = s, Source = SlotSource.Keep, GameTexture = t }
                    : FlatSlot(s, t, input));
            // a painted eyeball is the eye as it should look: the game mustn't turn its colour or lay its own iris on it
            if (from == BaseColourSource.FileImage && baseGame == null && Preview.EyeLayers.Eyeball(borrowed.Name, borrowed.Texture) is { } layers
                && borrowed.ColourParams.TryGetValue(Preview.EyeLayers.LookParam, out var look) && look.Length == 16)
            {
                for (int i = 0; i < edit.Slots.Count; i++)
                    if (borrowed.Texture(edit.Slots[i].Sampler) == layers.Mask)
                        edit.Slots[i] = new SlotPlan { Sampler = edit.Slots[i].Sampler, Source = SlotSource.Neutral, Neutral = NeutralMap.Black };
                edit.Params[Preview.EyeLayers.LookParam] = Preview.EyeLayers.EyeLook.Bytes(Preview.EyeLayers.EyeLook.Plain.Iris);
                if (borrowed.ColourParams.TryGetValue(Preview.EyeLayers.TintParam, out var warm) && warm.Length == 16)
                    edit.Params[Preview.EyeLayers.TintParam] = Preview.EyeLayers.EyeLook.Bytes(System.Numerics.Vector4.One);
            }
            // a new image (Malon's red hair on Young Link): the game's hair/skin colours were tuned to the game's image
            if (from != BaseColourSource.Game) MatchShading(edit, borrowed, null, input);
            CarryGlow(edit, sm, borrowed, input, partNames, warnings);
            return edit;
        }

        // ---- swap / import made from another character, or from scratch (Q3)
        // the game's iris alone, on a model nobody says the origin of: the white around it is the game's as well
        bool irisAlone = made == null && fileImage != null && IsGameIris(fileImage, borrowed, input); if (irisAlone && tint == null) baseGame = borrowed.Albedo;
        var r = new ResolvedMaterial
        {
            Name = sm.Name, FileMaterial = mi, Borrowed = borrowed.Name, BorrowedWhy = why, BaseColour = baseImg, BaseColourGameTexture = baseGame, BaseFrom = from, BaseNote = note,
            Transparency = tr, Cutoff = cutoff, Strands = strands, TransparencyFrom = trFrom, MadeFromMaterial = made?.Name, MatchedBy = matchedBy, OwnLayout = ownLayout,
        };
        if (irisAlone)
        {
            foreach (var (s, t) in borrowed.Slots) r.Slots.Add(new SlotPlan { Sampler = s, Source = s == borrowed.AlbedoSampler ? SlotSource.BaseColour : SlotSource.Keep, GameTexture = t });
            WriteCutoff(r, borrowed); return r;
        }
        foreach (var (s, t) in borrowed.Slots)
        {
            // a second colour slot (the eye's sclera) takes the made-from's own when it has one, else the base colour
            if (s == borrowed.AlbedoSampler || IsColourSlot(s) && !(made?.Texture(s) is { } m2 && input.GameHas(m2))) { r.Slots.Add(new SlotPlan { Sampler = s, Source = SlotSource.BaseColour }); continue; }
            if (made?.Texture(s) is { } mt && input.GameHas(mt)) { r.Slots.Add(new SlotPlan { Sampler = s, Source = SlotSource.MadeFrom, GameTexture = mt }); continue; }
            if (input.IsCommon(t)) { r.Slots.Add(new SlotPlan { Sampler = s, Source = SlotSource.Keep, GameTexture = t }); continue; }
            // a slot the made-from's material doesn't have at all (Link's skin reads its roughness from a _gn0 mask;
            // Malon's skin has none): the target's own map, which the borrowed shader's settings expect. A flat black
            // one there meant roughness 0 - a mirror, which showed as flat sky-blue skin at night
            if (made != null && made.Texture(s) == null && input.GameHas(t)) { r.Slots.Add(new SlotPlan { Sampler = s, Source = SlotSource.Keep, GameTexture = t }); continue; }
            if (IsThickness(s) && input.GameHas(t)) { r.Slots.Add(new SlotPlan { Sampler = s, Source = SlotSource.Keep, GameTexture = t }); continue; }
            r.Slots.Add(FlatSlot(s, t, input));
        }
        if (made != null)
            foreach (var (name, bytes) in made.ColourParams)
                if (borrowed.ColourParams.TryGetValue(name, out var mine) && mine.Length == bytes.Length) r.Params[name] = bytes;
        // hair / skin shading colours the made-from material doesn't give: matched to the part's own colour, not Link's
        MatchShading(r, borrowed, made, input);
        // texture transforms: the made-from material's, else none (scale 1). The borrowed one's are for its own textures:
        // Link's tunic tiles its cloth 7x, which tiled Malon's whole dress texture 7x across her dress
        foreach (var (name, mine) in borrowed.TexSrtParams)
            r.Params[name] = made?.TexSrtParams.TryGetValue(name, out var hers) == true && hers.Length == mine.Length ? hers : IdentitySrt(mine);
        WriteCutoff(r, borrowed);
        CarryGlow(r, sm, borrowed, input, partNames, warnings);
        return r;
    }

    /// The colour of a game material as a whole (linear), or null.
    static Vector3? MeanOf(GameMaterial? m, ResolveInput input) =>
        m?.ConstantAlbedo ?? (m?.Albedo is not { } a ? null : input.GameImage(a) is { } img ? ShadingMatch.MeanLinear(img) : m.ParamColor0);

    /// The picture is the one the borrowed eyeball lays on its white (<see cref="Preview.EyeLayers.Eyeball"/>).
    static bool IsGameIris(RgbaImage file, GameMaterial borrowed, ResolveInput input) =>
        Preview.EyeLayers.Eyeball(borrowed.Name, borrowed.Texture) is { } eye && eye.Iris == borrowed.Albedo && input.GameHas(eye.White) && input.GameHas(eye.Mask)
        && input.GameImage(eye.Iris) is { } iris && ColourMath.Difference(file, iris) < SameImageThreshold;

    /// The transparency of a material whose file says nothing. A picture's alpha isn't always a hole: games keep how the skin
    /// shines or scatters in it, and cut by that a face was gone.
    static (Transparency, string) Guess(ResolveInput input, SourceMaterial sm, RgbaImage img, List<string> partNames, List<string> warnings)
    {
        var role = RoleFor(sm.Name, null, partNames);
        // Japanese for brow and lash; they lie on a part named face
        if (role == Role.Face && (sm.Name.Contains("mayu", StringComparison.OrdinalIgnoreCase) || sm.Name.Contains("matsuge", StringComparison.OrdinalIgnoreCase))) role = Role.Eyebrow;
        // a brow painted in soft hairs is full nowhere, and its picture nearly all empty
        if (!img.HasTransparency() && !(role is Role.Eyebrow or Role.Eyelash && img.IsMostlyEmpty())) return (Transparency.Solid, "guess: the image is opaque");
        // (hair and lashes are holes whatever the file forgot to say)
        if (sm.SilentlyOpaque && role is not (Role.Hair or Role.Eyelash or Role.Eyebrow)) return (Transparency.Solid, "the file: glTF is opaque unless it says otherwise");
        if (role is Role.Skin or Role.Face && Hidden(img, input.Parts.Where(p => partNames.Contains(p.Name))) > 0.5f)
        {
            warnings.Add($"{string.Join(", ", partNames.Take(3))}{(partNames.Count > 3 ? "…" : "")}: cut out by its picture, most of the skin would be gone; it is solid.");
            return (Transparency.Solid, "guess: as a cut-out most of this skin would be gone");
        }
        // whole pieces (a shirt) with nothing in them at all: nobody models those to cut them away. Lace, a torn hem or a card has something to see
        if (role is not (Role.Hair or Role.Eyelash or Role.Eyebrow) && Hidden(img, input.Parts.Where(p => partNames.Contains(p.Name)).SelectMany(PiecesOf), whole: true) > 0.1f)
        {
            warnings.Add($"{string.Join(", ", partNames.Take(3))}{(partNames.Count > 3 ? "…" : "")}: cut out by its picture, whole pieces of it would be gone; it is solid.");
            return (Transparency.Solid, "guess: as a cut-out whole pieces of this part would be gone");
        }
        return (Transparency.CutOut, "guess: the image has transparent pixels");
    }

    /// The share of the parts' surface a cut-out by this picture hides.
    /// <param name="whole">only the parts nothing at all is left of</param>
    static float Hidden(RgbaImage img, IEnumerable<MeshData> parts, bool whole = false)
    {
        double gone = 0, all = 0;
        foreach (var m in parts.Where(m => m.Uv0.Length == m.VertexCount))
        {
            double lost = 0, had = all;
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2]; float area = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]).Length();
                foreach (var (u, v) in new[] { (1 / 3f, 1 / 3f), (0.7f, 0.15f), (0.15f, 0.7f), (0.15f, 0.15f) })
                {
                    var uv = m.Uv0[a] * (1 - u - v) + m.Uv0[b] * u + m.Uv0[c] * v; all += area;
                    int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * img.W), 0, img.W - 1), y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * img.H), 0, img.H - 1);
                    if (img.Rgba[(y * img.W + x) * 4 + 3] < 128) lost += area;
                }
            }
            if (!whole || lost > 0.98 * (all - had)) gone += lost;
        }
        return all > 0 ? (float)(gone / all) : 0;
    }

    /// A part's separate pieces: what no triangle joins (corners at one place are one).
    static IEnumerable<MeshData> PiecesOf(MeshData m)
    {
        var at = new Dictionary<Vector3, int>(); var id = m.Positions.Select(p => at.TryGetValue(p, out int i) ? i : at[p] = at.Count).ToArray(); var up = Enumerable.Range(0, at.Count).ToArray();
        int Root(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; }
        for (int t = 0; t + 2 < m.Indices.Length; t += 3) { up[Root(id[m.Indices[t + 1]])] = Root(id[m.Indices[t]]); up[Root(id[m.Indices[t + 2]])] = Root(id[m.Indices[t]]); }
        return Enumerable.Range(0, m.Indices.Length / 3).GroupBy(t => Root(id[m.Indices[t * 3]])).Select(g =>
            new MeshData { Name = m.Name, Material = m.Material, Positions = m.Positions, Normals = m.Normals, Uv0 = m.Uv0, Indices = [.. g.SelectMany(t => new[] { m.Indices[t * 3], m.Indices[t * 3 + 1], m.Indices[t * 3 + 2] })] });
    }

    /// The file's own normal map goes where the material would get a flat one: folds, seams and stubble the mesh doesn't have.
    static void CarryNormal(ResolvedMaterial r, RgbaImage? normal)
    {
        if (normal == null || r.UseGameMaterial || r.BaseFrom != BaseColourSource.FileImage) return;
        int slot = r.Slots.FindIndex(s => s.Sampler == "_n0" && s.Source == SlotSource.Neutral && s.Neutral == NeutralMap.FlatNormal); if (slot < 0) return;
        r.Normal = normal; r.Slots[slot] = new SlotPlan { Sampler = "_n0", Source = SlotSource.Normal };
    }

    /// The file's ink lines and painted shadow go into its colours, its folds and roughness where the material would get a flat map. Decided
    /// after everything else: a line must not change which game material the colours pick. Eyes keep their look, and hair
    /// its shine.
    static void CarryShading(ResolvedMaterial r, FileShading file, GameMaterial borrowed, List<string> notes)
    {
        if (r.UseGameMaterial || r.BaseFrom != BaseColourSource.FileImage || r.BaseColourGameTexture != null || Preview.EyeLayers.IsEyeName(borrowed.Name)) return;
        var used = new List<string>(); void Put(int slot, RgbaImage picture) => r.Slots[slot] = new SlotPlan { Sampler = r.Slots[slot].Sampler, Source = SlotSource.Shading, Picture = picture };
        foreach (var (lines, name) in file.Lines) { r.BaseColour = FileShading.Into(r.BaseColour, lines, FileShading.LineStrength); used.Add($"lines from {name}"); }
        // the occlusion slot stays white then: the shadow would be there twice
        if (file.Shadow is { } shadow) { r.BaseColour = FileShading.Into(r.BaseColour, shadow.Picture, FileShading.ShadowStrength); used.Add($"painted shadow from {shadow.File} (in its colours)"); }
        if (file.Folds is { } folds)
        {
            int slot = r.Slots.FindIndex(s => s.Sampler.StartsWith("_ao", StringComparison.Ordinal) && s.Source == SlotSource.Neutral && s.Neutral == NeutralMap.White);
            if (slot >= 0) Put(slot, folds.Picture); else r.BaseColour = FileShading.Into(r.BaseColour, folds.Picture, FileShading.FoldStrength);
            used.Add($"folds from {folds.File}{(slot < 0 ? " (in its colours)" : "")}");
        }
        if (file.Rough is { } rough && !borrowed.IsHairShader && r.Slots.FindIndex(s => s.Sampler == "_rgh0" && s.Source == SlotSource.Neutral && s.Flat != null) is >= 0 and var at)
        {
            Put(at, FileShading.Level(rough.Picture, rough.Mean, r.Slots[at].Flat!.Value.R)); used.Add($"roughness from {rough.File}");
        }
        r.ShadingPictures = used.Count > 0 ? string.Join(", ", used) : null;
        var said = new[] { r.ShadingPictures, file.Unused.Count > 0 ? "not used: " + string.Join(", ", file.Unused) : null }.OfType<string>().ToList();
        if (said.Count > 0) notes.Add($"shading of {r.Name}: {string.Join("; ", said)}");
    }

    /// IMP-EMISSIVE: a file material that glows (an emissive colour or image) puts its glow into the borrowed game
    /// material's emission colour slot (_ec*, an *_Emc sRGB texture, read when the shader has ns_enable_emission on) -
    /// the only place the importer can fill. A borrowed material without one can't glow (its shader options are kept as
    /// they are), and that is said in plain words, never dropped silently. (Measured on the game dump: of Link's
    /// materials only the eyes have emission enabled; Gerudo cloth and gems, bottles and a few bosses have _ec0.)
    static void CarryGlow(ResolvedMaterial r, SourceMaterial sm, GameMaterial borrowed, ResolveInput input, List<string> partNames, List<string> warnings)
    {
        if (!sm.Glows) return;
        string who = $"{string.Join(", ", partNames.Take(3))}{(partNames.Count > 3 ? "…" : "")}";
        int slot = r.Slots.FindIndex(s => s.Sampler.StartsWith("_ec", StringComparison.Ordinal));
        bool enabled = borrowed.Options.TryGetValue("ns_enable_emission", out var on) && on == "True";
        if (slot < 0 || !enabled)
        {
            warnings.Add($"{who}: material {sm.Name} glows in the file, but the game material it borrows ({borrowed.Name}) has no glow slot; this model's glow is not carried over.");
            return;
        }
        RgbaImage? img = sm.EmbeddedEmissive is { } e ? new RgbaImage(e.W, e.H, e.Rgba) : null;
        if (img == null && sm.EmissiveFile != null)
        {
            var (loaded, err) = input.LoadFile(sm.EmissiveFile);
            img = loaded;
            if (img == null) warnings.Add($"{who}: couldn't read the glow image {Path.GetFileName(sm.EmissiveFile)} of {sm.Name} ({err}); {(sm.EmissiveColor != null ? "its glow colour is used alone" : "its glow is not carried over")}.");
        }
        if (img != null && sm.EmissiveColor is { } c && c != Vector3.One) img = ColourMath.Tint(img, new Vector4(c, 1));
        img ??= sm.EmissiveColor is { } c2 ? ColourMath.Solid(c2) : null;
        if (img == null) return;
        r.Emissive = img;
        r.Slots[slot] = new SlotPlan { Sampler = r.Slots[slot].Sampler, Source = SlotSource.Emissive };
    }

    /// The flat map for a slot nothing better fills. Masks (_gn*, _msk*) and roughness (_rgh*) get one flat value: the
    /// borrowed material's own map averaged, so the shader sees its usual levels without the map's layout on the game's
    /// UVs. A flat black mask was the old stand-in: Link's skin reads its roughness and SSS mask from _gn0 (Gn2, about
    /// 173/163/0) and his hair its strand mask from _gn1 (Gn3, 147), and at 0 the skin turned into a mirror showing the
    /// surroundings (a green face in the forest) and the strands lost their mask. Flat roughness was a mid grey (0.5),
    /// shinier than any of Link's cloth (his glove's averages 0.73), which washed colours out under the highlights.
    /// Colour LUTs are not masks (their averaged colour would still be Link's): <see cref="MatchShading"/> picks those.
    static SlotPlan FlatSlot(string sampler, string? texture, ResolveInput input)
    {
        var n = NeutralFor(sampler);
        string k = sampler.TrimStart('_');
        bool mask = n == NeutralMap.Black && (k.StartsWith("gn", StringComparison.Ordinal) || k.StartsWith("msk", StringComparison.Ordinal));
        bool rough = k.StartsWith("rgh", StringComparison.Ordinal);
        if ((mask || rough) && texture != null && !texture.Contains("_LUT_", StringComparison.Ordinal) && input.GameImage(texture) is { } img && !IsStrip(img))
            return new SlotPlan { Sampler = sampler, Source = SlotSource.Neutral, Neutral = NeutralMap.Average, Flat = Average(img) };
        return new SlotPlan { Sampler = sampler, Source = SlotSource.Neutral, Neutral = n };
    }

    /// A colour ramp (a LUT: 64x8, 128x16), not a map laid out on the model's UVs.
    static bool IsStrip(RgbaImage img) => img.H <= 16 && img.W >= 4 * img.H;

    /// The mean of each channel as stored.
    static (byte, byte, byte, byte) Average(RgbaImage img)
    {
        long r = 0, g = 0, b = 0, a = 0; int n = img.W * img.H;
        for (int i = 0; i + 3 < img.Rgba.Length; i += 4) { r += img.Rgba[i]; g += img.Rgba[i + 1]; b += img.Rgba[i + 2]; a += img.Rgba[i + 3]; }
        n = Math.Max(1, n);
        return ((byte)((r + n / 2) / n), (byte)((g + n / 2) / n), (byte)((b + n / 2) / n), (byte)((a + n / 2) / n));
    }

    /// Hair and skin shaders take colour from more than the base colour texture (see <see cref="ShadingMatch"/>): a
    /// colour LUT and transmission/scatter colour parameters, tuned per character. What the made-from material gives
    /// stays; everything else (all of it from scratch or for a new image on the same character) comes from the game
    /// material whose base colour is nearest the part's own, instead of staying the borrowed material's (Link's).
    static void MatchShading(ResolvedMaterial r, GameMaterial borrowed, GameMaterial? made, ResolveInput input)
    {
        if (ShadingMatch.KindOf(borrowed) is not { } kind) return;
        var donor = ShadingMatch.Nearest(kind, ShadingMatch.MeanLinear(r.BaseColour));
        // the game picks the borrowed material's own LUT for this colour (human skin on Link's skin): its own values suit it
        if (ShadingMatch.LutSampler(borrowed, kind) is { } own && borrowed.Texture(own) == donor.LutTexture(kind)) return;
        bool changed = false;
        if (ShadingMatch.LutSampler(borrowed, kind) is { } ls && r.Slots.FindIndex(s => s.Sampler == ls) is int li and >= 0 && r.Slots[li].Source != SlotSource.MadeFrom)
        {
            string lut = donor.LutTexture(kind);
            if (input.GameHas(lut) && r.Slots[li].GameTexture != lut) { r.Slots[li] = new SlotPlan { Sampler = ls, Source = SlotSource.Keep, GameTexture = lut }; changed = true; }
            else if (input.GameHas(lut)) changed = true;
        }
        var wanted = new List<(string Option, Vector3 Colour)> { ("ns_transmission_color_select", donor.Transmission) };
        if (kind == ShadingMatch.Kind.Hair) wanted.AddRange([("ns_soft_diffuse_scatter_color_select", donor.Scatter), ("ns_sanda_sss_scatter_color_select", donor.Scatter)]);
        foreach (var (opt, colour) in wanted)
        {
            if (borrowed.SelectedColourParam(opt) is not { } pn || !borrowed.ColourParams.TryGetValue(pn, out var raw) || raw.Length < 12) continue;
            if (made != null && made.ColourParams.ContainsKey(pn)) continue;   // the made-from character's own value stays
            var bytes = (byte[])raw.Clone();
            BitConverter.TryWriteBytes(bytes.AsSpan(0), colour.X); BitConverter.TryWriteBytes(bytes.AsSpan(4), colour.Y); BitConverter.TryWriteBytes(bytes.AsSpan(8), colour.Z);
            r.Params[pn] = bytes;
            changed = true;
        }
        if (changed) r.ShadingFrom = donor.From;
    }

    /// An import's light and shade without a tint. The game's ramps are painted for the skin and hair of its people: on other
    /// colours white turned pink in the shade, black and blue hair shone green or orange. The ramps stay as bright and as soft,
    /// what shines through a part takes the part's own hue. Real skin keeps the warm shade the game gives it, but only where no
    /// other material mixes skin with clothes: the two would meet in a seam. What the game or a made-from character gives stays.
    static void OwnRamps(MaterialPlan plan, ResolveInput input)
    {
        var own = plan.Materials.Where(r => !r.UseGameMaterial && r.MadeFromMaterial == null && r.BaseColourGameTexture == null && input.Materials[r.FileMaterial].GameTexture == null
                                            && r.BaseFrom is BaseColourSource.FileImage or BaseColourSource.FileColour).Select(r => (R: r, Game: plan.Games[r.Borrowed])).Where(x => ShadingMatch.KindOf(x.Game) != null).ToList();
        var skin = own.Where(x => x.Game.IsSkinShader).ToDictionary(x => x.R, x => SkinShare(x.R.BaseColour, input.Parts.Where(p => x.R.Parts.Contains(p.Name))));
        bool mixed = skin.Values.Where(s => s.Share < RealSkin).Sum(s => s.Share * s.Area) > 0.05 * skin.Values.Sum(s => s.Share * s.Area);
        foreach (var (r, game) in own)
        {
            if (input.HardShadows && game.IsSkinShader && r.Transparency == Transparency.Solid && r.Slots.FindIndex(q => q.Sampler == "_slt0") is >= 0 and var slt)
            {
                r.Slots[slt] = new SlotPlan { Sampler = "_slt0", Source = SlotSource.Ramp, Ramp = LightRamp.Stepped() }; r.ShadingFrom = null;
                foreach (var (name, value) in LightRamp.Hard) r.Params[name] = BitConverter.GetBytes(value);
                continue;
            }
            if (!mixed && skin.TryGetValue(r, out var s) && s.Share >= RealSkin) continue;
            var kind = ShadingMatch.KindOf(game)!.Value; var hue = ShadingMatch.MeanLinear(r.BaseColour); var donor = ShadingMatch.Nearest(kind, hue);
            string like = kind == ShadingMatch.Kind.Skin ? "CmnTex_Chara_Skin_LUT_A_Slt" : donor.LutTexture(kind);
            if (ShadingMatch.LutSampler(game, kind) is not { } ls || r.Slots.FindIndex(q => q.Sampler == ls) is not (>= 0 and var at) || input.GameImage(like) is not { } ramp) continue;
            r.Slots[at] = new SlotPlan { Sampler = ls, Source = SlotSource.Ramp, Ramp = LightRamp.GreyOf(ramp) }; r.ShadingFrom = null;
            float through = LightRamp.Light(donor.Transmission), light = LightRamp.Light(hue), most = Math.Max(hue.X, Math.Max(hue.Y, hue.Z)); Colour("ns_transmission_color_select", light > 1e-4f ? hue * Math.Min(through / light, 1 / most) : new(through));
            if (kind == ShadingMatch.Kind.Hair) foreach (var opt in new[] { "ns_soft_diffuse_scatter_color_select", "ns_sanda_sss_scatter_color_select" }) Colour(opt, new(LightRamp.Light(donor.Scatter)));

            void Colour(string option, Vector3 c)
            {
                if (game.SelectedColourParam(option) is not { } name || !game.ColourParams.TryGetValue(name, out var raw) || raw.Length < 12) return;
                var bytes = (byte[])raw.Clone(); for (int i = 0; i < 3; i++) BitConverter.TryWriteBytes(bytes.AsSpan(i * 4), c[i]);
                r.Params[name] = bytes;
            }
        }
    }

    /// The character's material that can take a hard shadow: solid, on parts that bend.
    static GameMaterial? HardMaterial(IReadOnlyList<GameMaterial> target) =>
        target.Where(t => t.IsSkinShader && t.Transparency == Transparency.Solid && !t.OneBoneOnly && t.AlbedoSampler != null).OrderBy(t => RoleOf(t.Name) == Role.Skin ? 0 : 1).FirstOrDefault();

    /// This much of a material skin-coloured: it is skin (lips, nails and eyes painted on a face are the rest).
    const double RealSkin = 0.8;

    /// How much of the parts' surface shows a skin colour, and how big it is.
    internal static (double Share, double Area) SkinShare(RgbaImage img, IEnumerable<MeshData> parts)
    {
        double skin = 0, all = 0; var known = new Dictionary<int, bool>(); var lin = ColourMath.LinearLut;
        foreach (var m in parts)
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                uint a = m.Indices[t], b = m.Indices[t + 1], c = m.Indices[t + 2]; double area = Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]).Length(); all += area;
                var uv = m.Uv0.Length == m.VertexCount ? (m.Uv0[a] + m.Uv0[b] + m.Uv0[c]) / 3 : default;
                int x = Math.Clamp((int)((uv.X - MathF.Floor(uv.X)) * img.W), 0, img.W - 1), y = Math.Clamp((int)((uv.Y - MathF.Floor(uv.Y)) * img.H), 0, img.H - 1), i = (y * img.W + x) * 4;
                // (steps of eight: a picture has few colours then)
                int key = img.Rgba[i] >> 3 << 10 | img.Rgba[i + 1] >> 3 << 5 | img.Rgba[i + 2] >> 3;
                if (!known.TryGetValue(key, out bool tone)) known[key] = tone = ShadingMatch.IsSkinTone(new(lin[img.Rgba[i]], lin[img.Rgba[i + 1]], lin[img.Rgba[i + 2]]));
                if (tone) skin += area;
            }
        return (all > 0 ? skin / all : 0, all);
    }

    /// A TexSrt with no transform: the same mode, scale 1, no rotation or offset.
    static byte[] IdentitySrt(byte[] like)
    {
        var b = (byte[])like.Clone();
        BitConverter.TryWriteBytes(b.AsSpan(4), 1f); BitConverter.TryWriteBytes(b.AsSpan(8), 1f);
        BitConverter.TryWriteBytes(b.AsSpan(12), 0f); BitConverter.TryWriteBytes(b.AsSpan(16), 0f); BitConverter.TryWriteBytes(b.AsSpan(20), 0f);
        return b;
    }

    /// A cut-out material copy carries its own cut-off into the game file (the shader tests gsys_alpha_test_ref_value),
    /// so the build matches the preview; without this every copy kept the borrowed material's.
    static void WriteCutoff(ResolvedMaterial r, GameMaterial borrowed)
    {
        if (r.Transparency != Transparency.CutOut || borrowed.AlphaRefParam is not { } raw || raw.Length < 4) return;
        if (Math.Abs(BitConverter.ToSingle(raw, 0) - r.Cutoff) < 1e-4f) return;
        var bytes = (byte[])raw.Clone();
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 4), r.Cutoff);
        r.Params[GameMaterial.AlphaRefParamName] = bytes;
    }

    /// A second base colour slot (e.g. _a1) takes the base colour too.
    static bool IsColourSlot(string sampler) => sampler.Length >= 3 && sampler.StartsWith("_a", StringComparison.Ordinal) && char.IsDigit(sampler[2]) && !sampler.StartsWith("_ao", StringComparison.Ordinal);

    /// A thickness slot (_th0): how much light shines through skin. The game's skin maps are a flat 0.05 (Malon's
    /// _Thc is one texel of 13/255); a black one (thickness 0) is a likely cause of skin glowing white in game, so a
    /// thickness slot keeps the game's own map whenever it exists, and its neutral is that 0.05, never black.
    static bool IsThickness(string sampler) => sampler.TrimStart('_').StartsWith("th", StringComparison.Ordinal);

    /// The flat map a slot gets when nothing better exists: flat normal, white ambient occlusion, no masks.
    public static NeutralMap NeutralFor(string sampler)
    {
        string s = sampler.TrimStart('_');
        if (s.StartsWith("th")) return NeutralMap.Thin;
        if (s.StartsWith("ao")) return NeutralMap.White;
        if (s.StartsWith("n")) return NeutralMap.FlatNormal;
        if (s.StartsWith("rgh") || s.StartsWith("hgt") || s.StartsWith("slt")) return NeutralMap.Grey;
        if (s.StartsWith("mt") || s.StartsWith("th") || s.StartsWith("gn") || s.StartsWith("e") || s.StartsWith("msk")) return NeutralMap.Black;
        return NeutralMap.Grey;
    }

    /// RGBA of a neutral map (as stored; channel selectors identity).
    public static (byte R, byte G, byte B, byte A) NeutralPixel(NeutralMap n) => n switch
    {
        NeutralMap.FlatNormal => (128, 128, 255, 128),   // X and Y at zero whether the shader reads RG or RA
        NeutralMap.White => (255, 255, 255, 255),
        NeutralMap.Black => (0, 0, 0, 255),
        NeutralMap.Thin => (13, 13, 13, 13),               // 0.05 in every channel, the game's own skin thickness
        _ => (128, 128, 128, 255),
    };

    /// Why this game material must not be picked for these parts; null: it can be. The same rules the automatic pick keeps.
    public static string? Unsafe(GameMaterial t, bool onOneBone, string material, string? madeFrom, IReadOnlyList<string> parts)
    {
        if (!onOneBone && t.OneBoneOnly) return "it only works on parts that don't bend";
        var role = RoleFor(material, madeFrom, parts);
        if (RoleOf(t.Name) == Role.Eye && role == Role.Eye && madeFrom == null) return "the game's eye shader draws its own iris, so your eye picture wouldn't show";
        if (RoleOf(t.Name) is Role.Eye or Role.EyeOuter or Role.EyeShadow && role is not (Role.Eye or Role.EyeOuter or Role.EyeShadow)) return "it is made for eyes only";
        return null;
    }

    /// The same, for a fitted part.
    public static string? Unsafe(GameMaterial t, MeshData part, string material, string? madeFrom) => Unsafe(t, HangsOnOneBone(part) || SameName(t.Name, material) && StandsOnItsOwn(part, material, [t]), material, madeFrom, [part.Name]);

    // ------------------------------------------------------------------ roles and matching

    public enum Role { None, Skin, Face, Hair, Eye, EyeOuter, Eyelash, Eyebrow, EyeShadow, Teeth, Mouth, Cloth, Leather, Metal, Feather, Fur }

    /// The kind of surface a material or part name describes.
    public static Role RoleOf(string name)
    {
        string n = name.ToLowerInvariant();
        bool H(params string[] w) => w.Any(n.Contains);
        if (H("eyelash", "lash")) return Role.Eyelash;
        if (H("eyebrow", "brow")) return Role.Eyebrow;
        if (H("eyeshadow", "eye_shadow", "eye shadow")) return Role.EyeShadow;
        if (H("eyelid", "face")) return Role.Face;
        if (H("eye_outer", "eyeouter", "cornea")) return Role.EyeOuter;
        if (H("eye", "iris", "pupil", "sclera")) return Role.Eye;
        if (H("teeth", "tooth")) return Role.Teeth;
        if (H("tongue", "mouth")) return Role.Mouth;
        if (H("hair", "bang", "ponytail", "braid")) return Role.Hair;
        if (H("feather")) return Role.Feather;
        if (H("fur")) return Role.Fur;
        if (H("metal", "buckle", "armor", "armour", "chain")) return Role.Metal;
        if (H("leather", "boot", "shoe", "belt", "strap")) return Role.Leather;
        if (H("cloth", "dress", "shirt", "satin", "silk", "fabric", "skirt", "apron", "sleeve", "pant", "cape", "scarf", "vest", "band", "collar", "tunic", "ribbon", "lace", "sock", "glove", "embroider")) return Role.Cloth;
        if (H("skin", "body", "arm", "leg", "hand", "neck")) return Role.Skin;
        return Role.None;
    }

    static Role RoleFor(string material, string? madeFrom, IEnumerable<string> parts)
    {
        var r = RoleOf(material);
        if (r == Role.None && madeFrom != null) r = RoleOf(madeFrom);
        if (r == Role.None) r = parts.Select(RoleOf).Where(x => x != Role.None).GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        return r;
    }

    /// The made-from character's material matching a file material: same name, else the same role (preferring the
    /// same transparency when the file sets one), else none.
    public static (GameMaterial? Material, string How) MatchMadeFrom(string name, IReadOnlyList<string> parts, IReadOnlyList<GameMaterial> madeFrom, Transparency? want)
    {
        var exact = madeFrom.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return (exact, "same name");
        var role = RoleFor(name, null, parts);
        if (role == Role.None) return (null, "no match");
        var same = madeFrom.Where(m => RoleOf(m.Name) == role).OrderBy(m => m.OneBoneOnly).ToList();
        var pick = same.FirstOrDefault(m => want == null || m.Transparency == want) ?? same.FirstOrDefault();
        return pick != null ? (pick, $"role: {role.ToString().ToLowerInvariant()}") : (null, "no match");
    }

    /// The whole part moves with one bone. (Two stiff halves on two bones are not enough: the fit blends them where they
    /// meet, and the game draws nothing where it has no shader for that.)
    internal static bool HangsOnOneBone(MeshData m)
    {
        int bone = -1;
        for (int i = 0; i < m.Weights.Length && i < m.BoneIndices.Length; i++)
        {
            if (m.Weights[i] <= 0.004f) continue;
            if (m.Weights[i] < 0.996f || bone >= 0 && m.BoneIndices[i] != bone) return false;
            bone = m.BoneIndices[i];
        }
        return bone >= 0;
    }

    /// Beyond this <see cref="ShadingMatch.SkinDistance"/> a picture on a "head" is something else: measured on 40 downloads, faces have
    /// 0.5 to 8.2 (the darkest skin), hats, helmets and headgear 10 to 22.
    const double HeadColourLimit = 9;

    /// "Head" says where a part is, not what it is made of: a face, a helmet, an animal's fur. It is a face drawn like the neck and
    /// arms beside it when its picture is skin-coloured, the figure has eyes, no other part is the face (this one is
    /// headgear then), and neither head nor body is covered in fur (a fur trim on clothes says nothing).
    static bool IsBareHead(ResolveInput input, int mi, RgbaImage picture)
    {
        string name = input.Materials[mi].Name;
        if (RoleOf(name) != Role.None || !System.Text.RegularExpressions.Regex.IsMatch(name, @"(^|[_\-. \d])head(_?\d+|[_\-. ]|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
        var worn = input.Parts.Select(p => p.Material).Distinct().Where(i => i != mi && i >= 0 && i < input.Materials.Count).Select(i => input.Materials[i].Name).ToList();
        if (!worn.Any(n => RoleOf(n) is Role.Eye) || worn.Any(n => RoleOf(n) is Role.Face || System.Text.RegularExpressions.Regex.IsMatch(n, "(head|face|body|skin).*fur|fur.*(head|face|body|skin)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))) return false;
        var colour = ShadingMatch.MeanLinear(picture); return ShadingMatch.SkinDistance(colour) <= HeadColourLimit && !ShadingMatch.IsPink(colour);
    }

    /// The cut-out part is hair on the head. Its material's or part's name says hair; or no name says what it is, and its picture does (not on a
    /// flat strip: brows and lashes often lie in the hair's picture) or it was measured to be strands (<see cref="StrandCut"/>, which fur, lace
    /// and frayed hems are as well). And half of its surface goes with the head: measured on 13 downloads, hair does with 96 to 100%, down
    /// to the waist too, the fringes and lace of clothes with 0 to 3%.
    internal static bool IsHeadHair(ResolveInput input, SourceMaterial sm, IReadOnlyList<string> partNames, bool strands)
    {
        if (input.OnHead is not { } head) return false;
        var role = RoleFor(sm.Name, null, partNames); if (role is not (Role.Hair or Role.None or Role.Skin)) return false;
        var parts = input.Parts.Where(p => partNames.Contains(p.Name)).ToList();
        if (role != Role.Hair && !strands && !(new[] { sm.AlbedoFile, sm.OpacityFile }.Any(f => f != null && RoleOf(System.IO.Path.GetFileNameWithoutExtension(f)) == Role.Hair) && !Strip(parts))) return false;
        const int K = MeshData.MaxInfluences; double on = 0, all = 0;
        foreach (var m in parts)
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                double area = Vector3.Cross(m.Positions[m.Indices[t + 1]] - m.Positions[m.Indices[t]], m.Positions[m.Indices[t + 2]] - m.Positions[m.Indices[t]]).Length(); if (!(area > 0)) continue;
                all += area * 3;
                for (int c = 0; c < 3; c++)
                    for (int i = (int)m.Indices[t + c] * K, end = i + K; i < end && i < m.Weights.Length && i < m.BoneIndices.Length; i++) if (m.BoneIndices[i] is >= 0 and var b && b < head.Length && head[b]) on += area * m.Weights[i];
            }
        return all > 0 && on >= all / 2;

        // less than half as high as it is wide
        static bool Strip(List<MeshData> of)
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue); foreach (var m in of) foreach (uint v in m.Indices) { lo = Vector3.Min(lo, m.Positions[v]); hi = Vector3.Max(hi, m.Positions[v]); }
            return hi.Y - lo.Y < (hi.X - lo.X) / 2;
        }
    }

    static bool SameName(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// The part can be drawn with the game's one-bone material of its own name: it hangs on one bone, or it is separate stiff
    /// pieces as the game's own eyes are.
    internal static bool StandsOnItsOwn(MeshData m, string material, IEnumerable<GameMaterial> target) =>
        HangsOnOneBone(m) || target.Any(t => t.OneBoneOnly && SameName(t.Name, material) && StiffPieces(m, RoleOf(t.Name) is Role.Eye or Role.EyeOuter or Role.EyeShadow));

    /// Corners of two bones this close (1 mm) meet: a seam splits a surface into corners that share only their place.
    const float Meets = 0.001f;

    /// The share of its corners an eye may have astray: the game's own eye has 2-3 of
    /// its 201 on the other eye's bone, and brought back from Blender it was refused and its iris drawn white.
    const float Astray = 0.02f;

    /// Every corner goes with one bone, and nowhere do two bones meet: two eyeballs, not two halves of a band.
    /// <param name="eye">drawn with one of the game's one-bone eye materials: a few corners may be astray. Never otherwise (a
    /// headband), as a stray corner there stretches in game</param>
    internal static bool StiffPieces(MeshData m, bool eye = false)
    {
        const int K = MeshData.MaxInfluences;
        int n = m.Positions.Length;
        if (n == 0 || m.Weights.Length < n * K || m.BoneIndices.Length < n * K) return false;
        if (eye && Strays(m) <= Astray * n) return true;
        var bone = new int[n];
        for (int v = 0; v < n; v++)
        {
            bone[v] = -1;
            for (int i = v * K; i < v * K + K; i++)
            {
                if (m.Weights[i] <= 0.004f) continue;
                if (m.Weights[i] < 0.996f || bone[v] >= 0) return false;
                bone[v] = m.BoneIndices[i];
            }
            if (bone[v] < 0) return false;
        }
        for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            if (bone[m.Indices[t]] != bone[m.Indices[t + 1]] || bone[m.Indices[t]] != bone[m.Indices[t + 2]]) return false;
        // each triangle is on one bone, so two bones meet only where corners of both lie on each other
        var cells = new Dictionary<(int, int, int), List<int>>();
        (int X, int Y, int Z) Cell(Vector3 p) => ((int)MathF.Floor(p.X / Meets), (int)MathF.Floor(p.Y / Meets), (int)MathF.Floor(p.Z / Meets));
        for (int v = 0; v < n; v++)
        {
            var c = Cell(m.Positions[v]);
            for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                if (cells.TryGetValue((c.X + x, c.Y + y, c.Z + z), out var near))
                    foreach (int o in near) if (bone[o] != bone[v] && Vector3.DistanceSquared(m.Positions[o], m.Positions[v]) <= Meets * Meets) return false;
            if (!cells.TryGetValue(c, out var here)) cells[c] = here = [];
            here.Add(v);
        }
        return true;
    }

    /// The corners that don't hang wholly on their piece's main bone. A piece is what triangles join along an edge (corners at
    /// the very same place are one): two pieces that only touch at a point stay two, each with its own bone. Only the very same place:
    /// the game's two outer eyes come within a millimetre of each other in the middle of the face.
    static int Strays(MeshData m)
    {
        const int K = MeshData.MaxInfluences;
        var bone = Enumerable.Range(0, m.Positions.Length).Select(v =>
        {
            var on = Enumerable.Range(v * K, K).Where(i => m.Weights[i] > 0.004f).ToList();
            return on.Count == 1 && m.Weights[on[0]] >= 0.996f ? m.BoneIndices[on[0]] : -1;
        }).ToArray();
        var at = new Dictionary<Vector3, int>(); var id = m.Positions.Select(p => at.TryGetValue(p, out int i) ? i : at[p] = at.Count).ToArray();
        int n = m.Indices.Length / 3; var up = Enumerable.Range(0, n).ToArray(); var edges = new Dictionary<(int, int), int>();
        int Root(int a) { while (up[a] != a) a = up[a] = up[up[a]]; return a; }
        for (int t = 0; t < n; t++)
            for (int i = 0; i < 3; i++)
            {
                int a = id[m.Indices[t * 3 + i]], b = id[m.Indices[t * 3 + (i + 1) % 3]];
                if (a == b) continue;
                var edge = (Math.Min(a, b), Math.Max(a, b));
                if (edges.TryGetValue(edge, out int other)) up[Root(t)] = Root(other); else edges[edge] = t;
            }
        // a corner two pieces share by index is astray only if it is astray in both
        var stray = new bool[bone.Length]; foreach (uint v in m.Indices) stray[v] = true;
        foreach (var piece in Enumerable.Range(0, n).GroupBy(Root))
        {
            var corners = piece.SelectMany(t => new[] { (int)m.Indices[t * 3], (int)m.Indices[t * 3 + 1], (int)m.Indices[t * 3 + 2] }).Distinct().ToList();
            int main = corners.Where(v => bone[v] >= 0).GroupBy(v => bone[v]).OrderByDescending(g => g.Count()).Select(g => g.Key).DefaultIfEmpty(-1).First();
            foreach (int v in corners) if (bone[v] >= 0 && bone[v] == main) stray[v] = false;
        }
        return stray.Count(s => s);
    }

    /// The target material a part borrows its shader and render settings from. Transparency must match (a cut-out part
    /// needs a cut-out material); then the same name, the made-from material's name, the same role, else a generic
    /// material (cloth before skin). Materials whose shader takes the colour from a constant are never picked, since
    /// they would ignore the part's base colour texture.
    /// <param name="colour">the part's base colour (linear mean), when known: a skin role that comes only from the part's
    /// name ("Body", "Forearm": an N64 limb holds its clothes too) needs a skin-coloured image, see <see cref="ShadingMatch.SkinDistance"/></param>
    /// <param name="onOneBone">every part hangs on one bone: the game's one-bone materials (a headband, an eye) are fine too when the name asks for them</param>
    /// <param name="bareHead">the part is a head whose face is skin (<see cref="IsBareHead"/>)</param>
    /// <param name="ownStands">the one-bone material of the part's own name is fine too (<see cref="StandsOnItsOwn"/>)</param>
    /// <param name="headHair">the part is hair on the head (<see cref="IsHeadHair"/>): it takes the hair lent for want of the character's own</param>
    public static (GameMaterial Material, string Why) PickBorrowed(IReadOnlyList<GameMaterial> target, Transparency want, string name, string? madeFrom, IReadOnlyList<string> parts, Vector3? colour = null, bool onOneBone = false, bool ownStands = false, bool clothes = false, bool bareHead = false, bool headHair = false)
    {
        if (target.Count == 0) throw new InvalidOperationException("The target character has no materials.");
        // a lent material (GameMaterial.LendCloth) is a cut-out one, and only stands in for want of the character's own
        if (want != Transparency.CutOut || madeFrom != null) target = target.Where(t => t.Lent == null).ToList();
        // lent hair is for hair alone: not lace, a coat's fringe, a lash, a brow or a fur trim
        var hair = headHair ? target.FirstOrDefault(t => t.Lent != null && t.Name == GameMaterial.LentHair) : null;
        if (target.Any(t => t.Lent != null && t.Name == GameMaterial.LentHair)) target = target.Where(t => t.Lent == null || t.Name != GameMaterial.LentHair).ToList();
        // a part that bends needs a material whose shader the game has for that: Link's headband material on a body
        // glowed flat orange in game
        if (!onOneBone && target.Where(t => !t.OneBoneOnly || ownStands && SameName(t.Name, name)).ToList() is { Count: > 0 } bends) target = bends;
        // the very same material (a game model's own Mt_Eye_Outer onto another character) is right even without a base colour slot
        foreach (var n in new[] { name, madeFrom })
            if (n != null && target.FirstOrDefault(t => t.Transparency == want && string.Equals(t.Name, n, StringComparison.OrdinalIgnoreCase)) is { } same0)
                return (same0, n == name ? "same name" : "same name as the made-from material");
        if (hair != null) return (hair, "hair, lent by another character");
        // by its role or for want of a better one: never a one-bone material (another part of the figure on another bone, or a
        // bone the game gives no stiff place, and the part isn't drawn)
        if (target.Where(t => !t.OneBoneOnly).ToList() is { Count: > 0 } bending) target = bending;
        var usable = target.Where(t => t.ConstantAlbedo == null && t.AlbedoSampler != null).ToList();
        if (usable.Count == 0) usable = target.ToList();
        var same = usable.Where(t => t.Transparency == want).ToList();
        bool matched = same.Count > 0;
        if (!matched) same = usable;
        string tw = want switch { Transparency.CutOut => "cut-out", Transparency.SeeThrough => "see-through", _ => "solid" };
        var exact = same.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return (exact, "same name");
        if (madeFrom != null && same.FirstOrDefault(t => string.Equals(t.Name, madeFrom, StringComparison.OrdinalIgnoreCase)) is { } mf) return (mf, "same name as the made-from material");
        var role = bareHead ? Role.Skin : RoleFor(name, madeFrom, parts);
        // a skin shader scatters its light through a skin LUT and glows blood red: on a green tunic or an orange gi
        // (whose part is named "Body" or "Forearm") that tints the cloth. Skin only when the image is a colour some skin in
        // the game has (human, Zora, Goron); the material's own name or the made-from's still decide alone.
        string notSkin = "";
        if (role is Role.Skin or Role.Face && RoleOf(name) == Role.None && (madeFrom == null || RoleOf(madeFrom) == Role.None)
            && colour is { } c && (ShadingMatch.SkinDistance(c) > ShadingMatch.SkinColourLimit || ShadingMatch.IsPink(c)))
        { role = Role.None; notSkin = ShadingMatch.IsPink(c) ? ", pink, not skin" : ", not skin-coloured"; }
        if (clothes && role == Role.Skin) { role = Role.None; notSkin = ", the skin is another material"; }
        // the game's eye shader (Mt_Eye_Inner) draws the iris from Link's eye layout and the game moves it at run time:
        // an eye with its own texture and UVs (not made from a game eye) shows nothing through it in game (only while a
        // mask is worn). It borrows a plain material instead, which just shows its image.
        if (role == Role.Eye && madeFrom == null) { role = Role.None; notSkin = ", own eye texture: plain material, not the game's eye shader"; }
        if (role != Role.None && same.FirstOrDefault(t => RoleOf(t.Name) == role) is { } byRole) return (byRole, $"role: {role.ToString().ToLowerInvariant()}, {tw}");
        // for want of its own role never a material that reckons its colour (silver hair was near black on the lashes' one);
        // one made from a game character keeps the material it always had
        if (madeFrom == null && same.Where(t => t.PlainColour).ToList() is { Count: > 0 } plain) same = plain;
        Role[] order = want == Transparency.CutOut ? [Role.Hair, Role.Cloth, Role.Leather] : [Role.Cloth, Role.Leather, Role.Skin];
        foreach (var o in order) if (same.FirstOrDefault(t => RoleOf(t.Name) == o) is { } g) return (g, $"generic {o.ToString().ToLowerInvariant()}, {tw}{notSkin}{(matched ? "" : " (none matched its transparency)")}");
        return (same[0], $"first {tw} material");
    }

    /// True when a part's UVs don't follow the game part it was made from (re-UV'd or new geometry): the game's detail
    /// maps would land in the wrong places.
    public static bool IsReUvd(MeshData part, IReadOnlyList<MeshData> gameParts)
    {
        if (gameParts.Count == 0 || part.VertexCount == 0) return true;
        var near = new AttributeFill.NearestVertex(gameParts.ToList());
        int step = Math.Max(1, part.VertexCount / 400), samples = 0, close = 0, differ = 0;
        for (int v = 0; v < part.VertexCount; v += step)
        {
            samples++;
            var hit = near.Find(part.Positions[v]);
            // within 1.5 cm (a subdivided or smoothed copy of the game part still counts as the same surface); the
            // nearest game vertex's UV then differs by about the local UV gradient times the distance, well under 0.03
            if (hit.Mesh == null || hit.Index < 0 || hit.DistanceSquared > 0.015f * 0.015f) continue;
            close++;
            if (Vector2.DistanceSquared(hit.Mesh.Uv0[hit.Index], part.Uv0[v]) > 0.03f * 0.03f) differ++;
        }
        return close < samples * 0.5 || differ > close * 0.25;
    }
}
