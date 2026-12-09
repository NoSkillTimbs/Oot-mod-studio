using System.Buffers.Binary;
using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Write;
using OotModStudio.Mods;
using OotModStudio.Restbl;

namespace OotModStudio.Import.Swap;

/// A playable character's model and cloth fitted to Link's motion and to the game's player rendering: the fixes the
/// play-as tests proved in game (2026-11-17/18, the user's runs on Lichii, Hookshot and the patched Longshot,
/// confirmed "playablemalontunic works" on test build v7). Run on a whole set of a character's files (the main player
/// model, its tunic models, its cloth), because the fixes need each other: the legwear takes the body's weights. The
/// cloth files are passed along but not changed.
///
/// WHAT AND WHY (each rule measured on the model, numbers below are adult Malon's; every distance scales with the
/// character's leg length, ankle to waist, against hers, 0.879 m):
///  * Detail levels (LODs): Link's player models have exactly 3 on every shape; the game asks the player's model for a
///    level up to its own count, and a shape with more (the mod's head parts, taken from Malon's NPC model, had 4-9)
///    vanished in some cutscenes and camera zooms (the mod author's fix c53b0: "outfit model sometimes disappearing").
///    Main player models get at most 3; tunic models keep theirs (the game's Goron/Zora tunics have 9-10).
///  * Legwear follows the legs: a tight leg cover (Link's Mt_Inner material: tights, the Goron/Zora inner suit) takes
///    the body skin's bone weights from below the knee to the waist (0.36-1.00 m), so cloth and skin bend together at
///    hips and knees. Before, the tights kept Link's weights and the skin showed through at the seat and knees running.
///  * Seat clearance: the cover's seat and crotch (0.74-1.02 m, 4 cm fades; back-facing, or facing down within 12 cm
///    of the middle) moves 6 mm out along its normals (8 mm on the Goron tunic's inner, which sits tighter): a tucked
///    roll showed skin through the seat; the render test's visible skin fell 70-75%. A cover that already follows the
///    body's weights (fitted before, or made that way) is left as it is, seat included.
///  * Arm covers follow the arms (2026-11-26, <see cref="ArmCoverFit"/>): gauntlets, sleeves and suits lying over the
///    arm skin take its weights (the game's forearm twist and elbow helpers included) and keep 3 mm off it; adult
///    Malon's wrists showed through her gauntlets standing and her elbows through the Zora suit running.
///  * The hair is left as the character's own (2026-11-19, the user's in-game report on test build v8): the ponytail
///    rules this fit used to have (drift 3/6 cm, 2 x 4 solver, heavier tail, no collisions below the chest, weights
///    smoothed down the tail and the tuft rigid on the band's bone) made adult Malon's tuft "awkwardly locked in place
///    instead of hanging off the equipment like before". The user wants the ponytail to be "just an extension of how her
///    hair worked before": her original cloth (its own drift, collisions with the body and the sword and shield, solver
///    and links) and her original weights (the tuft on Ph_HairBack_9). The hair distortion the user saw on 11-18 started
///    with test build v3, the first build that changed the hair (weights spread over five bones), so none of these
///    rules is kept. Their code is in Backups\v1.5.2 - 2026-11-19 - before ponytail revert (SwapRebuild).
/// Everything else in the files stays byte for byte; a file that already fits is not changed (running it twice changes
/// nothing).
public static class PlayerFit
{
    /// <param name="Lods">the most detail levels a main player model's shape keeps (Link's: 3)</param>
    /// <param name="SeatPush">how far the leg cover's seat and crotch move out along their normals (m)</param>
    /// <param name="GoronSeatPush">the same for the Goron tunic's inner suit</param>
    /// <param name="ArmCovers">arm covers (gauntlets, sleeves) take the arm skin's weights (<see cref="ArmCoverFit"/>).
    /// OFF by default (port of 2026-11-26): the user hasn't confirmed it in game yet; a fit policy turns it on
    /// (<see cref="FitPolicy.ArmCovers"/>, the CLI's --arm-covers). Off, every file is as before byte for byte.</param>
    /// <param name="ArmClearance">how far out from the arm skin an arm cover is kept at least (m; 0: weights only)</param>
    public sealed record Settings(int Lods = 3, float SeatPush = 0.006f, float GoronSeatPush = 0.008f, bool LegWeights = true, bool Seat = true,
                                  bool ArmCovers = false, float ArmClearance = 0.003f);

    public static readonly Settings Default = new();

    /// Adult Malon's leg length (ankle to waist), what the measured distances are for.
    const float RefLeg = 0.879f;

    public sealed record Change(string File, string What);

    public sealed class Result
    {
        /// Changed files only (romfs path -> plain bytes).
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// Hair cloth files fitted over the equipment (<see cref="HairOverEquipment"/>): each one's own local ranges by
        /// mesh, to keep in the mod they are written into (<see cref="HairFitStore"/>).
        public Dictionary<string, Dictionary<string, float[]>> HairOwn { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<Change> Changes { get; } = [];
        public List<string> Warnings { get; } = [];
        public string Describe(string file) => string.Join("; ", Changes.Where(c => c.File.Equals(file, StringComparison.OrdinalIgnoreCase)).Select(c => c.What));
    }

    /// Which file is which: the main player model of an age, its tunic models (same skeleton names), its cloth files
    /// (found and passed along with the character; the fit leaves them as they are).
    public sealed record Character(string Model, IReadOnlyList<string> Tunics, IReadOnlyList<string> Cloth);

    // ------------------------------------------------------------------ finding the files

    /// The model name in a model path: "Model/Npc_Hylia_WN_Malon_Adult.Player_Malon_Adult.bfres.zs" -> "Player_Malon_Adult".
    public static string? ModelName(string romfsPath)
    {
        var m = Regex.Match(romfsPath.Replace('\\', '/'), @"^Model/[^/]+?\.([^/.]+)\.bfres(\.zs)?$", RegexOptions.IgnoreCase);
        return m.Success && !romfsPath.Contains(".anim.", StringComparison.OrdinalIgnoreCase) ? m.Groups[1].Value : null;
    }

    static string? ClothName(string romfsPath)
    {
        var m = Regex.Match(romfsPath.Replace('\\', '/'), @"^Phive/Cloth/([^/.]+)\.[^/]*bphcl$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    /// A mod's playable characters by file name: a main player model is a model named Player_*_Adult / Player_*_Child
    /// (or Link's own Player_Adult / Player_Child); its tunic models are named after it with a suffix
    /// (Player_Malon_Adult_Goron); its cloth files are named after it (Phive/Cloth/Player_Malon_Adult.*.bphcl).
    /// One Link's model on the other isn't listed (<see cref="ModelSwap.IsLinkOnLink"/>): nothing is fitted to it.
    public static List<Character> Characters(IEnumerable<string> romfsPaths)
    {
        var paths = romfsPaths.Select(p => p.Replace('\\', '/')).ToList();
        var models = paths.Select(p => (Path: p, Name: ModelName(p))).Where(x => x.Name != null).ToList();
        var res = new List<Character>();
        foreach (var (path, name) in models)
        {
            if (!Regex.IsMatch(name!, @"^Player_(.+_)?(Adult|Child)$") || ModelSwap.IsLinkOnLink(path)) continue;
            var tunics = models.Where(x => x.Name!.StartsWith(name + "_", StringComparison.Ordinal)).Select(x => x.Path).ToList();
            var cloth = paths.Where(p => ClothName(p) is { } c && (c == name || c.StartsWith(name + "_", StringComparison.Ordinal))).ToList();
            res.Add(new Character(path, tunics, cloth));
        }
        return res;
    }

    // ------------------------------------------------------------------ fitting

    /// Fits every character found in <paramref name="files"/> (romfs path -> plain bytes). Only changed files are returned.
    public static Result Fit(IReadOnlyDictionary<string, byte[]> files, IReadOnlyList<Character>? characters = null, Settings? settings = null)
    {
        var s = settings ?? Default;
        var res = new Result();
        foreach (var ch in characters ?? Characters(files.Keys))
        {
            try { FitCharacter(files, ch, s, res); }
            catch (Exception e) { res.Warnings.Add(NotFitted(ch.Model, e.Message, "left")); }
        }
        return res;
    }

    /// The warning for a model the fit couldn't be worked out for (warnings audit 1.5.3, the deferred sites): which
    /// model, why, that it is used as it is (<paramref name="how"/>: "left", "written", "imported"), what the fit
    /// would have done, and what that can look like in game. (Was "{model}: not fitted for the player ({why})".)
    internal static string NotFitted(string model, string why, string how) =>
        $"{model} couldn't be fitted for the player ({why}); it's {how} without the fit (detail levels, legwear), so parts of it may vanish in some cutscenes and skin may show through tight legwear.";

    static void FitCharacter(IReadOnlyDictionary<string, byte[]> files, Character ch, Settings s, Result res)
    {
        if (!files.TryGetValue(ch.Model, out var mainBytes)) return;
        var main = new RawModel(mainBytes.ToArray());
        var sk = Heights.Of(main);
        var changedModels = new Dictionary<string, RawModel>(StringComparer.OrdinalIgnoreCase);

        // detail levels
        int cut = main.CapLods(s.Lods);
        if (cut > 0) { changedModels[ch.Model] = main; res.Changes.Add(new(ch.Model, $"{cut} shape(s) cut to {s.Lods} detail levels like Link's model (more made them vanish in some cutscenes and camera zooms)")); }

        // legwear
        if (sk != null && (s.LegWeights || s.Seat) && SkinShape(main, sk) is { } skin)
        {
            var body = new BodySurface(main, skin, sk);
            foreach (var path in new[] { ch.Model }.Concat(ch.Tunics))
            {
                RawModel m;
                if (path.Equals(ch.Model, StringComparison.OrdinalIgnoreCase)) m = main;
                else if (files.TryGetValue(path, out var tb)) { m = new RawModel(tb.ToArray()); m.LearnAncestors(main); }
                else continue;
                bool goron = path.Contains("Goron", StringComparison.OrdinalIgnoreCase);
                foreach (var cover in m.Shapes.Where(x => x.Skin >= 2 && x.Name.Contains("Inner", StringComparison.Ordinal) && x != skin))
                {
                    if (!body.Covers(m, cover) || FollowsBody(body, m, cover, sk)) continue;
                    if (s.LegWeights && LegWeights(body, m, cover, sk) is var nw and > 0)
                    { changedModels[path] = m; res.Changes.Add(new(path, $"{cover.Name}: {nw} vertices take the body's weights from below the knee to the waist (the tights bend with the legs)")); }
                    float push = goron ? s.GoronSeatPush : s.SeatPush;
                    if (s.Seat && SeatPush(m, cover, sk, push) is var np and > 0)
                    { changedModels[path] = m; res.Changes.Add(new(path, $"{cover.Name}: {np} seat and crotch vertices moved {push * 1000:0} mm out (the skin no longer shows through in rolls)")); }
                }
            }
        }

        // arm covers
        if (s.ArmCovers && ArmCoverFit.Skin(main) is { } armSkin)
        {
            var arm = new ArmCoverFit(main, armSkin);
            foreach (var path in new[] { ch.Model }.Concat(ch.Tunics))
            {
                RawModel m;
                if (changedModels.TryGetValue(path, out var cm)) m = cm;
                else if (path.Equals(ch.Model, StringComparison.OrdinalIgnoreCase)) m = main;
                else if (files.TryGetValue(path, out var tb)) { m = new RawModel(tb.ToArray()); m.LearnAncestors(main); }
                else continue;
                foreach (var cover in arm.Covers(m))
                {
                    var (nw, np) = arm.Fit(m, cover, s.ArmClearance);
                    if (nw + np == 0) continue;
                    changedModels[path] = m;
                    res.Changes.Add(new(path, $"{cover.Name}: {nw} vertices over the arms take the arm skin's weights, twist helpers included" +
                                              (np > 0 ? $", {np} moved out to {s.ArmClearance * 1000:0} mm off the skin" : "") + " (the cover bends and twists with the arm, so the skin stays under it)"));
                }
            }
        }

        foreach (var (path, m) in changedModels) res.Files[path] = m.Data;
    }

    // ------------------------------------------------------------------ arm covers

    /// Arm covers follow the arms (2026-11-26, adult Malon's gauntlets "clip at the wrists standing, at the wrists and
    /// elbows running"): a cover is a shape (not the skin, hair or face) with at least <see cref="MinCover"/> vertices
    /// within <see cref="Reach"/> outside the arm skin between the shoulder and the wrist, found from the model, never
    /// by name. Its vertices there take the skin's weights at their closest skin point, the game's helper bones
    /// included (the forearm's twist helpers Ph_Wrist_Assist_A/B turn 72% / 33% of the wrist's twist in game, by the
    /// player's HelperBoneParam, so a cover on other bones than the skin under it parts from it whenever the hand
    /// turns). That is Link's own pattern: his gauntlet Glove_Arm_B and its metal plates are weighted to the same twist
    /// helpers as the forearm under them. Weights fade in over the arm's end at the shoulder (the skin's arm weight
    /// 50-80%) and out over the hand past the cuff (10-30% of the forearm beyond the wrist; the fingers keep the
    /// cover's own), and over the last centimetre of the reach.
    /// At the back of the elbow (within 4 cm of the elbow helper Ph_Elbow's rest) up to half the weight goes to that
    /// helper, as on Link's sleeve: the game moves it out to the bent elbow's corner, which a cover's long triangles
    /// would otherwise cut across (adult Malon's Zora sleeve: the elbow point through it running).
    /// Bones outside the shape's palette hand their weight to their nearest ancestor in it. A cover vertex mostly on
    /// bones the skin never uses (a sleeve's flare or cloth bones) is left alone. With a clearance, cover vertices
    /// closer to the skin than it, or sunk under it (the cover's outside only, never a lining or inner layer), move
    /// straight out from the skin to it (as the seat push does for the legwear).
    /// A cover that already follows the skin (90% of its full-strength vertices within 5%) is left as it is, so a
    /// second run changes nothing.
    internal sealed class ArmCoverFit
    {
        public const float Reach = 0.03f;
        public const int MinCover = 40;
        readonly RawModel _main;
        readonly RawModel.Shape _skin;
        readonly BodySurface _body;
        readonly bool[] _arm;
        readonly float[] _armW;
        readonly HashSet<string> _skinBones;
        readonly (Vector3 S, Vector3 E, Vector3 W)?[] _side = new (Vector3, Vector3, Vector3)?[2];

        /// The skin with the most vertices on the forearms (named Skin/Hand/Body, not Face/Eye/Inner), at least 200
        /// (Link's model has hands only: no arm skin, nothing to follow).
        public static RawModel.Shape? Skin(RawModel m)
        {
            var arm = ArmBones(m);
            RawModel.Shape? best = null; int bestN = 0;
            foreach (var sh in m.Shapes)
            {
                if (sh.Skin < 2 || !Regex.IsMatch(sh.Name, "Skin|Hand|Body") || Regex.IsMatch(sh.Name, "Face|Eye|Inner")) continue;
                if (m.Weights(sh) is not var (b, w) || m.Positions(sh) is not { } p) continue;
                int n = 0;
                for (int v = 0; v < sh.Vertices; v++)
                {
                    if (ArmWeight(b, w, v, sh.Skin, arm) < 0.5f) continue;
                    int e = m.Bone(p[v].X >= 0 ? "Arm_2_L" : "Arm_2_R"), wr = m.Bone(p[v].X >= 0 ? "Wrist_L" : "Wrist_R");
                    if (e < 0 || wr < 0) continue;
                    float t = Vector3.Dot(p[v] - m.World[e], m.World[wr] - m.World[e]) / Vector3.DistanceSquared(m.World[e], m.World[wr]);
                    if (t is > 0.2f and < 0.9f) n++;
                }
                if (n > bestN) { best = sh; bestN = n; }
            }
            return bestN >= 200 ? best : null;
        }

        static bool[] ArmBones(RawModel m)
        {
            var arm = new bool[m.BoneNames.Length];
            for (int i = 0; i < arm.Length; i++)
                for (int p = i; p >= 0 && p < arm.Length; p = m.Parent[p])
                {
                    if (m.BoneNames[p] is "Arm_1_L" or "Arm_1_R") { arm[i] = true; break; }
                    if (m.Parent[p] >= p) break;
                }
            return arm;
        }

        static float ArmWeight(int[] bones, float[] weights, int v, int sk, bool[] arm)
        {
            float a = 0;
            for (int k = 0; k < sk; k++) { int b = bones[v * sk + k]; if (b >= 0 && b < arm.Length && arm[b]) a += weights[v * sk + k]; }
            return a;
        }

        public ArmCoverFit(RawModel main, RawModel.Shape skin)
        {
            _main = main; _skin = skin;
            _arm = ArmBones(main);
            for (int s = 0; s < 2; s++)
            {
                string x = s == 0 ? "L" : "R";
                int a1 = main.Bone("Arm_1_" + x), a2 = main.Bone("Arm_2_" + x), w = main.Bone("Wrist_" + x);
                if (a1 >= 0 && a2 >= 0 && w >= 0) _side[s] = (main.World[a1], main.World[a2], main.World[w]);
            }
            var (bones, weights) = main.Weights(skin)!.Value;
            _armW = new float[skin.Vertices];
            _skinBones = new HashSet<string>(StringComparer.Ordinal);
            for (int v = 0; v < skin.Vertices; v++)
            {
                _armW[v] = ArmWeight(bones, weights, v, skin.Skin, _arm);
                for (int k = 0; k < skin.Skin; k++) if (weights[v * skin.Skin + k] > 0) _skinBones.Add(main.BoneNames[bones[v * skin.Skin + k]]);
            }
            // the whole skin: a cover point takes the arm only where the arm is the closest skin (not the side of the
            // chest next to it)
            _body = new BodySurface(main, skin, (_, _) => true, 0.02f);
        }

        /// Where a bind-pose point lies along its arm: 0 at the elbow, 1 at the wrist (beyond 1: the hand); on the upper
        /// arm below 0. NaN off the arms' sides.
        float Along(Vector3 p)
        {
            if (_side[p.X >= 0 ? 0 : 1] is not var (S, E, W)) return float.NaN;
            float lf = Vector3.DistanceSquared(E, W);
            float t = Vector3.Dot(p - E, W - E) / lf;
            if (t >= 0) return t;
            float lu = Vector3.DistanceSquared(S, E);
            return Vector3.Dot(p - E, E - S) / lu;   // negative over the upper arm
        }

        /// How much of a cover vertex the arm rule takes: past the wrist it fades out (100% to 10% of the forearm beyond the
        /// wrist, the glove's cuff, 0 at 30%), at the shoulder with the skin's arm weight (50-80%), over the reach's last centimetre.
        float Strength(Vector3 p, (int Tri, Vector3 Bary, Vector3 Point, float Distance) hit, float armW)
        {
            float t = Along(p);
            if (float.IsNaN(t)) return 0;
            float wrist = Math.Clamp((1.3f - t) / 0.2f, 0, 1);
            float shoulder = Math.Clamp((armW - 0.5f) / 0.3f, 0, 1);
            float reach = Math.Clamp((Reach - hit.Distance) / 0.01f, 0, 1);
            return wrist * shoulder * reach;
        }

        float ArmWeightAt(int tri, Vector3 bary) => _body.WeightsAt(tri, bary).Where(kv => _main.Bone(kv.Key) is var b and >= 0 && _arm[b]).Sum(kv => kv.Value);

        /// The cover vertices the rule reaches: (vertex, strength, hit). Outside the skin (or within 2 mm under it).
        List<(int V, float S, (int Tri, Vector3 Bary, Vector3 Point, float Distance) Hit)> Reached(RawModel m, RawModel.Shape sh)
        {
            var res = new List<(int, float, (int, Vector3, Vector3, float))>();
            var p = m.Positions(sh); if (p == null || m.Weights(sh) is not var (bones, weights)) return res;
            var n = m.Normals(sh);
            for (int v = 0; v < p.Length; v++)
            {
                if (_body.Nearest(p[v], Reach) is not { } hit) continue;
                // under the skin: only the cover's outside (facing out like the skin), not a lining or an inner layer
                var sn = _body.NormalAt(hit.Tri, hit.Bary);
                if (Vector3.Dot(sn, p[v] - hit.Point) < -0.002f && (n == null || Vector3.Dot(n[v], sn) < 0.5f)) continue;
                // a vertex on bones the skin never uses (a sleeve's flare, cloth) keeps them
                float mine = 0, all = 0;
                for (int k = 0; k < sh.Skin; k++) { float w = weights[v * sh.Skin + k]; if (w <= 0) continue; all += w; if (_skinBones.Contains(m.BoneNames[bones[v * sh.Skin + k]])) mine += w; }
                if (all <= 0 || mine < 0.9f * all) continue;
                float s = Strength(p[v], hit, ArmWeightAt(hit.Tri, hit.Bary));
                if (s > 0) res.Add((v, s, hit));
            }
            return res;
        }

        /// Why the rule takes a cover vertex or not (for tests and logs).
        internal string Explain(RawModel m, RawModel.Shape sh, int v)
        {
            var p = m.Positions(sh)![v];
            var (bones, weights) = m.Weights(sh)!.Value;
            var hit = _body.Nearest(p, 0.1f);
            string own = string.Join(" ", Enumerable.Range(0, sh.Skin).Where(k => weights[v * sh.Skin + k] > 0).Select(k => $"{m.BoneNames[bones[v * sh.Skin + k]]}={weights[v * sh.Skin + k]:0.00}{(_skinBones.Contains(m.BoneNames[bones[v * sh.Skin + k]]) ? "" : "(not skin)")}"));
            if (hit is not { } h) return $"v{v} {p}: no skin within 10 cm; own [{own}]";
            float dot = Vector3.Dot(_body.NormalAt(h.Tri, h.Bary), p - h.Point);
            return $"v{v} {p}: t {Along(p):0.00}, skin {h.Distance * 1000:0.0} mm away, {dot * 1000:0.0} mm out along its normal, arm weight there {ArmWeightAt(h.Tri, h.Bary):0.00}, strength {Strength(p, h, ArmWeightAt(h.Tri, h.Bary)):0.00}; own [{own}]; skin [{string.Join(" ", _body.WeightsAt(h.Tri, h.Bary).Select(kv => $"{kv.Key}={kv.Value:0.00}"))}]";
        }

        /// The model's arm covers: shapes (not the skin, not hair, face or eyes) with enough vertices over the arm skin.
        public List<RawModel.Shape> Covers(RawModel m) =>
            m.Shapes.Where(sh => sh.Skin >= 2 && !(m == _main && sh == _skin) && !Regex.IsMatch(sh.Name, "Hair|Face|Eye|Teeth|Brow|lash|Tongue|Mouth|Lip", RegexOptions.IgnoreCase)
                                  && Reached(m, sh).Count(x => x.S >= 0.999f) >= MinCover).ToList();

        /// The skin's weights at a hit as bones of <paramref name="m"/>'s shape palette (a bone outside it, or missing
        /// from the model, hands its weight to its nearest ancestor in it).
        Dictionary<int, float> SkinWeights(RawModel m, RawModel.Shape sh, int tri, Vector3 bary)
        {
            var pal = sh.Palette.ToHashSet();
            var res = new Dictionary<int, float>();
            foreach (var (bn, w) in _body.WeightsAt(tri, bary))
            {
                int b = m.BoneOrAncestor(bn);
                while (b >= 0 && pal.Count > 0 && !pal.Contains(b)) b = m.Parent[b] < b ? m.Parent[b] : -1;
                if (b >= 0) res[b] = res.GetValueOrDefault(b) + w;
            }
            return res;
        }

        /// The elbow helper (Ph_Elbow_L/R, in the shape's palette) and the share of it a cover point at the back of
        /// the elbow takes: <see cref="ElbowWeight"/> within 1.5 cm of the helper's rest, fading to none at 4 cm.
        (int? Bone, float W) ElbowShare(RawModel m, RawModel.Shape sh, Vector3 p)
        {
            int e = m.Bone(p.X >= 0 ? "Ph_Elbow_L" : "Ph_Elbow_R");
            int em = _main.Bone(p.X >= 0 ? "Ph_Elbow_L" : "Ph_Elbow_R");
            if (e < 0 || em < 0 || (sh.Palette.Length > 0 && !sh.Palette.Contains(e))) return (null, 0);
            float d = Vector3.Distance(p, _main.World[em]);
            return (e, ElbowWeight * Math.Clamp((0.04f - d) / 0.025f, 0, 1));
        }

        /// The most of a cover point's weight the elbow helper takes (Link's sleeve: up to about half at the elbow's tip).
        public const float ElbowWeight = 0.5f;

        /// Writes the cover's weights (and clearance). Returns (vertices re-weighted, vertices moved).
        public (int Weights, int Moved) Fit(RawModel m, RawModel.Shape sh, float clearance)
        {
            var reached = Reached(m, sh);
            if (reached.Count == 0 || m.Weights(sh) is not var (bones, weights)) return (0, 0);
            if (Follows(m, sh, reached, bones, weights)) return (0, 0);
            var targets = new Dictionary<int, List<(int Bone, float W)>>();
            var pAll = m.Positions(sh)!;
            foreach (var (v, s, hit) in reached)
            {
                var mine = new Dictionary<int, float>();
                for (int k = 0; k < sh.Skin; k++) if (weights[v * sh.Skin + k] > 0) mine[bones[v * sh.Skin + k]] = mine.GetValueOrDefault(bones[v * sh.Skin + k]) + weights[v * sh.Skin + k] * (1 - s);
                foreach (var (b, w) in SkinWeights(m, sh, hit.Tri, hit.Bary)) mine[b] = mine.GetValueOrDefault(b) + w * s;
                // the back of the elbow follows the game's elbow helper, as Link's sleeve does: Ph_Elbow moves out to the
                // corner of the bent elbow, where a cover's long triangles would otherwise cut across it
                if (ElbowShare(m, sh, pAll[v]) is ({ } eb, var ew and > 0))
                {
                    float keep = 1 - ew * s;
                    foreach (var k in mine.Keys.ToList()) mine[k] *= keep;
                    mine[eb] = mine.GetValueOrDefault(eb) + ew * s;
                }
                targets[v] = mine.Select(kv => (kv.Key, kv.Value)).ToList();
            }
            int nw = m.WriteWeights(sh, targets);
            int np = 0;
            if (clearance > 0 && m.CanWritePositions(sh) && m.Positions(sh) is { } p)
            {
                var moved = new Dictionary<int, Vector3>();
                foreach (var (v, s, hit) in reached)
                {
                    var n = _body.NormalAt(hit.Tri, hit.Bary);
                    float gap = Vector3.Dot(n, p[v] - hit.Point);
                    float d = (clearance - gap) * s;
                    if (d > 1e-5f) moved[v] = p[v] + n * d;
                }
                m.WritePositions(sh, moved);
                np = moved.Count;
            }
            return (nw, np);
        }

        /// 90% of the full-strength vertices carry the skin's weights (within 5%): fitted before, left as it is.
        bool Follows(RawModel m, RawModel.Shape sh, List<(int V, float S, (int Tri, Vector3 Bary, Vector3 Point, float Distance) Hit)> reached, int[] bones, float[] weights)
        {
            int full = 0, same = 0;
            foreach (var (v, s, hit) in reached)
            {
                if (s < 0.999f) continue;
                full++;
                var want = SkinWeights(m, sh, hit.Tri, hit.Bary);
                if (ElbowShare(m, sh, m.Positions(sh)![v]) is ({ } eb, var ew and > 0))
                {
                    foreach (var k in want.Keys.ToList()) want[k] *= 1 - ew;
                    want[eb] = want.GetValueOrDefault(eb) + ew;
                }
                var have = new Dictionary<int, float>();
                for (int k = 0; k < sh.Skin; k++) if (weights[v * sh.Skin + k] > 0) have[bones[v * sh.Skin + k]] = have.GetValueOrDefault(bones[v * sh.Skin + k]) + weights[v * sh.Skin + k];
                if (want.Keys.Union(have.Keys).Sum(b => MathF.Abs(want.GetValueOrDefault(b) - have.GetValueOrDefault(b))) <= 0.05f) same++;
            }
            return full > 0 && same >= 0.9f * full;
        }
    }

    // ------------------------------------------------------------------ the skeleton's heights

    /// Heights of the main body (bind pose, metres) and the scale of the measured distances.
    internal sealed record Heights(float Ankle, float Knee, float Hip, float Waist, float Chest, float Clavicle, float Scale)
    {
        public static Heights? Of(RawModel m)
        {
            float Y(params string[] names) { foreach (var n in names) if (m.Bone(n) is var i and >= 0) return m.World[i].Y; return float.NaN; }
            var h = new Heights(Y("Ankle_L", "Ankle_R"), Y("Leg_2_L", "Leg_2_R"), Y("Leg_1_L", "Leg_1_R"), Y("Waist", "Spine_1"), Y("Spine_2"), Y("Clavicle_L", "Clavicle_R", "Neck"), 1);
            if (new[] { h.Ankle, h.Knee, h.Hip, h.Waist, h.Chest, h.Clavicle }.Any(float.IsNaN) || !(h.Ankle < h.Knee && h.Knee < h.Hip && h.Hip <= h.Waist && h.Waist < h.Chest)) return null;
            return h with { Scale = (h.Waist - h.Ankle) / RefLeg };
        }
        /// The legwear band: from 31% of the shin below the knee to just above the waist (adult Malon 0.36-1.00 m).
        public float LegLo => Knee - 0.312f * (Knee - Ankle);
        public float LegHi => Waist + 0.012f * Scale;
        /// The seat band: from a third of the thigh below the hips to 3 cm above the waist (0.74-1.02 m).
        public float SeatLo => Hip - 0.316f * (Hip - Knee);
        public float SeatHi => Waist + 0.032f * Scale;
    }

    /// The body's skin: the skinned shape named for skin (Skin/Hand/Body, not the face) with the most vertices in the leg
    /// band, among those whose weights this reads (the legwear takes them). A skin whose weights are in a layout
    /// <see cref="RawModel.Weights"/> doesn't read (Saria's Fado_Body_Hands__Mt_Skin: 4 + 2 weights, the second pair
    /// in 2-wide columns) is not the body: the fit threw "Nullable object must have a value." on it (2026-11-26) and
    /// the model went without any of the fit; now the legwear step finds no body and the rest of the fit is made.
    static RawModel.Shape? SkinShape(RawModel m, Heights h)
    {
        RawModel.Shape? best = null; int bestN = 0;
        foreach (var sh in m.Shapes)
        {
            if (sh.Skin < 2 || !Regex.IsMatch(sh.Name, "Skin|Hand|Body") || Regex.IsMatch(sh.Name, "Face|Eye|Inner")) continue;
            if (m.Weights(sh) == null) continue;
            var p = m.Positions(sh); if (p == null) continue;
            int n = p.Count(v => v.Y > h.LegLo && v.Y < h.LegHi && MathF.Abs(v.X) < 0.22f * h.Scale);
            if (n > bestN) { best = sh; bestN = n; }
        }
        return bestN >= 500 ? best : null;
    }

    // ------------------------------------------------------------------ the body surface

    /// The skin's leg triangles with their weights (bone names) and normals, for nearest-point queries.
    sealed class BodySurface
    {
        readonly Vector3[] _p, _n; readonly int[] _tri; readonly List<(string Bone, float W)>[] _w;
        readonly Dictionary<(int, int, int), List<int>> _grid = [];
        readonly float _cell;
        readonly RawModel _model;

        public BodySurface(RawModel m, RawModel.Shape skin, Heights h)
            : this(m, skin, (_, v) => v.Y > h.LegLo - 0.06f * h.Scale && v.Y < h.LegHi + 0.04f * h.Scale && MathF.Abs(v.X) < 0.22f * h.Scale, 0.02f * h.Scale) { }

        /// The skin's triangles whose three vertices <paramref name="keep"/> accepts (vertex index, bind position).
        public BodySurface(RawModel m, RawModel.Shape skin, Func<int, Vector3, bool> keep, float cell)
        {
            _model = m;
            _p = m.Positions(skin)!; _n = m.Normals(skin) ?? new Vector3[_p.Length];
            var (bones, weights) = m.Weights(skin)!.Value;
            _w = new List<(string, float)>[_p.Length];
            for (int i = 0; i < _p.Length; i++)
            {
                if (!keep(i, _p[i])) continue;
                var l = new List<(string, float)>();
                for (int k = 0; k < skin.Skin; k++) if (weights[i * skin.Skin + k] > 0) l.Add((m.BoneNames[bones[i * skin.Skin + k]], weights[i * skin.Skin + k]));
                _w[i] = l;
            }
            var t = m.Triangles(skin);
            var tris = new List<int>();
            for (int k = 0; k + 2 < t.Length; k += 3) if (_w[t[k]] != null && _w[t[k + 1]] != null && _w[t[k + 2]] != null) tris.AddRange([t[k], t[k + 1], t[k + 2]]);
            _tri = tris.ToArray();
            _cell = cell;
            for (int k = 0; k < _tri.Length / 3; k++)
            {
                var c = (_p[_tri[3 * k]] + _p[_tri[3 * k + 1]] + _p[_tri[3 * k + 2]]) / 3;
                var key = Cell(c);
                if (!_grid.TryGetValue(key, out var l)) _grid[key] = l = [];
                l.Add(k);
            }
        }

        (int, int, int) Cell(Vector3 v) => ((int)MathF.Floor(v.X / _cell), (int)MathF.Floor(v.Y / _cell), (int)MathF.Floor(v.Z / _cell));

        /// The nearest skin point within <paramref name="reach"/>: its triangle and barycentric weights, or null.
        public (int Tri, Vector3 Bary, Vector3 Point, float Distance)? Nearest(Vector3 q, float reach)
        {
            int r = (int)MathF.Ceiling(reach / _cell) + 1;
            var (cx, cy, cz) = Cell(q);
            (int, Vector3, Vector3, float)? best = null;
            for (int x = cx - r; x <= cx + r; x++)
                for (int y = cy - r; y <= cy + r; y++)
                    for (int z = cz - r; z <= cz + r; z++)
                    {
                        if (!_grid.TryGetValue((x, y, z), out var l)) continue;
                        foreach (int k in l)
                        {
                            var (pt, bary) = Closest(q, _p[_tri[3 * k]], _p[_tri[3 * k + 1]], _p[_tri[3 * k + 2]]);
                            float d = Vector3.Distance(q, pt);
                            if (d <= reach && (best == null || d < best.Value.Item4)) best = (k, bary, pt, d);
                        }
                    }
            return best;
        }

        /// The skin's weights at a point of a triangle, by bone name.
        public Dictionary<string, float> WeightsAt(int tri, Vector3 bary)
        {
            var d = new Dictionary<string, float>(StringComparer.Ordinal);
            for (int j = 0; j < 3; j++)
                foreach (var (b, w) in _w[_tri[3 * tri + j]]) d[b] = d.GetValueOrDefault(b) + w * bary[j];
            return d;
        }

        /// The skin's (interpolated) outward normal at a point of a triangle.
        public Vector3 NormalAt(int tri, Vector3 bary)
        {
            var n = _n[_tri[3 * tri]] * bary.X + _n[_tri[3 * tri + 1]] * bary.Y + _n[_tri[3 * tri + 2]] * bary.Z;
            if (n.LengthSquared() < 1e-12f) n = Vector3.Cross(_p[_tri[3 * tri + 1]] - _p[_tri[3 * tri]], _p[_tri[3 * tri + 2]] - _p[_tri[3 * tri]]);
            return Vector3.Normalize(n);
        }

        /// Whether a shape is a tight leg cover: at least 200 of its vertices in the leg band lie within 3 cm of the skin.
        public bool Covers(RawModel m, RawModel.Shape sh)
        {
            var p = m.Positions(sh); if (p == null) return false;
            var h = Heights.Of(_model)!;
            int n = 0;
            foreach (var v in p)
                if (v.Y > h.LegLo && v.Y < h.LegHi && Nearest(v, 0.03f * h.Scale) != null && ++n >= 200) return true;
            return false;
        }

        static (Vector3 Point, Vector3 Bary) Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            // Ericson, Real-Time Collision Detection 5.1.5
            var ab = b - a; var ac = c - a; var ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return (a, new(1, 0, 0));
            var bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return (b, new(0, 1, 0));
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { float v = d1 / (d1 - d3); return (a + v * ab, new(1 - v, v, 0)); }
            var cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return (c, new(0, 0, 1));
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { float w = d2 / (d2 - d6); return (a + w * ac, new(1 - w, 0, w)); }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float w = (d4 - d3) / (d4 - d3 + (d5 - d6)); return (b + w * (c - b), new(0, 1 - w, w)); }
            float den = 1 / (va + vb + vc); float vv = vb * den, ww = vc * den;
            return (a + ab * vv + ac * ww, new(1 - vv - ww, vv, ww));
        }
    }

    // ------------------------------------------------------------------ legwear

    /// The cover's vertices in the leg band take the skin's weights (faded 4-5 cm at each end, only within 3 cm of the
    /// skin). Bones the cover's skeleton lacks hand their weight to their nearest ancestor it has; bones outside the
    /// shape's palette (or without a skinning matrix) are left out and the rest renormalised. Returns vertices written.
    static int LegWeights(BodySurface body, RawModel m, RawModel.Shape cover, Heights h)
    {
        var p = m.Positions(cover); if (p == null || m.Weights(cover) is not { } cw) return 0;
        var (bones, weights) = cw;
        int sk = cover.Skin;
        var targets = new Dictionary<int, List<(int Bone, float W)>>();
        for (int v = 0; v < p.Length; v++)
        {
            float y = p[v].Y;
            float s = Math.Clamp((y - h.LegLo) / (0.04f * h.Scale), 0, 1) * Math.Clamp((h.LegHi - y) / (0.05f * h.Scale), 0, 1);
            if (s <= 0 || body.Nearest(p[v], 0.03f * h.Scale) is not { } hit) continue;
            var mine = new Dictionary<int, float>();
            for (int k = 0; k < sk; k++) if (weights[v * sk + k] > 0) mine[bones[v * sk + k]] = mine.GetValueOrDefault(bones[v * sk + k]) + weights[v * sk + k] * (1 - s);
            foreach (var (bn, w) in body.WeightsAt(hit.Tri, hit.Bary))
            {
                int b = m.BoneOrAncestor(bn);
                if (b >= 0) mine[b] = mine.GetValueOrDefault(b) + w * s;
            }
            targets[v] = mine.Select(kv => (kv.Key, kv.Value)).ToList();
        }
        return m.WriteWeights(cover, targets);
    }

    /// Whether a cover already follows the body: 90% of its vertices fully inside the leg band (past the fades) within
    /// 3 cm of the skin carry the skin's weights there (within 5%).
    static bool FollowsBody(BodySurface body, RawModel m, RawModel.Shape cover, Heights h)
    {
        var p = m.Positions(cover); if (p == null || m.Weights(cover) is not { } cw) return false;
        var (bones, weights) = cw;
        int sk = cover.Skin, inBand = 0, same = 0;
        for (int v = 0; v < p.Length; v++)
        {
            if (p[v].Y < h.LegLo + 0.04f * h.Scale || p[v].Y > h.LegHi - 0.05f * h.Scale || body.Nearest(p[v], 0.03f * h.Scale) is not { } hit) continue;
            inBand++;
            var want = new Dictionary<int, float>();
            foreach (var (bn, w) in body.WeightsAt(hit.Tri, hit.Bary)) if (m.BoneOrAncestor(bn) is var b and >= 0) want[b] = want.GetValueOrDefault(b) + w;
            var have = new Dictionary<int, float>();
            for (int k = 0; k < sk; k++) if (weights[v * sk + k] > 0) have[bones[v * sk + k]] = have.GetValueOrDefault(bones[v * sk + k]) + weights[v * sk + k];
            if (want.Keys.Union(have.Keys).Sum(b => MathF.Abs(want.GetValueOrDefault(b) - have.GetValueOrDefault(b))) <= 0.05f) same++;
        }
        return inBand > 0 && same >= 0.9f * inBand;
    }

    /// The cover's seat and crotch vertices moved <paramref name="push"/> out along their normals, scaled by how much of
    /// the seat they are (the band's 4 cm fades; facing back, or facing down within 12 cm of the middle). Only _p0 of
    /// those vertices changes. Returns the vertices moved.
    static int SeatPush(RawModel m, RawModel.Shape cover, Heights h, float push)
    {
        var p = m.Positions(cover); var n = m.Normals(cover);
        if (p == null || n == null || !m.CanWritePositions(cover)) return 0;
        var moved = new Dictionary<int, Vector3>();
        float sc = h.Scale;
        for (int v = 0; v < p.Length; v++)
        {
            var q = p[v]; var nv = n[v];
            float band = Math.Clamp((q.Y - h.SeatLo) / (0.04f * sc), 0, 1) * Math.Clamp((h.SeatHi - q.Y) / (0.04f * sc), 0, 1);
            if (band <= 0) continue;
            float back = Math.Clamp(-nv.Z / 0.3f, 0, 1), down = Math.Clamp(-nv.Y / 0.3f, 0, 1) * Math.Clamp((0.12f * sc - MathF.Abs(q.X)) / (0.03f * sc), 0, 1);
            float d = push * band * Math.Max(back, down);
            if (d > 1e-6f) moved[v] = q + d * nv;
        }
        m.WritePositions(cover, moved);
        return moved.Count;
    }

    // ------------------------------------------------------------------ in the app

    /// The fitted files of an import's variant (romfs path -> plain bytes), or an empty result when it has no playable
    /// character or nothing to fit: the mod-package adapter of <see cref="PlayerFinish"/> (the package's files in; the
    /// import, ModInspector, writes <see cref="Result.Files"/> and keeps <see cref="Result.HairOwn"/>). Each playable
    /// character is finished on its own, its hair from its own cloth (Link's own model names too: HAIR-PKG). Kept per
    /// variant, the fit policy and the game dump: the import review and the import both ask, and a review made before
    /// the dump was set is not taken for one made after (B14).
    /// <param name="policy">the operation's fit policy (null: the app's settings, <see cref="FitPolicy.From"/>)</param>
    public static Result ForVariant(Studio studio, ModVariant v, FitPolicy? policy = null)
    {
        policy ??= FitPolicy.From(studio.Config);
        string key = CacheKey(studio.HasGame ? studio.DumpKey : null, v, policy);
        lock (Cache) if (Cache.TryGetValue(key, out var r)) return r;
        var res = new Result();
        var chars = Characters(v.Files);
        if (chars.Count > 0 && studio.HasGame)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in chars.SelectMany(c => new[] { c.Model }.Concat(c.Tunics).Concat(c.Cloth)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    var raw = File.ReadAllBytes(Path.Combine(v.RomfsDir, p.Replace('/', Path.DirectorySeparatorChar)));
                    files[p] = GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw;
                }
                catch (Exception e) { res.Warnings.Add(NotRead(p, e.Message)); }
            }
            // a romfs file of the package (plain), else null
            byte[]? Read(string p)
            {
                string f = Path.Combine(v.RomfsDir, p.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(f)) return null;
                var raw = File.ReadAllBytes(f);
                return GameData.IsZstd(raw) ? studio.Game.Decompress(raw, p) : raw;
            }
            byte[]? Game(string p) => ModdedRomfs.ReadGame(studio, p)?.Plain;
            foreach (var ch in chars)
            {
                if (ModelName(ch.Model) is not { } name) continue;
                string player = name.EndsWith("_Adult", StringComparison.Ordinal) ? "Player_Adult" : "Player_Child";
                var mine = files.Where(kv => kv.Key.Equals(ch.Model, StringComparison.OrdinalIgnoreCase) || ch.Tunics.Contains(kv.Key, StringComparer.OrdinalIgnoreCase) || ch.Cloth.Contains(kv.Key, StringComparer.OrdinalIgnoreCase))
                                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
                string? clothPath = ch.Cloth.FirstOrDefault(c => ClothName(c) == name && mine.ContainsKey(c));
                try
                {
                    var done = PlayerFinish.Run(new PlayerFinish.Inputs
                    {
                        Player = player, Character = ch, Files = mine,
                        Hair = clothPath == null ? null : new PlayerFinish.HairCloth(clothPath, PlayerFinish.ClothOrigin.ModsOwn),
                        Pack = clothPath == null ? null : Read(ResourcePaths.ActorPack(player)),
                        Current = p => Read(p) ?? Game(p), Game = Game, Policy = policy,
                    });
                    foreach (var p in done.Produced.Where(done.Files.ContainsKey)) res.Files[p] = done.Files[p];
                    res.Changes.AddRange(done.BodyChanges); res.Changes.AddRange(done.HairChanges);
                    res.Warnings.AddRange(done.Notes.Where(n => !n.StartsWith("hair over the equipment: ", StringComparison.Ordinal) || !n.Contains("so the hair rests on them", StringComparison.Ordinal)));
                    res.Warnings.AddRange(done.Warnings);
                    if (clothPath != null && done.Kept is { } k && done.Files.ContainsKey(clothPath)) res.HairOwn[clothPath] = new Dictionary<string, float[]>(k.Own, StringComparer.Ordinal);
                }
                catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or InvalidOperationException or NullReferenceException)
                { res.Warnings.Add($"{ch.Model}: the long hair couldn't be fitted over the equipment ({e.Message}); it's imported as it is, so it passes through the stowed shield and sword."); }
            }
        }
        lock (Cache) { if (Cache.Count > 8) Cache.Clear(); Cache[key] = res; }
        return res;
    }

    static readonly Dictionary<string, Result> Cache = new(StringComparer.Ordinal);

    /// What a variant's fit is kept under: the fit policy's part, the game dump (null: none set; B14: a review made
    /// before the dump was set is not taken for one after), the package's folder and its files with their times.
    internal static string CacheKey(string? dumpKey, ModVariant v, FitPolicy policy) =>
        policy.CacheKey + "|dump " + (dumpKey ?? "none") + "|" + v.RomfsDir + "|" + string.Join("|", v.Files.Select(f => { try { return f + File.GetLastWriteTimeUtc(Path.Combine(v.RomfsDir, f)).Ticks; } catch { return f; } }));

    /// The warning for a file of an import that couldn't be read for the fit (warnings audit 1.5.3): the file, why,
    /// and that the import goes on with it as it is. (Was "{file}: couldn't be read to fit it for the player ({why})".)
    internal static string NotRead(string file, string why) =>
        $"{file} couldn't be read to fit it for the player ({why}); it's imported as it is, without the fit (detail levels, legwear).";

    // (PlayerFit.Apply, the post-write fit, is gone: nothing called it since the swap fits in memory before writing;
    // architecture review 2026-11-26, DEAD. Every path finishes the player through PlayerFinish.)

    // ------------------------------------------------------------------ the model's bytes

    /// A decompressed BFRES 10 model read and written in place: shapes, skeleton, the vertex columns the fixes touch
    /// (_p0 f32x3, _n0 10_10_10_2, _i0/_i1 u8x4 or u16x4, _w0/_w1 unorm8x4 or unorm16x4) and the LOD count. Nothing
    /// else is re-serialised; the file keeps its size.
    internal sealed class RawModel
    {
        public sealed class Shape
        {
            public required string Name { get; init; }
            public required int Header { get; init; }
            public required int Skin { get; init; }
            public required int[] Palette { get; init; }
            public required int Vertices { get; init; }
            public required int Stride { get; init; }
            public required int Base { get; init; }
            public required Dictionary<string, (int Format, int Offset, int Buffer)> Attributes { get; init; }
            public int BoneIndex { get; init; }
        }

        public byte[] Data { get; }
        readonly BfresImage _img;
        readonly int _gpu;
        public string[] BoneNames { get; }
        public int[] Parent { get; }
        public Vector3[] World { get; }
        readonly int[] _smoothToBone;
        readonly Dictionary<int, int> _boneToSmooth = [];
        public List<Shape> Shapes { get; } = [];

        public RawModel(byte[] plain)
        {
            Data = plain;
            _img = new BfresImage(plain);
            _gpu = (int)_img.Sections[1].Position;
            int fmdl = _img.Ptr(0x28), sk = _img.Ptr(fmdl + 24);
            uint flags = _img.U32(sk + 4);
            bool euler = (flags & 0x7000) == 0x1000;
            int arr = _img.Ptr(sk + 16), m2b = _img.Ptr(sk + 24);
            int nb = _img.U16(sk + 56), nsm = _img.U16(sk + 58);
            BoneNames = new string[nb]; Parent = new int[nb]; World = new Vector3[nb];
            var world = new Matrix4x4[nb];
            for (int i = 0; i < nb; i++)
            {
                int b = arr + i * 88;
                BoneNames[i] = _img.InlineString(_img.U64(b)) ?? $"#{i}";
                Parent[i] = (short)_img.U16(b + 34);
                var sc = new Vector3(F(b + 48), F(b + 52), F(b + 56));
                var tr = new Vector3(F(b + 76), F(b + 80), F(b + 84));
                Matrix4x4 r = euler
                    ? Matrix4x4.CreateRotationX(F(b + 60)) * Matrix4x4.CreateRotationY(F(b + 64)) * Matrix4x4.CreateRotationZ(F(b + 68))
                    : Matrix4x4.CreateFromQuaternion(new Quaternion(F(b + 60), F(b + 64), F(b + 68), F(b + 72)));
                // row vectors: scale, then rotate, then move; a child's local frame inside its parent's
                var local = Matrix4x4.CreateScale(sc) * r * Matrix4x4.CreateTranslation(tr);
                world[i] = Parent[i] >= 0 && Parent[i] < i ? local * world[Parent[i]] : local;
                World[i] = world[i].Translation;
            }
            _smoothToBone = new int[nsm];
            for (int k = 0; k < nsm; k++) { _smoothToBone[k] = _img.U16(m2b + 2 * k); _boneToSmooth.TryAdd(_smoothToBone[k], k); }

            int shs = _img.Ptr(fmdl + 40), vbs = _img.Ptr(fmdl + 32), nsh = _img.U16(fmdl + 106);
            for (int s = 0; s < nsh; s++)
            {
                int fs = shs + s * 96;
                int npal = _img.U16(fs + 88);
                var pal = new int[npal];
                int pp = npal > 0 ? _img.Ptr(fs + 32) : 0;
                for (int k = 0; k < npal; k++) pal[k] = _img.U16(pp + 2 * k);
                int fv = vbs + _img.U16(fs + 86) * 88;
                int at = _img.Ptr(fv + 8), nattr = Data[fv + 76];
                var attrs = new Dictionary<string, (int, int, int)>(StringComparer.Ordinal);
                for (int a = 0; a < nattr; a++)
                {
                    int fa = at + a * 16;
                    string? an = _img.InlineString(_img.U64(fa));
                    if (an != null) attrs[an] = ((Data[fa + 8] << 8) | Data[fa + 9], _img.U16(fa + 12), Data[fa + 14]);
                }
                Shapes.Add(new Shape
                {
                    Name = _img.InlineString(_img.U64(fs + 8)) ?? $"#{s}", Header = fs, Skin = Data[fs + 90], Palette = pal,
                    Vertices = (int)_img.U32(fv + 80), Stride = (int)_img.U32(_img.Ptr(fv + 56)), Base = _gpu + (int)_img.U32(fv + 72),
                    Attributes = attrs, BoneIndex = _img.U16(fs + 84),
                });
            }
        }

        float F(int o) => BinaryPrimitives.ReadSingleLittleEndian(Data.AsSpan(o));
        public int Bone(string name) => Array.IndexOf(BoneNames, name);

        /// A bone of this skeleton by name, or (for a bone only <paramref name="body"/>'s model has) its nearest ancestor this one has.
        public int BoneOrAncestor(string name) => Bone(name) is var i and >= 0 ? i : AncestorIn(name);
        int AncestorIn(string name) => _ancestors.TryGetValue(name, out var i) ? i : -1;
        readonly Dictionary<string, int> _ancestors = new(StringComparer.Ordinal);
        /// Names of the other model's bones this skeleton lacks, with the ancestor (in this skeleton) each hands its weight to.
        public void LearnAncestors(RawModel other)
        {
            for (int i = 0; i < other.BoneNames.Length; i++)
            {
                if (Bone(other.BoneNames[i]) >= 0) continue;
                int a = other.Parent[i];
                while (a >= 0 && Bone(other.BoneNames[a]) < 0) a = other.Parent[a];
                _ancestors[other.BoneNames[i]] = a >= 0 ? Bone(other.BoneNames[a]) : -1;
            }
        }

        /// The shape's LOD count (its mesh count).
        public int Lods(Shape s) => Data[s.Header + 91];

        /// Every shape with more than <paramref name="max"/> detail levels keeps its first <paramref name="max"/>.
        public int CapLods(int max)
        {
            int n = 0;
            foreach (var s in Shapes) if (Data[s.Header + 91] > max) { Data[s.Header + 91] = (byte)max; n++; }
            return n;
        }

        /// LOD0 triangles (vertex indices).
        public int[] Triangles(Shape s)
        {
            int me = _img.Ptr(s.Header + 24);
            uint ff = _img.U32(me + 40), c = _img.U32(me + 44), first = _img.U32(me + 48);
            int ib = _gpu + (int)_img.U32(me + 32);
            var res = new int[c];
            for (int i = 0; i < c; i++) res[i] = (int)((ff == 1 ? _img.U16(ib + 2 * i) : (int)_img.U32(ib + 4 * i)) + first);
            return res;
        }

        bool Plain(Shape s, string a, params int[] formats) => s.Attributes.TryGetValue(a, out var x) && x.Buffer == 0 && formats.Contains(x.Format);

        public bool CanWritePositions(Shape s) => s.Skin >= 2 && Plain(s, "_p0", 0x518);

        /// Bind-pose model-space positions (skinned shapes only), or null for a layout this doesn't read.
        public Vector3[]? Positions(Shape s)
        {
            if (s.Skin < 2 || !Plain(s, "_p0", 0x518, 0x515)) return null;
            var (fmt, off, _) = s.Attributes["_p0"];
            var p = new Vector3[s.Vertices];
            for (int v = 0; v < s.Vertices; v++)
            {
                int o = s.Base + v * s.Stride + off;
                p[v] = fmt == 0x518 ? new(F(o), F(o + 4), F(o + 8))
                    : new((float)BitConverter.UInt16BitsToHalf(_img.U16(o)), (float)BitConverter.UInt16BitsToHalf(_img.U16(o + 2)), (float)BitConverter.UInt16BitsToHalf(_img.U16(o + 4)));
            }
            return p;
        }

        public Vector3[]? Normals(Shape s)
        {
            if (s.Skin < 2 || !Plain(s, "_n0", 0x20e)) return null;
            int off = s.Attributes["_n0"].Offset;
            var n = new Vector3[s.Vertices];
            for (int v = 0; v < s.Vertices; v++)
            {
                uint x = _img.U32(s.Base + v * s.Stride + off);
                float C(int sh) { int c = (int)((x >> sh) & 1023); if (c > 511) c -= 1024; return Math.Max(c / 511f, -1); }
                var q = new Vector3(C(0), C(10), C(20));
                n[v] = q.LengthSquared() > 1e-12f ? Vector3.Normalize(q) : q;
            }
            return n;
        }

        public void WritePositions(Shape s, Dictionary<int, Vector3> moved)
        {
            int off = s.Attributes["_p0"].Offset;
            foreach (var (v, q) in moved)
            {
                int o = s.Base + v * s.Stride + off;
                BinaryPrimitives.WriteSingleLittleEndian(Data.AsSpan(o), q.X);
                BinaryPrimitives.WriteSingleLittleEndian(Data.AsSpan(o + 4), q.Y);
                BinaryPrimitives.WriteSingleLittleEndian(Data.AsSpan(o + 8), q.Z);
            }
        }

        (string[] I, string[] W)? Columns(Shape s)
        {
            var i = new[] { "_i0", "_i1" }.Where(s.Attributes.ContainsKey).ToArray();
            var w = new[] { "_w0", "_w1" }.Where(s.Attributes.ContainsKey).ToArray();
            if (i.Length == 0 || i.Any(k => !Plain(s, k, 0x30b, 0x315)) || w.Any(k => !Plain(s, k, 0x10b, 0x115))) return null;
            if (i.Length * 4 < s.Skin || w.Length * 4 < s.Skin) return null;   // an implied last weight: not written
            return (i, w);
        }

        /// Per vertex, Skin slots of (bone index, weight), or null for a layout this doesn't write.
        public (int[] Bones, float[] Weights)? Weights(Shape s)
        {
            if (s.Skin < 2 || Columns(s) is not var (ic, wc)) return null;
            var bones = new int[s.Vertices * s.Skin]; var weights = new float[s.Vertices * s.Skin];
            for (int v = 0; v < s.Vertices; v++)
            {
                int row = s.Base + v * s.Stride;
                for (int k = 0; k < s.Skin; k++)
                {
                    var (fi, oi, _) = s.Attributes[ic[k / 4]]; var (fw, ow, _) = s.Attributes[wc[k / 4]];
                    int smooth = fi == 0x315 ? _img.U16(row + oi + 2 * (k & 3)) : Data[row + oi + (k & 3)];
                    float w = fw == 0x115 ? _img.U16(row + ow + 2 * (k & 3)) / 65535f : Data[row + ow + (k & 3)] / 255f;
                    bones[v * s.Skin + k] = smooth < _smoothToBone.Length ? _smoothToBone[smooth] : 0;
                    weights[v * s.Skin + k] = w;
                }
            }
            return (bones, weights);
        }

        /// Writes new weights (bone index, any weight) for some vertices: the strongest Skin slots kept, bones outside the
        /// shape's palette or without a skinning matrix left out, renormalised, quantised so they sum exactly to one.
        /// A vertex whose stored weights would not change (within one quantisation step) is left byte for byte.
        /// Returns the vertices written.
        public int WriteWeights(Shape s, Dictionary<int, List<(int Bone, float W)>> targets)
        {
            if (targets.Count == 0 || Columns(s) is not var (ic, wc) || Weights(s) is not var (oldB, oldW)) return 0;
            var pal = s.Palette.ToHashSet();
            int written = 0;
            int max = s.Attributes[wc[0]].Format == 0x115 ? 65535 : 255;
            foreach (var (v, list) in targets)
            {
                var keep = list.Where(x => x.W > 1e-6f && (pal.Count == 0 || pal.Contains(x.Bone)) && _boneToSmooth.ContainsKey(x.Bone))
                               .GroupBy(x => x.Bone).Select(g => (Bone: g.Key, W: g.Sum(x => x.W))).OrderByDescending(x => x.W).Take(s.Skin).ToList();
                float sum = keep.Sum(x => x.W);
                if (keep.Count == 0 || sum <= 0) continue;
                var q = keep.Select(x => (int)MathF.Floor(x.W / sum * max)).ToArray();
                q[0] += max - q.Sum();
                // unchanged?
                var before = new Dictionary<int, float>();
                for (int k = 0; k < s.Skin; k++) if (oldW[v * s.Skin + k] > 0) before[oldB[v * s.Skin + k]] = before.GetValueOrDefault(oldB[v * s.Skin + k]) + oldW[v * s.Skin + k];
                var after = keep.Select((x, k) => (x.Bone, W: q[k] / (float)max)).Where(x => x.W > 0).ToDictionary(x => x.Bone, x => x.W);
                if (before.Keys.Union(after.Keys).All(b => MathF.Abs(before.GetValueOrDefault(b) - after.GetValueOrDefault(b)) <= 1.5f / max)) continue;
                int row = s.Base + v * s.Stride;
                for (int k = 0; k < ic.Length * 4; k++)
                {
                    int smooth = k < keep.Count && q[k] > 0 ? _boneToSmooth[keep[k].Bone] : 0;
                    int w = k < keep.Count ? q[k] : 0;
                    var (fi, oi, _) = s.Attributes[ic[k / 4]];
                    if (fi == 0x315) BinaryPrimitives.WriteUInt16LittleEndian(Data.AsSpan(row + oi + 2 * (k & 3)), (ushort)smooth);
                    else { if (smooth > 255) { smooth = 0; w = 0; } Data[row + oi + (k & 3)] = (byte)smooth; }
                    if (k / 4 < wc.Length)
                    {
                        var (fw, ow, _) = s.Attributes[wc[k / 4]];
                        if (fw == 0x115) BinaryPrimitives.WriteUInt16LittleEndian(Data.AsSpan(row + ow + 2 * (k & 3)), (ushort)w);
                        else Data[row + ow + (k & 3)] = (byte)w;
                    }
                }
                written++;
            }
            return written;
        }
    }
}
