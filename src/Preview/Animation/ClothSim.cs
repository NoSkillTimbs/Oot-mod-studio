using System.Numerics;

namespace OotModStudio.Preview.Animation;

/// Horse body the cloth drapes over while riding (the horse itself isn't in the preview).
public enum HorseShape { None, Adult, Child }

/// Preview-only secondary motion for physics bones (Ph_* hair, cloth, skirts, sleeves, accessories).
/// The game drives these with Havok cloth (romfs Phive/Cloth/*.bphcl, not decoded yet); vanilla animations leave most of
/// them at a constant pose, so without this they'd move rigidly with the body.
///
/// Model: every simulated bone's tip is a Verlet particle.
///  • Particles live in the pelvis's frame; only <see cref="Inertia"/> of the body's world motion carries over, so a flip
///    makes cloth swing rather than trail half a turn behind (how games usually set up skirts).
///  • Each particle is pulled back toward its animated position, firmly near the root and loosely at the tips.
///  • Bone lengths are kept, neighbouring strands at the same depth keep their spacing (a skirt moves as one sheet),
///    and particles are pushed out of capsules around the legs, hips and torso. The rings between neighbouring strands
///    collide too (so a knee can't slip between two strands), and a skirt whose leg is already outside it is carried back
///    out past the leg instead of being pinned behind it.
///  • Riding clips add a horse body (<see cref="Horse"/>) for skirts to drape over.
/// It approximates the look of the in-game cloth and changes nothing about the game.
public sealed class ClothSim
{
    readonly PreviewModel _m;
    readonly int[] _sim;                 // driven bones, parent-before-child
    readonly int[] _tip;                 // per bone: the child whose position is its particle (-1 none)
    readonly int[] _depth;               // per bone: steps from the first Ph_ ancestor (0 = root of a chain)
    readonly bool[] _driven, _isTip;
    readonly (int A, int B, float RestLength)[] _links;   // neighbour spacing constraints between tip particles
    readonly (int A, int B, float Radius)[] _capsules;
    readonly bool[] _armCap;             // per capsule: an arm (hair/sleeves collide with it, skirts don't)
    readonly float[,] _linkR;            // [link, capsule] radius for the ring between two neighbouring strands (0 = don't collide)
    readonly float[,] _pairR;            // [bone, capsule] radius fitted to the rest pose (0 = don't collide)
    readonly bool[] _lower;              // per bone: part of a skirt/robe/apron (hangs from the waist)
    readonly float[] _kMul;              // per bone: stiffness multiplier (veils/front panels looser, sleeves firmer)
    readonly int _ref;                   // pelvis-ish bone the cloth lives relative to
    Vector3[] _p = [], _prev = [];       // particle positions in the reference frame
    Matrix4x4 _refPrev;
    bool _primed;

    // Defaults matched to footage of the game's own cloth (a playable Young Zelda): the dress stays a calm closed bell
    // while running, swings out moderately on turns with a 1-2 frame lag, and nothing stretches.
    public float Damping { get; set; } = 0.85f;       // velocity kept per step
    public float RootStiffness { get; set; } = 0.50f; // pull to the animated pose at the top of a chain
    public float TipStiffness { get; set; } = 0.15f;  // …and at the hem/tips
    public float Gravity { get; set; } = 9.8f;        // m/s²
    public float Inertia { get; set; } = 0.30f;       // share of the body's world motion the cloth feels (0 = none, 1 = fully world-space)
    public int Count => _sim.Length;

    /// Horse the rider sits on (riding / mounting / dismounting clips). Its body is placed in the frame of the clip's
    /// Root bone: Link's horse clips are authored in the horse's frame with Root at the saddle seat, facing the horse's
    /// +Z (also during mounting, where the rider walks up to a horse that stays put). Skirt strands then drape over the
    /// barrel, rump and neck instead of falling into the horse. <see cref="HorseFor"/> picks one from a clip name.
    public HorseShape Horse { get; set; }
    /// 0..1: how far the horse body is "in" right now (fades in as the rider's pelvis reaches the saddle).
    public float HorseWeight => _horseW;
    float _horseW;
    readonly Vector3 _down;              // the skirt's hanging axis in the reference frame (from the bind pose)
    readonly int _horseFrame;            // the Root bone (-1: model origin)
    readonly float _riderPelvis;         // rider's bind pelvis height (sizes the horse to the retargeted seat)

    /// Riding-related clips: Link's horse clips (Horse_*, *_Horse*, HorseRideOn*, mount/dismount), NPC riders and RideJump.
    public static bool IsRidingClip(string? clipName) =>
        clipName != null && System.Text.RegularExpressions.Regex.IsMatch(clipName, "Horse|Ride[Oo]n|RideJump|Riding|Dismount");

    /// The horse to use for <paramref name="clipName"/>: None unless it is a riding clip, else Adult. Every horse clip is
    /// adult Link on adult Epona, so a retargeted rider's legs straddle adult Epona's barrel; the shape is scaled to the
    /// rider either way (a young rider gets a young-sized horse). Child (the foal's narrower, lower build) can be set
    /// explicitly; <paramref name="rider"/> is kept for callers and future per-rider choices.
    public static HorseShape HorseFor(string? clipName, PreviewModel? rider = null) =>
        IsRidingClip(clipName) ? HorseShape.Adult : HorseShape.None;

    // Horse bodies in the saddle frame (origin = seat, the Root bone of the horse clips; +Z = the horse's forward), metres,
    // measured from Animal_Horse_Epona_Adult / _Child: adult seat at y 1.82, barrel half-width 0.41-0.46 (with saddle flaps)
    // centred ~1.27 m up from z -0.8 to +0.7, rump top ~1.62 at z -0.6, neck base ~0.34 half-width rising forward from z 0.6;
    // the foal's back is ~1.05 m high and 0.21 m half-wide. RefPelvis = the rider pelvis height these sizes fit
    // (adult Link 0.906 m; the foal scaled so a rider retargeted from Link's clip sits on its back).
    static readonly (Vector3 A, Vector3 B, float R)[] AdultHorse =
    [
        (new(0, -0.55f, -0.66f), new(0, -0.55f, 0.36f), 0.43f),   // barrel (its rounded ends are the rump and chest)
        (new(0, -0.47f, 0.50f), new(0, 0.05f, 0.90f), 0.28f),     // neck base / withers rising forward
    ];
    const float AdultRefPelvis = 0.906f;
    static readonly (Vector3 A, Vector3 B, float R)[] ChildHorse =
    [
        (new(0, -0.26f, -0.42f), new(0, -0.26f, 0.18f), 0.21f),
        (new(0, -0.17f, 0.30f), new(0, 0.12f, 0.58f), 0.13f),
    ];
    const float ChildRefPelvis = 0.906f * 1.10f / 1.82f;
    const float HorseMargin = 0.04f;
    const float HugTop = 0.3f;
    /// Largest swing of a strand away from its animated direction (cos of ~95°).
    public float MaxSwingCos { get; set; } = -0.09f;

    /// <param name="animated">Bones the clip actually animates (those are left alone).</param>
    public ClothSim(PreviewModel model, ISet<int> animated)
    {
        _m = model;
        int n = model.Bones.Count;
        _tip = Enumerable.Repeat(-1, n).ToArray();
        _depth = new int[n];
        _driven = new bool[n]; _isTip = new bool[n];
        var kids = new List<int>[n];
        for (int i = 0; i < n; i++) kids[i] = [];
        for (int i = 0; i < n; i++) if (model.Bones[i].Parent >= 0) kids[model.Bones[i].Parent].Add(i);
        static bool Phys(string s) => s.StartsWith("Ph_", StringComparison.Ordinal);
        static bool Helper(string s) => s.Contains("Assist") || s.Contains("Support") || s.Contains("Pred") || s.Contains("Knee") || s.Contains("Elbow") || s.Contains("Calf") || s.Contains("Wrist");
        var sim = new List<int>();
        for (int i = 0; i < n; i++)
        {
            string nm = model.Bones[i].Name;
            int p = model.Bones[i].Parent;
            _depth[i] = p >= 0 && Phys(model.Bones[p].Name) ? _depth[p] + 1 : 0;
            if (!Phys(nm) || Helper(nm) || animated.Contains(i)) continue;
            // Only strands are simulated: a hub with several physics children (a skirt's ring root) stays with the body,
            // otherwise aiming it at one child would swing every strand hanging from it.
            var phKids = kids[i].Where(c => Phys(model.Bones[c].Name)).ToList();
            if (phKids.Count != 1) continue;
            int t = phKids[0];
            _tip[i] = t; _driven[i] = true; _isTip[t] = true;
            sim.Add(i);
        }
        _sim = sim.ToArray();

        _ref = new[] { "Skl_Root", "Waist", "Root" }.Select(model.Bone).FirstOrDefault(b => b >= 0, 0);
        _horseFrame = model.Bone("Root");
        Matrix4x4.Invert(model.Bones[_ref].BindWorld, out var refBindInv);
        _down = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitY, refBindInv));
        int pel = model.Bone("Skl_Root");
        _riderPelvis = Math.Max(0.3f, pel >= 0 ? model.Bones[pel].BindWorld.Translation.Y : model.Bones[_ref].BindWorld.Translation.Y);

        // Neighbour links: tips at the same depth that sit close together in the bind pose (skirt/cape rings, hair bundles).
        var bind = model.Bones.Select(b => b.BindWorld.Translation).ToArray();
        var links = new List<(int, int, float)>();
        var tips = _sim.Select(i => _tip[i]).Distinct().ToArray();
        foreach (var g in tips.GroupBy(t => _depth[t]))
        {
            var arr = g.ToArray();
            for (int a = 0; a < arr.Length; a++)
            {
                // link each tip to its two nearest same-depth neighbours within 15 cm
                foreach (var b in arr.Where(b => b != arr[a]).OrderBy(b => Vector3.Distance(bind[arr[a]], bind[b])).Take(2))
                {
                    float d = Vector3.Distance(bind[arr[a]], bind[b]);
                    if (d < 0.15f && !links.Any(l => (l.Item1 == b && l.Item2 == arr[a]) || (l.Item1 == arr[a] && l.Item2 == b))) links.Add((arr[a], b, d));
                }
            }
        }
        _links = links.ToArray();

        // Body capsules (bone → bone, radius scaled by the character's pelvis height).
        float scale = Math.Max(0.4f, bind[_ref].Y / 0.9f);
        var caps = new List<(int, int, float)>();
        var armIdx = new HashSet<int>();
        void Cap(string a, string b, float r) { int ia = model.Bone(a), ib = model.Bone(b); if (ia >= 0 && ib >= 0) caps.Add((ia, ib, r * scale)); }
        foreach (var s in new[] { "L", "R" })
        {
            // legs get extra radius for the cloth's thickness and the gap between particles, so knees and shins stay inside skirts
            Cap($"Leg_1_{s}", $"Leg_2_{s}", 0.115f); Cap($"Leg_2_{s}", $"Ankle_{s}", 0.095f); Cap($"Ankle_{s}", $"Toe_{s}", 0.07f);
            int before = caps.Count;
            Cap($"Arm_1_{s}", $"Arm_2_{s}", 0.05f); Cap($"Arm_2_{s}", $"Wrist_{s}", 0.04f);
            for (int k = before; k < caps.Count; k++) armIdx.Add(k);
        }
        Cap("Waist", "Spine_1", 0.13f); Cap("Spine_1", "Spine_2", 0.14f); Cap("Spine_2", "Neck", 0.12f); Cap("Neck", "Head", 0.09f);
        _capsules = caps.ToArray();
        // Fit each capsule to this model: a strand may not start inside it in the rest pose (a skirt that hugs the hips
        // would otherwise be pushed outward every frame). Strands that sit too close just ride with the body there.
        _pairR = new float[n, _capsules.Length];
        foreach (var i in _sim)
            for (int ci = 0; ci < _capsules.Length; ci++)
            {
                var (ca, cb, r) = _capsules[ci];
                var s0 = Vector3.Lerp(bind[i], bind[_tip[i]], HugTop);
                var (ss, tt) = ClosestSegSeg(s0, bind[_tip[i]], bind[ca], bind[cb]);
                float dist = Vector3.Distance(Vector3.Lerp(s0, bind[_tip[i]], ss), Vector3.Lerp(bind[ca], bind[cb], tt));
                float fit = Math.Min(r, dist * 0.92f);
                _pairR[i, ci] = Math.Max(fit, r * 0.5f);   // never off: a tight skirt still keeps the knees in (a small floor, so it barely flares at rest)
            }
        // The same for the rings between neighbouring strands (the sheet between two strands, where a knee slips through
        // the gap): fitted to the rest pose with no floor, so a ring that hugs the hips at rest is left alone there.
        _linkR = new float[_links.Length, _capsules.Length];
        for (int l = 0; l < _links.Length; l++)
            for (int ci = 0; ci < _capsules.Length; ci++)
            {
                var (la, lb, _) = _links[l];
                var (ca, cb, r) = _capsules[ci];
                var (ss, tt) = ClosestSegSeg(bind[la], bind[lb], bind[ca], bind[cb]);
                float dist = Vector3.Distance(Vector3.Lerp(bind[la], bind[lb], ss), Vector3.Lerp(bind[ca], bind[cb], tt));
                float fit = Math.Min(r, dist * 0.92f);
                _linkR[l, ci] = fit >= r * 0.3f ? fit : 0;
            }
        _armCap = Enumerable.Range(0, _capsules.Length).Select(armIdx.Contains).ToArray();
        // Hands in front of the body (carrying a bucket, playing an instrument) must not shove a skirt outward.
        _lower = model.Bones.Select(b => System.Text.RegularExpressions.Regex.IsMatch(b.Name, "Skirt|Robe|Apron|Dress|Loincloth|Hem", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToArray();
        // As in the game: veils, ribbons and capes and the front panel (tabard) lag more and flap on turns; sleeves barely move.
        _kMul = model.Bones.Select(b => System.Text.RegularExpressions.Regex.IsMatch(b.Name, "Veil|Ribbon|Cape|Mantle|Tabard") ? 0.6f
            : System.Text.RegularExpressions.Regex.IsMatch(b.Name, "_Front$") ? 0.75f
            : b.Name.Contains("Sleeve") ? 1.6f : 1f).ToArray();
    }

    static Vector3 ToLocal(Vector3 w, Matrix4x4 inv) => Vector3.Transform(w, inv);

    /// Advances the simulation by <paramref name="dt"/> seconds and rotates the driven bones in <paramref name="pose"/>.
    public void Step(Pose pose, float dt)
    {
        if (_sim.Length == 0) return;
        dt = Math.Clamp(dt, 1f / 240f, 1f / 15f);
        int n = _m.Bones.Count;
        var anim = _m.World(pose);                 // the animated pose
        var refW = anim[_ref];
        Matrix4x4.Invert(refW, out var refInv);
        bool firstStep = !_primed || _p.Length != n;
        if (firstStep)
        {
            _p = new Vector3[n]; _prev = new Vector3[n];
            for (int i = 0; i < n; i++) _p[i] = _prev[i] = ToLocal(anim[i].Translation, refInv);
            _refPrev = refW; _primed = true;
        }

        // 1) Carry part of the body's world motion into the particles (inertia), then integrate in the pelvis frame.
        var gLocal = Vector3.TransformNormal(new Vector3(0, -Gravity * dt * dt, 0), refInv);
        foreach (var i in _sim)
        {
            int c = _tip[i];
            var stayed = ToLocal(Vector3.Transform(_p[c], _refPrev), refInv);      // where it is if it kept its world position
            var cur = Vector3.Lerp(_p[c], stayed, Inertia);
            var prev = Vector3.Lerp(_prev[c], ToLocal(Vector3.Transform(_prev[c], _refPrev), refInv), Inertia);
            var next = cur + (cur - prev) * Damping + gLocal;
            // 2) Pull toward the animated position: firm near the root of the chain, loose at the tips.
            float t = Math.Clamp(_depth[c] / 6f, 0, 1);
            float k = Math.Min(0.9f, (RootStiffness + (TipStiffness - RootStiffness) * t) * _kMul[c]);
            next += (ToLocal(anim[c].Translation, refInv) - next) * k;
            _prev[c] = cur; _p[c] = next;
        }
        _refPrev = refW;

        // 3) Constraints, a few iterations: bone length from the (simulated) parent, neighbour spacing, body collisions.
        Vector3 Root(int bone) => _isTip[bone] ? _p[bone] : ToLocal(anim[bone].Translation, refInv);
        var capsLocal = _capsules.Select(cp => (ToLocal(anim[cp.A].Translation, refInv), ToLocal(anim[cp.B].Translation, refInv), cp.Radius)).ToArray();
        var horse = HorseCapsules(anim, refInv, dt, firstStep);
        for (int it = 0; it < 5; it++)
        {
            foreach (var i in _sim)
            {
                int c = _tip[i];
                var root = Root(i);
                float len = Vector3.Distance(anim[i].Translation, anim[c].Translation);
                var d = _p[c] - root; float dl = d.Length();
                if (dl > 1e-6f) _p[c] = root + d / dl * len;
                // swing limit: a strand may lift to about horizontal over the legs, never flip up past its root
                var rest = ToLocal(anim[c].Translation, refInv) - root;
                if (rest.LengthSquared() > 1e-10f && dl > 1e-6f)
                {
                    var rd = Vector3.Normalize(rest); var cd = Vector3.Normalize(_p[c] - root);
                    float cos = Vector3.Dot(rd, cd);
                    if (cos < MaxSwingCos)
                    {
                        var side = cd - rd * cos;
                        side = side.LengthSquared() > 1e-10f ? Vector3.Normalize(side) : Vector3.Normalize(Vector3.Cross(rd, Vector3.UnitX));
                        float sinM = MathF.Sqrt(1 - MaxSwingCos * MaxSwingCos);
                        _p[c] = root + (rd * MaxSwingCos + side * sinM) * len;
                    }
                }
            }
            foreach (var (a, b, rest) in _links)
            {
                var d = _p[b] - _p[a]; float dl = d.Length();
                if (dl < 1e-6f) continue;
                var corr = d * ((dl - rest) / dl * 0.5f * 0.6f);                     // soft: 60% per iteration
                _p[a] += corr; _p[b] -= corr;
            }
            foreach (var i in _sim)
            {
                int c = _tip[i];
                var root = Root(i);
                for (int ci = 0; ci < capsLocal.Length; ci++)
                {
                    if (_armCap[ci] && _lower[c]) continue;
                    var (a, b, _) = capsLocal[ci];
                    float r = _pairR[i, ci];
                    if (r <= 0) continue;
                    // Test the whole cloth segment (root→tip), not just the tip: a knee can poke through mid-panel.
                    // the top of a strand hugs the hips; only the part below it collides
                    var (sc0, tc) = ClosestSegSeg(Vector3.Lerp(root, _p[c], HugTop), _p[c], a, b);
                    float sc = HugTop + (1 - HugTop) * sc0;
                    var onCloth = Vector3.Lerp(root, _p[c], sc);
                    var onBody = Vector3.Lerp(a, b, tc);
                    var d = onCloth - onBody; float dl = d.Length();
                    if (dl >= r) continue;
                    Vector3 nrm;
                    if (dl > 1e-6f) nrm = d / dl;
                    else { nrm = Vector3.Cross(b - a, Vector3.UnitY); if (nrm.LengthSquared() < 1e-8f) nrm = Vector3.UnitX; nrm = Vector3.Normalize(nrm); }
                    // move the tip so the contact point leaves the capsule (lever: a contact near the root needs a bigger tip move)
                    // contacts near the root need a bigger tip move (lever), but cap it: an uncapped lever launches skirts
                    // over the head when a sitting pose puts the thighs right under the waist
                    var u = onCloth - _down * Vector3.Dot(onCloth, _down);   // outward from the skirt's axis
                    if (_lower[c] && u.LengthSquared() > 1e-8f && Vector3.Dot(d, u) < 0)
                    {
                        // the leg is already outside this strand: carry the strand out past it instead of pinning it inside
                        var mv = (Vector3.Normalize(u) * r - d) / Math.Max(sc, 0.5f);
                        _p[c] += mv.Length() > r ? Vector3.Normalize(mv) * r : mv;
                        continue;
                    }
                    float push = Math.Min((r - dl) / Math.Max(sc, 0.5f), r);
                    _p[c] += nrm * push;
                }
                // Horse body: the whole strand collides (it never starts inside the horse), so skirts drape over the
                // barrel, the front panel lies over the withers and the back over the rump.
                foreach (var (a, b, r) in horse)
                {
                    var (sc, tc) = ClosestSegSeg(root, _p[c], a, b);
                    var onCloth = Vector3.Lerp(root, _p[c], sc);
                    var onBody = Vector3.Lerp(a, b, tc);
                    var d = onCloth - onBody; float dl = d.Length();
                    if (dl >= r) continue;
                    Vector3 nrm;
                    if (dl > 1e-4f) nrm = d / dl;
                    else
                    {
                        // the strand crosses the axis: push away from the axis on the side its root is on
                        var ax = b - a; var rr = root - onBody;
                        if (ax.LengthSquared() > 1e-10f) rr -= Vector3.Normalize(ax) * Vector3.Dot(rr, Vector3.Normalize(ax));
                        nrm = rr.LengthSquared() > 1e-10f ? Vector3.Normalize(rr) : Vector3.UnitY;
                    }
                    if (sc >= 0.999f) { _p[c] = onBody + nrm * r; continue; }   // only the tip is in: put it on the surface
                    float push = Math.Min((r - dl) / Math.Max(sc, 0.35f), r);
                    _p[c] += nrm * push;
                }
            }
            // Rings: the sheet between two neighbouring strands must not let a knee or heel slip between them.
            for (int l = 0; l < _links.Length; l++)
            {
                var (pa, pb, _) = _links[l];
                bool lower = _lower[pa] || _lower[pb];
                for (int ci = 0; ci < capsLocal.Length; ci++)
                {
                    if (_armCap[ci] && lower) continue;
                    float r = _linkR[l, ci];
                    if (r <= 0) continue;
                    RingPush(pa, pb, capsLocal[ci].Item1, capsLocal[ci].Item2, r, body: lower);
                    RingPush(pa, pb, capsLocal[ci].Item1, capsLocal[ci].Item2, r, Root(_m.Bones[pa].Parent), Root(_m.Bones[pb].Parent), body: lower);
                }
                foreach (var (a, b, r) in horse) RingPush(pa, pb, a, b, r);
            }
        }

        // 4) Rotate each driven bone, parent first, so its tip points at its particle.
        var w = new Matrix4x4[n];
        for (int i = 0; i < n; i++)
        {
            int p = _m.Bones[i].Parent;
            var local = PreviewModel.Local(pose.Scale[i], pose.Rotation[i], pose.Translation[i]);
            w[i] = p >= 0 ? local * w[p] : local;
            if (!_driven[i]) continue;
            int c = _tip[i];
            var childLocal = PreviewModel.Local(pose.Scale[c], pose.Rotation[c], pose.Translation[c]);
            var root = w[i].Translation;
            var rigidTip = (childLocal * w[i]).Translation;
            var simTip = Vector3.Transform(_p[c], refW);
            var from = rigidTip - root; var to = simTip - root;
            if (from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f) continue;
            var delta = FromTo(Vector3.Normalize(from), Vector3.Normalize(to));
            // System.Numerics: a * b applies b first. World = parent ∘ local, so local' = parent⁻¹ · delta · parent · local.
            if (p >= 0)
            {
                var pr = Quaternion.CreateFromRotationMatrix(Normalize3(w[p]));
                pose.Rotation[i] = Quaternion.Normalize(Quaternion.Inverse(pr) * delta * pr * pose.Rotation[i]);
            }
            else pose.Rotation[i] = Quaternion.Normalize(delta * pose.Rotation[i]);
            local = PreviewModel.Local(pose.Scale[i], pose.Rotation[i], pose.Translation[i]);
            w[i] = p >= 0 ? local * w[p] : local;
        }
    }

    /// Pushes the segment between particles pa and pb out of capsule a-b (radius r), sharing the move by where it touches.
    /// With roots given, tests the ring halfway up the two strands' bones instead (between two hem rings), moving the tips.
    /// <paramref name="body"/>: a skirt ring against a leg; if the leg is already outside the ring, the ring is moved out
    /// past the leg rather than pushed inward (which would trap the knee outside the dress).
    void RingPush(int pa, int pb, Vector3 a, Vector3 b, float r, Vector3? rootA = null, Vector3? rootB = null, bool body = false)
    {
        bool mid = rootA.HasValue && rootB.HasValue;
        var qa = mid ? (rootA!.Value + _p[pa]) * 0.5f : _p[pa];
        var qb = mid ? (rootB!.Value + _p[pb]) * 0.5f : _p[pb];
        var (s, t) = ClosestSegSeg(qa, qb, a, b);
        var onRing = Vector3.Lerp(qa, qb, s); var onBody = Vector3.Lerp(a, b, t);
        var d = onRing - onBody; float dl = d.Length();
        if (dl >= r || dl < 1e-6f) return;
        Vector3 move;
        var u = onRing - _down * Vector3.Dot(onRing, _down);          // outward from the skirt's axis
        if (body && u.LengthSquared() > 1e-8f && Vector3.Dot(d, u) < 0)
        {
            u = Vector3.Normalize(u);
            move = u * r - d;                                          // to the outside of the leg
            if (move.Length() > r) move = Vector3.Normalize(move) * r;
        }
        else move = d / dl * Math.Min(r - dl, r * 0.5f);
        if (mid) move *= 2;                                            // a bone's midpoint moves half as far as its tip
        float wa = 1 - s, wb = s, k = 1 / (wa * wa + wb * wb);   // the contact point moves by exactly `move`
        _p[pa] += move * (wa * k); _p[pb] += move * (wb * k);
    }

    /// The horse's capsules in the reference (pelvis) frame for this step, radius scaled by the mount-in weight.
    (Vector3 A, Vector3 B, float R)[] HorseCapsules(Matrix4x4[] anim, Matrix4x4 refInv, float dt, bool firstStep)
    {
        if (Horse == HorseShape.None) { _horseW = 0; return []; }
        var shape = Horse == HorseShape.Child ? ChildHorse : AdultHorse;
        float k = _riderPelvis / (Horse == HorseShape.Child ? ChildRefPelvis : AdultRefPelvis);
        var frame = _horseFrame >= 0 ? anim[_horseFrame] : Matrix4x4.Identity;
        frame = Normalize3(frame) * Matrix4x4.CreateTranslation(frame.Translation);
        // Fade in as the rider's pelvis reaches the saddle (mounting), out as it leaves (dismounting).
        Matrix4x4.Invert(frame, out var frameInv);
        var pel = Vector3.Transform(anim[_ref].Translation, frameInv) / (_riderPelvis / AdultRefPelvis);   // adult-horse units
        float d = MathF.Sqrt(pel.X * pel.X + pel.Z * pel.Z);
        float target = SmoothStep(0.75f, 0.30f, d) * SmoothStep(-0.65f, -0.25f, pel.Y);
        _horseW = firstStep ? target : _horseW + (target - _horseW) * Math.Min(1, dt * 10);
        if (_horseW < 0.02f) return [];
        var toRef = frame * refInv;
        // + a margin for the cloth's thickness and the sheet between strands (it spans chords across the barrel)
        return shape.Select(s => (Vector3.Transform(s.A * k, toRef), Vector3.Transform(s.B * k, toRef), (s.R + HorseMargin) * k * _horseW)).ToArray();
    }

    static float SmoothStep(float e0, float e1, float x)
    {
        float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// Closest points between segments p0p1 and q0q1, as parameters along each.
    static (float S, float T) ClosestSegSeg(Vector3 p0, Vector3 p1, Vector3 q0, Vector3 q1)
    {
        var d1 = p1 - p0; var d2 = q1 - q0; var r = p0 - q0;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        if (a < 1e-9f && e < 1e-9f) return (0, 0);
        float s, t;
        if (a < 1e-9f) { s = 0; t = Math.Clamp(f / e, 0, 1); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e < 1e-9f) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
            else
            {
                float b = Vector3.Dot(d1, d2), den = a * e - b * b;
                s = den > 1e-9f ? Math.Clamp((b * f - c * e) / den, 0, 1) : 0;
                t = (b * s + f) / e;
                if (t < 0) { t = 0; s = Math.Clamp(-c / a, 0, 1); }
                else if (t > 1) { t = 1; s = Math.Clamp((b - c) / a, 0, 1); }
            }
        }
        return (s, t);
    }

    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 0.99999f) return Quaternion.Identity;
        if (d < -0.99999f) return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Math.Abs(a.X) < 0.9f ? Vector3.Cross(a, Vector3.UnitX) : Vector3.Cross(a, Vector3.UnitY)), MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1 + d));
    }

    static Matrix4x4 Normalize3(Matrix4x4 m)
    {
        var x = Vector3.Normalize(new Vector3(m.M11, m.M12, m.M13));
        var y = Vector3.Normalize(new Vector3(m.M21, m.M22, m.M23));
        var z = Vector3.Normalize(new Vector3(m.M31, m.M32, m.M33));
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }
}
