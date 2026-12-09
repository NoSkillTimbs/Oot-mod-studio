using System.Numerics;
using OotModStudio.Import.Physics;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Swap;

/// Long dresses made to move like a dress when their character is the player (GLOSSARY: swap).
///
/// WHY. A character's dress data is tuned for an NPC: she walks at about 1 m/s and never runs, rolls or jumps. As the
/// player it meets Link's motion (runs at 4 m/s, rolls, jumps, falls off ledges). In-game recordings: young Zelda
/// (2026-11-13) - a stiff wide cone walking out of the house, the over-skirt flipping up running (legs bare), the whole
/// dress whipping round in jumps; young Malon (2026-11-17, bone axes already fixed) - the dress lifting to hip height
/// in jumps (rolling fine). Measured with <see cref="GameCloth"/> (the files' own particles, links, local range,
/// collidables, damping and air drag; one solver iteration per frame as every game cloth file has), young Link's clips
/// at his speeds, young Zelda's dress before -> after this tuning:
///   walk: hem flare 2.95x -> 1.18x of its width at rest; run: 5.27x -> 1.69x, hem 32 cm above the knees -> below them;
///   running jump off a ledge: hem 24 cm above mid-thigh -> 4 cm below; jump attack +21 -> 0 cm; ledge fall: stays below.
///   Young Malon: walk 1.90x -> 1.17x (leg through the dress 2.1 -> 0 cm), run 2.28x -> 1.56x, jump +14 -> -6 cm,
///   jump attack +16 -> -3 cm. Her own NPC walk for comparison: 1.70x.
/// CAUSES (in the files, compared with Link's own tunic skirt, which plays right on him):
///  * local range: Zelda's hem may leave its skinned place by 15 cm pulled back at 9% per frame, Malon's by 31 cm
///    (Link's: 6.5 cm at 100%); at Link's speeds the hem trails out of range and stays out;
///  * air: the dresses are as light as silk for the air (surface density 0.26-0.62 kg/m2, drag 1): at 4 m/s the air
///    pushes the fabric at about 1.5 g - a sail running, and in a fall the air from below floats the hem up past the hips
///    (Link's tunic is as light, 0.85, but its 6.5 cm range holds it);
///  * collision balls 6-9 cm round each particle (Link's 2.5 cm): the legs, swinging wider than an NPC's walk, shove the
///    whole hem outward - the cone;
///  * links 0.4 (Havok stores stiffness divided by the two particles' inverse masses), no damping (0.001/s).
/// RULES (only the player's own copy of the cloth file, only skirts, dresses, robes, aprons and coats that hang past the
/// knees - never hair, veils, sleeves, ribbons or legwear, never short skirts; a garment already within every limit is
/// left byte for byte):
///  * local range at most <see cref="Settings.RangeShare"/> of the garment's length and at most <see cref="Settings.Range"/>,
///    pulled back fully (stiffness 1), as Link's tunic is;
///  * collision balls at most <see cref="Settings.Ball"/>: the legs keep the dress off them without inflating it;
///  * links at least <see cref="Settings.LinkStiffness"/>, so the sheet holds together;
///  * damping <see cref="Settings.Damping"/> of the velocity per second, so a swing settles within a few frames of landing;
///  * surface density at least <see cref="Settings.Density"/> kg/m2, so moving through the air no longer lifts the hem.
/// ADULT characters (<see cref="AdultCuts"/>) need more than that: Link's adult run swings the thighs so far that a skirt
/// following them a little (or both of them in the middle) is run through by every knee. Their skirt's reference goes with
/// the nearer leg all the way from just under the hips, and behind the shins with the shin kicked up; the collision balls
/// are as wide as the fabric's particles are apart, so a knee doesn't pass between two of them.
/// Everything else in the file stays (collidables and their places, hair, the other garments).
public static class PlayerDress
{
    /// The limits a long dress gets on the player.
    /// <param name="RangeShare">the local range cap as a share of the garment's length (fixed ring to hem)</param>
    /// <param name="Range">the local range cap in metres, whatever the length (adult dresses)</param>
    /// <param name="Ball">the collision ball radius cap (metres)</param>
    /// <param name="LinkStiffness">the least link stiffness, as Havok applies it (stored value × the two inverse masses)</param>
    /// <param name="Damping">the share of a particle's velocity lost per second (the game's files: 0.001)</param>
    /// <param name="Density">the least surface density for the air (kg/m2): how hard moving through the air blows the
    /// fabric back or up (the dresses: 0.26-0.62, as light as silk)</param>
    /// <param name="LegMargin">added to the radius of the leg colliders (thighs, shins, ankles) the dress collides with (m)</param>
    /// <param name="RangeStiffness">how hard the local range pulls a particle back once it is out of range (0-1; Link's tunic 1)</param>
    /// <param name="ThighShare">how much of the nearer thigh's swing the dress's reference (its skin: where the local range
    /// pulls each particle back to) follows at the knees, growing from none at the hips (0: the file's own skin)</param>
    /// <param name="ThighHem">the share at the ankles as a part of <paramref name="ThighShare"/> (from the knees down it goes
    /// from all of it to this): the hem follows the thighs less than the knees do, so raised knees don't lift it far</param>
    /// <param name="ShinShare">below the knees, how much of that following goes to the shin instead of the thigh, growing to
    /// this at the ankles: the fabric in front of a shin swinging forward goes with it</param>
    public sealed record Settings(float RangeShare, float Range, float Ball, float LinkStiffness, float Damping, float Density, float LegMargin = 0, float RangeStiffness = 1, float ThighShare = 0, float ThighHem = 1, float ShinShare = 0)
    {
        /// Where the thigh following is full, as a share of the way from the hips (0) to the knees (1).
        public float FullBy { get; init; } = 1;
        /// How wide the middle strip is that follows both thighs (as a share of the lean from one leg to the other).
        public float Middle { get; init; } = 0.6f;
        /// The <see cref="ShinShare"/> of the fabric behind the legs, full from a little below the knees (0: as in front).
        public float ShinBack { get; init; }
        /// Collision balls up to this many times the fabric's own particle spacing (0: <see cref="Ball"/> is the cap).
        public float BallSpacing { get; init; }
        /// The leg colliders widened by this many times the particle spacing: drawn fabric sags between its particles.
        public float MarginSpacing { get; init; }
    }

    /// Picked from the measurements (DressPhysicsTests.Measure over 11 dressed characters, young Link's and adult Link's
    /// walk, run, roll, jump, jump attack and ledge fall): the loosest values that keep young Zelda's and young Malon's
    /// hems below mid-thigh in every jump and below the knees running. The thigh following (2026-11-18, the user's
    /// in-game report of knees and shins through young Zelda's tabard and dress panel at full stride): the range alone
    /// pulled the front panel back into a knee swinging forward; with the skin following the thighs the leg points
    /// showing through the fabric fell (young Zelda / young Malon, both solver orders) walking 42% / 47% -> 3% / 10%,
    /// running 61% / 74% -> 48% / 40%, in the running jump 61% / 63% -> 54% / 44%, the hem staying within 2 cm of
    /// the middle of the thigh under it.
    public static readonly Settings Default = new(RangeShare: 0.12f, Range: 0.08f, Ball: 0.03f, LinkStiffness: 0.8f, Damping: 0.95f, Density: 5f,
                                                  ThighShare: 0.9f, ThighHem: 0.7f, ShinShare: 0.3f);

    /// An adult's skirt that ends between the knees and the ankles, on narrow hips: it goes with the legs.
    public static readonly Settings Adult = Default with { ThighShare = 1, ThighHem = 1, ShinShare = 0, FullBy = 0.15f, Middle = 0.2f, ShinBack = 0.9f, BallSpacing = 1, MarginSpacing = 1 / 3f };

    /// What an adult's long skirt may get; the cut decides which (<see cref="Check.DressChoice"/> plays each on her own
    /// skirt): the young characters' limits (also the best for a tight skirt on wide legs), going with the legs, and a hem at
    /// the floor (it stays behind when the shins kick up).
    public static readonly IReadOnlyList<Settings> AdultCuts = [Default, Adult, Adult with { ShinBack = 0, ThighHem = 0.6f }];

    public sealed record Change(string Mesh, float RangeBefore, float RangeAfter, float StiffBefore, float BallBefore, float BallAfter, float LinkBefore, float LinkAfter, float DampBefore, float DensityBefore, float DensityAfter, int ThighFollowers = 0);

    /// Whether a simulation mesh is a long garment on this model: lower-body cloth (by name, or hanging from the waist
    /// region) whose lowest particles reach below the knees.
    public static bool IsLong(GameCloth.Mesh m, Preview.PreviewModel model)
    {
        // skirts, dresses, robes, aprons, coats: never hair, veils, sleeves, ribbons, nor legwear (Saria's and
        // Nabooru's pants hug the legs and are tuned for them already)
        if (!System.Text.RegularExpressions.Regex.IsMatch(m.Name, "Skirt|Dress|Robe|Apron|Coat|Gown|Petticoat|Loincloth", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) return false;
        int knee = model.Bone("Leg_2_L"), waist = model.Bone("Waist");
        if (knee < 0 || waist < 0 || m.Rest.Length == 0) return false;
        float kneeY = model.Bones[knee].BindWorld.Translation.Y, waistY = model.Bones[waist].BindWorld.Translation.Y;
        float top = m.Rest.Max(p => p.Y), bottom = m.Rest.Min(p => p.Y);
        return top < waistY + (waistY - kneeY) * 0.5f && bottom < kneeY;
    }

    /// The cloth file with its long garments tuned for the player, or null when none needs it.
    public static byte[]? Tune(byte[] bphcl, Preview.PreviewModel model, out List<Change> changes, Settings? settings = null)
    {
        var set = settings ?? Default;
        var (RangeShare, Range, _, LinkStiffness, Damping, Density, _, RangeStiffness, ThighShare, _, _) = set;
        changes = [];
        var cf = new ClothFile(bphcl);
        var gc = new GameCloth(cf);
        // leg collider shapes the hair also uses are left alone (hair stays byte for byte)
        var hairShapes = gc.Meshes.Where(x => ModelSwap.ClothKind(x.Name) == "hair").SelectMany(x => x.Colliders).Select(c => c.RadiusOffset).ToHashSet();
        var widened = new HashSet<int>();
        foreach (var m in gc.Meshes)
        {
            if (!IsLong(m, model)) continue;
            float spacing = m.Links.Count > 0 ? m.Links.Average(l => l.Rest) : 0;
            float Ball = set.BallSpacing > 0 && spacing > 0 ? set.BallSpacing * spacing : set.Ball, LegMargin = set.LegMargin + set.MarginSpacing * spacing;
            float len = m.Rest.Max(p => p.Y) - m.Rest.Min(p => p.Y);
            float cap = Math.Min(Range, Math.Max(0.06f, len * RangeShare));
            float rb = m.Locals.Count > 0 ? m.Locals.Max(l => l.MaxDistance) : 0, sb = m.Locals.Count > 0 ? m.Locals.Min(l => l.Stiffness) : 1;
            float bb = m.Radius.DefaultIfEmpty().Max();
            float lb = m.Links.Count > 0 ? m.Links.Select(l => l.Stiffness * Inv(m, l.A, l.B)).Average() : 1;
            bool tuneRange = m.Locals.Any(l => l.MaxDistance > cap + 1e-4f || MathF.Abs(l.Stiffness - RangeStiffness) > 1e-3f);
            bool tuneBall = bb > Ball + 1e-4f;
            bool tuneLinks = lb < LinkStiffness - 1e-3f;
            bool tuneDamp = m.Damping < Damping - 1e-4f;
            bool tuneAir = m.SurfaceDensityOffset >= 0 && m.SurfaceDensity < Density - 1e-4f;
            tuneRange |= m.SetStiffnessOffsets.Any(o => MathF.Abs(cf.F32(o) - RangeStiffness) > 1e-3f);
            if (!tuneRange && !tuneBall && !tuneLinks && !tuneAir && ThighShare <= 0) continue;   // already a player-grade garment
            foreach (var l in m.Locals)
            {
                if (l.MaxDistance > cap) cf.SetF32(l.MaxOffset, cap);
                if (l.StiffnessOffset >= 0 && MathF.Abs(l.Stiffness - RangeStiffness) > 1e-3f) cf.SetF32(l.StiffnessOffset, RangeStiffness);
            }
            // constraint sets whose constraints carry no stiffness of their own use the set's
            foreach (int so in m.SetStiffnessOffsets)
                if (MathF.Abs(cf.F32(so) - RangeStiffness) > 1e-3f) cf.SetF32(so, RangeStiffness);
            int followers = ThighShare > 0 ? FollowThighs(cf, m, model, set) : 0;
            for (int i = 0; i < m.Radius.Length; i++) if (m.Radius[i] > Ball) cf.SetF32(m.RadiusOffsets[i], Ball);
            if (tuneBall) SetMaxRadius(cf, m, Math.Min(bb, Ball));
            for (int k = 0; k < m.Links.Count; k++)
            {
                var l = m.Links[k];
                float w = Inv(m, l.A, l.B);
                if (w > 0 && l.Stiffness * w < LinkStiffness) cf.SetF32(m.LinkStiffnessOffsets[k], LinkStiffness / w);
            }
            if (tuneDamp) cf.SetF32(m.DampingOffset, Damping);
            if (tuneAir) cf.SetF32(m.SurfaceDensityOffset, Density);
            if (LegMargin > 0)
                foreach (var c in m.Colliders)
                    if ((c.Bone.StartsWith("Leg_", StringComparison.Ordinal) || c.Bone.StartsWith("Ankle", StringComparison.Ordinal)) && c.RadiusOffset >= 0 && !hairShapes.Contains(c.RadiusOffset) && widened.Add(c.RadiusOffset))
                        cf.SetF32(c.RadiusOffset, c.Radius + LegMargin);
            changes.Add(new Change(m.Name, rb, Math.Min(rb, cap), sb, bb, Math.Min(bb, Ball), lb, Math.Max(lb, LinkStiffness), m.Damping, m.SurfaceDensity, Math.Max(m.SurfaceDensity, Density), followers));
        }
        return changes.Count > 0 ? cf.Write() : null;
    }

    /// The dress's skin (its simulation mesh's reference positions) blended toward the nearer thigh, from none at the hips
    /// to <see cref="Settings.ThighShare"/> at the knees (and <see cref="Settings.ThighHem"/> of that at the ankles): the local range then
    /// lets the fabric go where a swinging knee pushes it instead of pulling it back into the leg. Fabric between the legs
    /// (the front and back middle: a tabard) follows both thighs, each by how near it is. Returns how many particles
    /// follow a thigh (0: the file's skin isn't one ClothSkin writes, or its skeleton has no thighs).
    static int FollowThighs(ClothFile cf, GameCloth.Mesh m, Preview.PreviewModel model, Settings set)
    {
        var (share, hem, shin) = (set.ThighShare, set.ThighHem, set.ShinShare);
        var mesh = cf.Meshes.FirstOrDefault(x => x.Name == m.Name);
        if (mesh == null || ClothSkin.Read(cf, mesh) is not { } skin) return 0;
        int hl = model.Bone("Leg_1_L"), hr = model.Bone("Leg_1_R"), kl = model.Bone("Leg_2_L"), kr = model.Bone("Leg_2_R");
        if (hl < 0 || hr < 0 || kl < 0 || kr < 0 || skin.Skeleton.Index("Leg_1_L") < 0 || skin.Skeleton.Index("Leg_1_R") < 0) return 0;
        Vector3 P(int b) => model.Bones[b].BindWorld.Translation;
        float hipY = (P(hl).Y + P(hr).Y) / 2, kneeY = (P(kl).Y + P(kr).Y) / 2;
        int al = model.Bone("Ankle_L"), ar = model.Bone("Ankle_R");
        float ankleY = al >= 0 && ar >= 0 ? (P(al).Y + P(ar).Y) / 2 : kneeY - (hipY - kneeY);
        int subL = -1, subR = -1, shinL = -1, shinR = -1;
        bool hasShins = skin.Skeleton.Index("Leg_2_L") >= 0 && skin.Skeleton.Index("Leg_2_R") >= 0;
        int n = 0;
        var particle = skin.Particles(cf, m.Rest);
        foreach (var (vi, v) in skin.Vertices)
        {
            if (!particle.TryGetValue(vi, out int i) || m.Fixed[i]) continue;
            var p = m.Rest[i];
            float h = Math.Clamp((hipY - p.Y) / Math.Max(1e-3f, hipY - kneeY), 0, 1);
            float below = Math.Clamp((kneeY - p.Y) / Math.Max(1e-3f, kneeY - ankleY), 0, 1);
            if (set.FullBy < 1) h = Math.Min(1, h / set.FullBy);
            float s = share * h * (1 - (1 - hem) * below);
            if (s < 0.01f) continue;
            // the nearer thigh across the body; in the middle (within a third of the way to either), both
            float dl = HorizontalDistance(p, P(hl), P(kl)), dr = HorizontalDistance(p, P(hr), P(kr));
            float lean = (dr - dl) / Math.Max(1e-4f, dr + dl);                  // 1: on the left leg, -1: on the right
            float toLeft = Math.Clamp(0.5f + lean / set.Middle, 0, 1);
            int total = v.Influences.Sum(x => x.W);
            var inf = v.Influences.Where(x => x.W > 0).Select(x => (x.Sub, W: (int)MathF.Round(x.W * (1 - s) * 255f / Math.Max(1, total)))).ToList();
            var legs = new List<(int Sub, int W)>();
            // below the knee part of it goes to the nearer shin
            float toShin = hasShins ? shin * below : 0;
            if (hasShins && set.ShinBack > 0)
            {
                float axisZ = toLeft >= 0.5f ? (P(kl).Z + P(hl).Z) / 2 : (P(kr).Z + P(hr).Z) / 2;
                float behind = Math.Clamp(0.5f - (p.Z - axisZ) / 0.12f, 0, 1);
                toShin = (shin + (set.ShinBack - shin) * behind) * Math.Min(1, below * 2.5f);
            }
            float sThigh = s * (1 - toShin);
            if (toLeft > 0.02f) legs.Add((subL >= 0 ? subL : subL = skin.SubsetOf(cf, "Leg_1_L"), (int)MathF.Round(sThigh * toLeft * 255)));
            if (toLeft < 0.98f) legs.Add((subR >= 0 ? subR : subR = skin.SubsetOf(cf, "Leg_1_R"), (int)MathF.Round(sThigh * (1 - toLeft) * 255)));
            if (toShin > 0.01f)
                legs.Add(toLeft >= 0.5f ? (shinL >= 0 ? shinL : shinL = skin.SubsetOf(cf, "Leg_2_L"), (int)MathF.Round(s * toShin * 255))
                                        : (shinR >= 0 ? shinR : shinR = skin.SubsetOf(cf, "Leg_2_R"), (int)MathF.Round(s * toShin * 255)));
            // at most four: the weakest of the file's own go
            inf = [.. legs, .. inf.OrderByDescending(x => x.W).Take(4 - legs.Count)];
            v.Influences = inf;
            n++;
        }
        if (n > 0) skin.Write(cf);
        return n;
    }

    static float HorizontalDistance(Vector3 p, Vector3 a, Vector3 b)
    {
        var ab = b - a; float l = ab.LengthSquared();
        var q = l < 1e-12f ? a : a + ab * Math.Clamp(Vector3.Dot(p - a, ab) / l, 0, 1);
        return MathF.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Z - q.Z) * (p.Z - q.Z));
    }

    static float Inv(GameCloth.Mesh m, int a, int b) => (m.Fixed[a] ? 0 : m.InvMass[a]) + (m.Fixed[b] ? 0 : m.InvMass[b]);

    /// hclSimClothData.maxParticleRadius of the mesh's sim cloth (the broad-phase bound).
    static void SetMaxRadius(ClothFile cf, GameCloth.Mesh m, float r)
    {
        var mesh = cf.Meshes.FirstOrDefault(x => x.Name == m.Name);
        if (mesh == null || mesh.SimCloths.Count == 0) return;
        var so = cf.ItemObj(mesh.SimCloths[0]);
        if (cf.Has(so, "maxParticleRadius")) cf.SetF32(so.Offset + cf.Fld(so, "maxParticleRadius").Offset, r);
    }
}
