using OotModStudio.Catalog;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Schedule;
using static OotModStudio.Catalog.ActorPacks;   // pack editing: Doc, Merged, Put, Clone

namespace OotModStudio.Import.Swap;

/// The player variant of the swap (GLOSSARY): what only the player (Player_Child / Player_Adult) as the target gets.
public static partial class ModelSwap
{
    /// The source's own animation sets the player plays after Link's (her face clips), and Link's face clips in the
    /// player's sequence file mapped to hers. Only her sets her face clips come from are kept: another set (Saria's
    /// Npc_Saria_Demo_Animation, one Demo_Wait clip) would put her NPC poses in place of Link's clips of the same name.
    static List<object?> PlanFaceClips(SwapBaseline B, SwapPlan plan, Dictionary<string, byte[]> sFiles, IReadOnlyDictionary<string, string> sComps, string? asPath, byte[]? asGame)
    {
        if (plan.LinkOnLink && asPath != null && asGame != null) return PlanLinkFace(B, plan, asPath, asGame);
        var sAnimDoc = sComps.TryGetValue("AnimationRef", out var car) ? Merged(sFiles, car) : null;
        var ownEntries = sAnimDoc?.GetValueOrDefault("AnimationResources") as List<object?> ?? [];
        var charClips = new HashSet<string>(StringComparer.Ordinal);
        var clipsOf = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var e in ownEntries)
            if (e is Dictionary<string, object?> d && d.GetValueOrDefault("ModelProjectName") is string mp)
            {
                var names = clipsOf[mp] = new HashSet<string>(StringComparer.Ordinal);
                if (B.Current(ResourcePaths.AnimArchive(mp)) is { } a)
                    try { foreach (var c in Preview.ResLoader.Load(a).SkeletalAnims) { charClips.Add(c.Name); names.Add(c.Name); } } catch { }
            }
        // the game's own sequence file (the swap baseline: an earlier swap's face nodes are redone)
        if (asGame != null) FaceClipMap(plan, AsbFile.Parse(asGame), charClips, plan.Kind!.Value.ToString());
        if (asPath != null) B.Owned(asPath, plan.Notes);
        if (plan.FaceClips.Count == 0) plan.Notes.Add("The character's own animations have no Face_Def_Normal_Wait/Face_Def_Normal_Blink clips, so the player's face plays Link's face clips through the retargeting (they drive Link's face bones; her face may look off).");
        if (plan.FaceClips.Count > 0)
        {
            var used = plan.FaceClips.Values.ToHashSet(StringComparer.Ordinal);
            var dropped = ownEntries.OfType<Dictionary<string, object?>>().Select(d => d.GetValueOrDefault("ModelProjectName") as string).OfType<string>()
                                    .Where(mp => !clipsOf.TryGetValue(mp, out var n) || !n.Overlaps(used)).ToList();
            ownEntries = ownEntries.Where(e => !(e is Dictionary<string, object?> d && d.GetValueOrDefault("ModelProjectName") is string mp && dropped.Contains(mp))).ToList();
            if (dropped.Count > 0) plan.Notes.Add($"The character's animation set(s) {string.Join(", ", dropped)} hold none of her face clips and are left out: their clips ({string.Join(", ", dropped.SelectMany(d => clipsOf.GetValueOrDefault(d) ?? []).Take(6))}) would stand in for Link's clips of the same name");
        }
        foreach (var e in ownEntries) if (e is Dictionary<string, object?> d && d.GetValueOrDefault("ModelProjectName") is string mp) plan.OwnAnimations.Add(mp);
        return ownEntries;
    }

    /// One Link's face on the other: both Links' face clips have the same names, so the source's are copied under names
    /// of their own (AdultLink_Face_Blink) into one archive, and the player's sequence plays those. His ocarina face
    /// clips move his whole body in the game; the copies keep the bones his face clips move.
    static List<object?> PlanLinkFace(SwapBaseline B, SwapPlan plan, string asPath, byte[] asGame)
    {
        B.Owned(asPath, plan.Notes);
        string source = plan.SourceActor == "Player_Adult" ? "Adult" : "Child";
        string faceSet = ResourcePaths.AnimArchive($"{plan.SourceActor}_01_Animation");
        if (B.Game(faceSet) is not { } header) { plan.Warnings.Add($"{faceSet} not found: his face plays the other Link's face clips"); return []; }
        var his = Fska.ReadAll(new BfresImage(header)).Where(c => c.Name.StartsWith("Face_", StringComparison.Ordinal)).ToDictionary(c => c.Name, StringComparer.Ordinal);
        var faceBones = his.Values.SelectMany(c => c.Bones).Select(b => b.Name).Where(n => n != "Root").ToHashSet(StringComparer.Ordinal);
        string from = $"Ocarina_{plan.Kind}_", to = $"Ocarina_{source}_";
        if (B.Game(ResourcePaths.AnimArchive($"{plan.SourceActor}_Demo_Animation")) is { } demo)
            foreach (var c in Fska.ReadAll(new BfresImage(demo)).Where(c => c.Name.StartsWith(to + "Face", StringComparison.Ordinal) || c.Name == to + "Blow_lp"))
            {
                c.Bones.RemoveAll(b => !faceBones.Contains(b.Name));
                c.BindIndices = [];
                c.Finish();
                his[c.Name] = c;
            }

        var clips = new SortedDictionary<string, FskaClip>(StringComparer.Ordinal);
        foreach (var clip in AsbFile.Parse(asGame).Nodes.Select(n => n.Animation).OfType<string>().Distinct())
        {
            string mine = clip.StartsWith(from, StringComparison.Ordinal) ? to + clip[from.Length..] : clip;
            if (!his.TryGetValue(mine, out var c)) continue;
            plan.FaceClips[clip] = $"{source}Link_{mine}";
            clips[mine] = c;
        }
        foreach (var (name, c) in clips) c.Name = $"{source}Link_{name}";
        string set = $"{plan.Name}__{plan.Kind}_Face_Animation";
        plan.Add(ResourcePaths.AnimArchive(set), $"{clips.Count} face clips of {plan.SourceActor} under names of their own", true,
            new SwapSource.Built(AnimArchiveWriter.Rebuild(header, set + ".anim", [.. clips.Values])));
        plan.OwnAnimations.Add(set);
        return [new Dictionary<string, object?>(StringComparer.Ordinal) { ["ModelProjectName"] = set }];
    }

    static void FaceClipMap(SwapPlan plan, AsbFile asb, HashSet<string> charClips, string kind)
    {
        const string Wait = "Face_Def_Normal_Wait", Blink = "Face_Def_Normal_Blink", Damage = "Face_Damage";
        if (!charClips.Contains(Wait) || !charClips.Contains(Blink)) return;
        string ocarina = $"Ocarina_{kind}_";
        foreach (var clip in asb.Nodes.Select(n => n.Animation).Where(a => a != null).Distinct())
        {
            string c = clip!;
            if (c.StartsWith("Face_", StringComparison.Ordinal))
                plan.FaceClips[c] = c.Contains("Blink", StringComparison.Ordinal) ? Blink
                                  : (c.Contains("Damage", StringComparison.Ordinal) || c.Contains("Down", StringComparison.Ordinal)) && charClips.Contains(Damage) ? Damage : Wait;
            else if (c.StartsWith(ocarina + "Face", StringComparison.Ordinal) || c == ocarina + "Blow_lp")
                plan.FaceClips[c] = c.Contains("_lp", StringComparison.Ordinal) ? Wait : Blink;
        }
        // a clip of the same name in her own set is hers already
        foreach (var c in plan.FaceClips.Keys.Where(charClips.Contains).ToList()) plan.FaceClips.Remove(c);
    }

    /// The player's pack: new members named after the new model (ModelInfo, AnimationParam, Physics, ControllerSet,
    /// adult EquipmentUserParam), each from the game's copy of Link's, and the player's ActorParam pointing at them;
    /// then the inventory player, the player's sequence file and (adult) the tunics.
    static void PlanPlayerPack(Studio studio, SwapBaseline B, SwapPlan plan, PackEdit pack, Dictionary<string, object?> gameComps, List<object?> setEntries,
                               Dictionary<string, object?>? sCs, string? csWhy, Dictionary<string, byte[]> sFiles, HashSet<string> finalBones,
                               List<RawBone> tb, List<RawBone> sb, List<string> eventCloth, byte[] sModel, byte[] tModel, List<string> sourceMaterials)
    {
        string player = plan.TargetActor, F = plan.Fmdb, project = plan.ModelProject;
        var kind = plan.Kind!.Value;
        string Ref(Dictionary<string, object?> comps, string key) => ResourcePaths.Member((string)comps[key]!);
        if (sCs == null) plan.Notes.Add($"The character has no cloth/helper-bone settings ({csWhy}); the player gets none (Link's cloth is removed: it would drive bones she doesn't have).");
        var charMaterials = sourceMaterials.Select(m => plan.MaterialRenames.GetValueOrDefault(m, m)).ToList();

        var files = pack.Files;
        var game = pack.Game;
        var actorKey = ResourcePaths.ActorParamMember(player);
        var actorDoc = Clone(Doc(game, actorKey) ?? Doc(files, actorKey) ?? throw new InvalidDataException($"{pack.RomfsPath} has no {actorKey}"));
        if (actorDoc.GetValueOrDefault("Components") is not Dictionary<string, object?> comps) actorDoc["Components"] = comps = new Dictionary<string, object?>(StringComparer.Ordinal);
        string mi = $"Component/ModelInfo/{F}.engine__component__ModelInfo.bgyml", ap = $"Component/AnimationParam/{F}.engine__component__AnimationParam.bgyml";
        string ph = $"Component/Physics/{F}.engine__component__PhysicsParam.bgyml", cs = $"Phive/ControllerSetParam/{F}.phive__ControllerSetParam.bgyml";
        string eu = $"Component/EquipmentUserParam/{F}.game__component__EquipmentUserParam.bgyml";

        var miDoc = Clone(Doc(game, Ref(gameComps, "ModelInfoRef"))!);
        miDoc["FmdbName"] = F; miDoc["ModelProjectName"] = project;
        var apDoc = Clone(Doc(game, Ref(gameComps, "AnimationRef"))!);
        apDoc["AnimationResources"] = setEntries;
        var phSrc = Ref(gameComps, "PhysicsRef");
        var phDoc = Clone(Doc(game, phSrc)!);
        string playerCsPath = ResourcePaths.Member((string)(Merged(game, phSrc)!["ControllerSetPath"])!);
        phDoc["ControllerSetPath"] = ResourcePaths.WorkRef(cs);
        var csDoc = Clone(Doc(game, playerCsPath) ?? throw new InvalidDataException($"{pack.RomfsPath} has no {playerCsPath}"));
        ApplyCharacterCloth(plan.Notes, plan.Warnings, csDoc, sCs, files, sFiles, finalBones, $"{player}'s", plan.LinkOnLink);
        OwnCloth(B, plan, csDoc, files, pack.Before, calm: !plan.LinkOnLink);   // a Link's cloth is made for the player
        // Link's switches (his events turn his sleeve, hood and skirt cloth off in some poses) onto her cloth
        if (Merged(game, playerCsPath) is { } linkCs) MapSwitches(plan, linkCs, game, sCs, sFiles, csDoc, files, pack.Before, tb, sb, eventCloth);

        Put(files, mi, miDoc, pack.Before); Put(files, ap, apDoc, pack.Before); Put(files, ph, phDoc, pack.Before); Put(files, cs, csDoc, pack.Before);
        comps["ModelInfoRef"] = ResourcePaths.PackRef(mi); comps["AnimationRef"] = ResourcePaths.PackRef(ap); comps["PhysicsRef"] = ResourcePaths.PackRef(ph);

        // size: measured and reported; the player gets no RetargetScale (one an earlier swap wrote is taken out)
        var sizeClips = PlanSize(B, plan, pack, player, comps, sModel, tModel, PlayerScales, out float herPelvis, out float linkPelvis, out double factor);
        if (SwapSize.Needs(plan.Size!.Ratio)) plan.Notes.Add(plan.LinkOnLink
            ? $"He is {plan.Size.Ratio:0.00} times the pelvis height of the Link he replaces: the game fits the animations to his height by itself, so nothing is scaled."
            : $"She is {(plan.Size.Ratio > 1 ? "taller" : "smaller")} than Link ({plan.Size.Ratio:0.00} times his pelvis height): the game fits his animations to her height by itself (checked in game), so nothing is scaled. Cutscenes are fitted to her size by the swap.");

        Dictionary<string, object?>? euDoc = null;
        if (kind == PlayerKind.Adult && gameComps.ContainsKey("EquipmentUserRef"))
        {
            euDoc = EquipmentUser(Doc(game, Ref(gameComps, "EquipmentUserRef"))!, charMaterials, plan.LinkOnLink);
            Put(files, eu, euDoc, pack.Before);
            comps["EquipmentUserRef"] = ResourcePaths.PackRef(eu);
        }
        Put(files, actorKey, actorDoc, pack.Before);
        plan.Add(pack.RomfsPath, $"{pack.Before.Count} members kept; {files.Count - pack.Before.Count} added ({F} ModelInfo, AnimationParam, Physics, ControllerSet{(euDoc != null ? ", EquipmentUserParam" : "")} and the character's cloth/helper members); ActorParam points at them", false,
            new SwapSource.Built(pack.Write()));

        // ---- the inventory player
        string pouch = plan.Pouch!;
        string pouchPackPath = ResourcePaths.ActorPack(pouch);
        if (B.Exists(pouchPackPath))
        {
            var pp = B.Pack(pouchPackPath);
            var pFiles = pp.Files;
            var pActorKey = ResourcePaths.ActorParamMember(pouch);
            var pActor = Clone(Doc(pp.Game, pActorKey) ?? Doc(pFiles, pActorKey)!);
            if (pActor.GetValueOrDefault("Components") is not Dictionary<string, object?> pComps) pActor["Components"] = pComps = new Dictionary<string, object?>(StringComparer.Ordinal);
            var gpComps = (Dictionary<string, object?>)Merged(pp.Game, pActorKey)!["Components"]!;
            var pMi = Clone(Doc(pp.Game, Ref(gpComps, "ModelInfoRef")) ?? miDoc);
            pMi["FmdbName"] = F; pMi["ModelProjectName"] = project;
            Put(pFiles, mi, pMi, pp.Before); Put(pFiles, ap, apDoc, pp.Before);
            pComps["ModelInfoRef"] = ResourcePaths.PackRef(mi); pComps["AnimationRef"] = ResourcePaths.PackRef(ap);
            var (gpRs, gpRsDoc) = GameRetargetScale(pp, pouch);
            SwapSize.Apply(PlayerScales, pFiles, pp.Before, pComps, pp.Game, gpRs, sizeClips, herPelvis, linkPelvis, gpRsDoc, factor, F);
            // its ControllerSet (in place: only the inventory player uses it)
            string pPh = Ref(gpComps, "PhysicsRef");
            if (Merged(pp.Game, pPh)?.GetValueOrDefault("ControllerSetPath") is string pCsRef)
            {
                string pCs = ResourcePaths.Member(pCsRef);
                var pCsDoc = Clone(Doc(pp.Game, pCs)!);
                ApplyCharacterCloth(plan.Notes, plan.Warnings, pCsDoc, sCs, pFiles, sFiles, finalBones, $"{pouch}'s", plan.LinkOnLink);
                OwnCloth(B, plan, pCsDoc, pFiles, pp.Before, calm: false);   // the same model: her turned bones' settings (no calmer cloth)
                Put(pFiles, pCs, pCsDoc, pp.Before);
            }
            if (euDoc != null && gpComps.TryGetValue("EquipmentUserRef", out var pEuRef) && pEuRef is string pe)
            {
                Put(pFiles, eu, euDoc, pp.Before);
                var pEu = Clone(Doc(pp.Game, ResourcePaths.Member(pe))!);
                if (pEu.GetValueOrDefault("$parent") is string par && par.Contains($"/{player}.", StringComparison.Ordinal))
                {
                    pEu["$parent"] = ResourcePaths.WorkRef(eu);
                    Put(pFiles, ResourcePaths.Member(pe), pEu, pp.Before);
                }
            }
            // its sequence file: a copy of the shared Player_Pouch one (the game's) with her face clips
            if (plan.FaceClips.Count > 0 && gpComps.GetValueOrDefault("ASRef") is string pAs && ResourcePaths.SequenceStem(pAs) is { } stem)
            {
                string src = ResourcePaths.Sequence(stem);           // AS/Player_Pouch.root.asb.zs
                if (B.Game(src) is { } pasb)
                {
                    var patched = AsbClipPatch.Apply(pasb, plan.FaceClips, plan.PouchSequenceName + ".root");
                    string dst = ResourcePaths.Sequence(plan.PouchSequenceName);
                    plan.Add(dst, $"copy of {src} (renamed) with {patched.NodesChanged} face nodes playing her clips", true, new SwapSource.Built(patched.Data));
                    pComps["ASRef"] = ResourcePaths.SequenceRef(plan.PouchSequenceName);
                    string ev = ResourcePaths.SequenceEvents(stem);
                    if (B.Exists(ev)) plan.Add(ResourcePaths.SequenceEvents(plan.PouchSequenceName), $"copy of {ev}", true, new SwapSource.Copied(ev));
                }
            }
            Put(pFiles, pActorKey, pActor, pp.Before);
            plan.Add(pouchPackPath, $"{pp.Before.Count} members kept; {pFiles.Count - pp.Before.Count} added; ActorParam, ControllerSet{(euDoc != null ? ", EquipmentUserParam" : "")} edited", false,
                new SwapSource.Built(pp.Write()));
        }
        else plan.Warnings.Add($"No {pouchPackPath}: the inventory screen keeps showing Link.");

        // ---- the player's sequence file (the game's, with her face clips; or the game's own put back)
        string asPath = ResourcePaths.Sequence(player);
        if (B.Game(asPath) is { } asGame)
        {
            if (plan.FaceClips.Count > 0)
            {
                var patched = AsbClipPatch.Apply(asGame, plan.FaceClips);
                plan.Add(asPath, $"{patched.NodesChanged} face nodes ({patched.ByClip.Count} of Link's face clips) play her face clips", false, new SwapSource.Built(patched.Data));
            }
            else if (B.Files.Mod(asPath) is { } asOld && !asOld.AsSpan().SequenceEqual(asGame))
                plan.Add(asPath, "the game's own (an earlier player swap had pointed its face nodes at that character's clips)", false, new SwapSource.Built(asGame));
        }

        // ---- adult: the Goron and Zora tunics (her model with recoloured clothes, as Playable Malon does)
        if (kind != PlayerKind.Adult) return;
        string[] tunicArmors = ["Armor_Adult_Goron", "Armor_Adult_Zora"];
        // what takes the tunic's colour: the user's choice (TunicChoice), else her clothing (torso/skirt), or her body's
        // accent when she has almost no clothing (PlayerTunics.Select)
        var choice = plan.Options.Tunics ?? TunicChoice.Default;
        var pick = PlayerTunics.Select(sModel, choice, plan.SourcePreview, n => B.Current(ResourcePaths.Texture(n)));
        // Link's own tunics leave his boots, belts and feather as they are
        if (plan.LinkOnLink && choice.Materials == null)
            pick = pick with { Clothing = pick.Clothing.Where(t => !t.Contains("Leather", StringComparison.Ordinal) && !t.Contains("Feather", StringComparison.Ordinal)).ToList() };
        var armors = tunicArmors.Where(a => B.Exists(ResourcePaths.ActorPack(a))).ToList();
        plan.KokiriLook = PlayerTunics.Kokiri(F, pick, choice);
        plan.Tunics.AddRange(PlayerTunics.Plan(F, pick, armors, choice, plan.KokiriLook));
        if (plan.Tunics.Count == 0)
            plan.Notes.Add(choice.Off ? pick.Why : "Goron and Zora tunics: the model has no clothing texture of its own to recolour, so both tunics show her usual colours.");
        else if (!choice.IsDefault || pick.Accent.Count > 0 || pick.Clothing.Any(t => t.Contains("CmnTex", StringComparison.Ordinal))) plan.Notes.Add(pick.Why);
        static string What(PlayerTunics.Tunic t, string from) => t.Parts.GetValueOrDefault(from) switch
        {
            PlayerTunics.Part.Accent => "her body's accent (the saturated markings) turned to",
            PlayerTunics.Part.Eyes => "her iris recoloured to",
            _ => "her clothing texture recoloured to",
        };
        if (plan.KokiriLook is { } k)
            foreach (var (from, tex) in k.Textures) plan.Add(ResourcePaths.Texture(tex), $"{What(k, from)} Link's Kokiri tunic (the Kokiri tint option; the player model uses it)", true, new SwapSource.TunicTexture(k, from, tex));
        foreach (var t in plan.Tunics)
        {
            plan.Add(ResourcePaths.Model(project, t.Fmdb), $"the {t.Variant} tunic: the player model with its clothes in {t.Variant} colours", true, new SwapSource.TunicModel(t));
            foreach (var (from, tex) in t.Textures) plan.Add(ResourcePaths.Texture(tex), $"{What(t, from)} Link's {t.Variant} tunic", true, new SwapSource.TunicTexture(t, from, tex));
        }
        foreach (var armor in tunicArmors)
        {
            string apath = ResourcePaths.ActorPack(armor);
            if (!B.Exists(apath)) continue;
            var arm = B.Pack(apath);
            var ac = Merged(arm.Game, ResourcePaths.ActorParamMember(armor))?["Components"] as Dictionary<string, object?>;
            if (ac?.GetValueOrDefault("ModelInfoRef") is not string amr) continue;
            var amDoc = Clone(Doc(arm.Game, ResourcePaths.Member(amr))!);
            var tunic = plan.Tunics.FirstOrDefault(t => t.Armor == armor);
            amDoc["FmdbName"] = tunic?.Fmdb ?? F; amDoc["ModelProjectName"] = project;
            Put(arm.Files, ResourcePaths.Member(amr), amDoc, arm.Before);
            plan.Add(apath, tunic != null ? $"the tunic shows {tunic.Fmdb} (her model in {tunic.Variant} colours) instead of Link's {armor}" : $"the tunic shows the character's model ({plan.NewModel}) instead of Link's {armor}", false,
                new SwapSource.Built(arm.Write()));
        }
        plan.Notes.Add("Goron and Zora tunics show her own model with her clothes recoloured to the tunic's colour. Her player EquipmentUserParam hides all of her body's materials while a tunic is worn (group G_Body), so the tunic copy replaces it instead of doubling it. Gauntlets and boots still show Link's models.");
    }

    /// The player's EquipmentUserParam with the character's materials in G_Body: what a body armour (Goron, Zora
    /// tunic) hides while it is worn. The tunics show her own model, so her body hides whole instead of doubling.
    /// <paramref name="once"/> (a Link on a Link): materials the other groups name too are taken out of those.
    static Dictionary<string, object?> EquipmentUser(Dictionary<string, object?> playerDoc, List<string> materials, bool once)
    {
        var d = Clone(playerDoc);
        var list = d.GetValueOrDefault("HiddenMaterialGroupList") as List<object?> ?? [];
        var body = list.OfType<Dictionary<string, object?>>().FirstOrDefault(g => g.GetValueOrDefault("GroupName") as string == "G_Body");
        if (body == null) { body = new Dictionary<string, object?>(StringComparer.Ordinal) { ["GroupName"] = "G_Body" }; list.Insert(0, body); }
        if (once)
            foreach (var g in list.OfType<Dictionary<string, object?>>())
                if (g.GetValueOrDefault("MaterialNameList") is List<object?> names) names.RemoveAll(m => m is string s && materials.Contains(s));
        body["MaterialNameList"] = materials.Select(m => (object?)m).ToList();
        d["HiddenMaterialGroupList"] = list;
        return d;
    }

    /// The character's helper bone settings and cloth files as the new model needs them, in place in the ControllerSet
    /// <paramref name="cs"/> (its members in <paramref name="files"/>):
    ///  * bones given the target's axes (<see cref="SwapPlan.AxisTurns"/>): each helper bone document that names one is
    ///    re-expressed in the new frames (<see cref="SwapAxes.Helper"/>) under the model's name, and each cloth file whose
    ///    skeleton holds one is re-framed (<see cref="SwapAxes.Cloth"/>), so both measure and drive what they did;
    ///  * <paramref name="calm"/> (the player): cloth that swings far gets calmer (<see cref="PlayerCloth"/>), as Playable
    ///    Malon does for adult Malon's dress.
    /// A changed cloth file is a copy named after the new model with a ClothParam of its own pointing at it; files that
    /// need neither stay the character's own.
    static void OwnCloth(SwapBaseline B, SwapPlan plan, Dictionary<string, object?> cs, Dictionary<string, byte[]> files, Dictionary<string, byte[]> template, bool calm)
    {
        var f = plan.AxisFrames;
        if (f != null && cs.GetValueOrDefault("HelperBoneList") is List<object?> helpers)
        {
            var hs = helpers.OfType<Dictionary<string, object?>>().Where(e => e.GetValueOrDefault("FilePath") is string).ToList();
            for (int i = 0; i < hs.Count; i++)
            {
                string member = ResourcePaths.Member((string)hs[i]["FilePath"]!);
                if (Merged(files, member) is not { } doc || SwapAxes.Helper(doc, f, out int n) is not { } d) continue;
                d.Remove("$parent");
                string name = $"Phive/HelperBoneParam/{plan.Fmdb}{(hs.Count > 1 ? $"_{i}" : "")}.phive__HelperBoneParam.bgyml";
                Put(files, name, d, template);
                hs[i]["FilePath"] = ResourcePaths.WorkRef(name);
                string note = $"helper bones: {name} is {member} with its {n} entries on the turned bones re-expressed in their new axes (they measure and move what they did)";
                if (!plan.Notes.Contains(note)) plan.Notes.Add(note);
            }
        }

        if (cs.GetValueOrDefault("ClothList") is not List<object?> list) return;
        var entries = list.OfType<Dictionary<string, object?>>().Where(e => e.GetValueOrDefault("Path") is string).ToList();
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            string path = (string)e["Path"]!;                                   // Work/Phive/Cloth/X.phcl
            if (ResourcePaths.ClothName(path) is not { } x || path != ResourcePaths.ClothRef(x)) continue;
            string src = ResourcePaths.Cloth(x);                                // the file the game loads for it
            if (B.Current(src) is not { } bphcl) { plan.Warnings.Add($"{src} not found: the cloth is used as it is"); continue; }
            var what = new List<string>();
            byte[] bytes = bphcl;
            if (f != null && plan.SourcePreview != null)
                try
                {
                    if (SwapAxes.Cloth(bytes, plan.SourcePreview, f, out var r) is { } re)
                    { bytes = re; what.Add($"{r!.Reframed.Count} bone(s) re-framed for the turned axes ({r.MatricesPatched} skin/collidable matrices, {r.PositionsPatched} bone-space positions, {r.PosesPatched} pose entries)"); }
                }
                catch (Exception ex) { plan.Warnings.Add($"{src}: couldn't be re-framed for the turned bone axes ({ex.Message}); its cloth may hang off those bones"); }
            List<PlayerCloth.Set>? changed = null;
            if (calm && PlayerCloth.Calmer(bytes, out var ch) is { } c) { bytes = c; changed = ch; }
            // the player's long dresses: tuned for Link's runs, rolls and jumps (PlayerDress; hair and short skirts untouched)
            if (calm && plan.Options.TuneDresses && plan.SourcePreview != null)
                try
                {
                    if (PlayerDress.Tune(bytes, plan.SourcePreview, out var dress, Check.DressChoice.For(bytes, plan, B)) is { } tuned)
                    {
                        bytes = tuned;
                        what.AddRange(dress.Select(d => $"{d.Mesh} tuned for the player (local range {d.RangeBefore * 100:0.#} -> {d.RangeAfter * 100:0.#} cm at full stiffness, collision ball {d.BallBefore * 100:0.#} -> {d.BallAfter * 100:0.#} cm, links {d.LinkBefore:0.##} -> {d.LinkAfter:0.##}, damping {d.DampBefore:0.###} -> {PlayerDress.Default.Damping:0.##}/s, air density {d.DensityBefore:0.##} -> {d.DensityAfter:0.##} kg/m2{(d.ThighFollowers > 0 ? $", {d.ThighFollowers} particles following the thighs so the knees stay inside" : "")})"));
                    }
                }
                catch (Exception ex) { plan.Warnings.Add($"{src}: the long dress couldn't be tuned for the player ({ex.Message}); it moves as the NPC's does"); }
            if (what.Count == 0 && changed == null) continue;
            string y = entries.Count == 1 ? plan.Fmdb : $"{plan.Fmdb}_{i}";
            // the inventory player's copy differs from the player's when only the player's is calmer
            if (plan.Files.FirstOrDefault(p => p.RomfsPath == ResourcePaths.Cloth(y)) is { Source: SwapSource.Built prev } && !prev.Plain.AsSpan().SequenceEqual(bytes)) y += "_Inventory";
            string dst = ResourcePaths.Cloth(y);
            bool onlyCalm = what.Count == 0;
            if (changed != null) what.Add($"{changed.Count} loose part(s) held closer to the body (largest swing {string.Join(", ", changed.Select(s => $"{s.Largest:0.00}"))} m -> {PlayerCloth.Calm:0.00} m)");
            if (!plan.Files.Any(p => p.RomfsPath == dst))
                plan.Add(dst, $"copy of {src} with {string.Join("; ", what)}", true, new SwapSource.Built(bytes));
            e["Path"] = ResourcePaths.ClothRef(y);
            // the ClothParam naming that file's .hkt gets a copy pointing at the new one
            string hkt = ResourcePaths.ClothRef(x, ".hkt");
            if (cs.GetValueOrDefault("Cloth") is List<object?> cloth)
                foreach (var cp in cloth.OfType<Dictionary<string, object?>>())
                {
                    if (cp.GetValueOrDefault("FilePath") is not string fp) continue;
                    string member = ResourcePaths.Member(fp);
                    if (Merged(files, member)?.GetValueOrDefault("HktPath") as string != hkt || Doc(files, member) is not { } doc) continue;
                    var copy = Clone(doc);
                    copy["HktPath"] = ResourcePaths.ClothRef(y, ".hkt");
                    string clothParam = ResourcePaths.ClothParamMember(y);
                    Put(files, clothParam, copy, template);
                    cp["FilePath"] = ResourcePaths.WorkRef(clothParam);
                }
            if (onlyCalm)
                plan.Notes.Add($"cloth: the player uses {y}, a calmer copy of {x} (so it doesn't swing through her legs when running and fighting, as Playable Malon does); the inventory screen keeps {x}");
            else
                plan.Notes.Add($"cloth: {(calm ? "the player" : plan.IsPlayer ? "the inventory player" : plan.TargetActor)} uses {y}, a copy of {x} with {string.Join("; ", what)}");
        }
    }
}
