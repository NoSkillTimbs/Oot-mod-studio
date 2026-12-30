using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Numerics;
using System.Text.RegularExpressions;
using OotModStudio.Import.Swap;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Physics;

/// Moving hair, and a tail, for a model from outside the game. The player's own cloth file already simulates strands (the cap, the
/// front, side and back hair), and an import draws none of them: each strand of the file's hair (a chain of bones under
/// its head) takes one of those over. The strand keeps its number of particles, links and bones, so the file keeps its
/// layout and the actor pack its settings; only its places and lengths become the new hair's:
///  * a point is told by how far along the old strand it is and its offset there, and put at the same share of the new one;
///  * lengths (links, bend links) are scaled by how far apart their particles are now, ranges by the strands' lengths;
///  * a bone the cloth writes keeps its place on its triangle: the file holds bone x inverse(T), where T's rows are the
///    triangle's first two corners from its centre, their cross product, and the centre;
///  * a bend link AB/CD holds C and D by the other's height over AB, A and B by where CD crosses;
///  * two locks that part on their way down (a long strand each side) are one sheet with a lock on each edge, its bones
///    tied to triangles on that edge: a bone in the middle would swing a lock out there like the end of a lever;
///  * a particle that rests inside one of the body's shapes is made thinner, or doesn't collide with that shape;
///  * a tail that rests behind a flat shape leaves it: the strap's lies on the front of Link's skirt and holds it before that;
///  * a tail takes the back of his skirt (<see cref="SkirtBack"/>), a second one the strap, and moves by its kind (<see cref="TailMove"/>).
/// The bones' bind poses move with the strand (<see cref="Binds"/>); the player's clips must leave them alone
/// (<see cref="Still"/>), and so must the player's helper-bone document, which has the last word on the strap's and the cap's
/// first bone (<see cref="Build.JointHelperSeat.ReExpress"/>), since the cloth takes its rest from where these put them.
/// Anyone else who is replaced: hair that strands of their own cloth fit goes on those; else they are lent the player's cloth
/// file whole, as a swap brings one (his bones added to the skeleton, <see cref="ClothPack"/> for the packs that name it).
public sealed class HairStrands
{
    /// A strand of the file's hair, in the game's space.
    public sealed class Strand
    {
        public required string Name { get; init; }
        public required Vector3[] Points { get; init; }
        /// The file's bones it is made of, and which of <see cref="Lines"/> each is on (two that hang side by side move as one).
        public required Dictionary<int, int> Of { get; init; }
        public required List<Vector3[]> Lines { get; init; }
        public float Width { get; init; }
        /// Half of how thick it is drawn, away from the head.
        public float Thick { get; init; }
        public float Length => Path.LengthOf(Points);
        public bool Back { get; init; }
        /// The separate rows of vertices that lie along it: with few of them it can't bend (<see cref="LowDetail"/>).
        public int Rows { get; init; }
        /// A tail: it hangs from the hips, not from the head.
        public bool Tail { get; init; }
        /// It rests in a pose it was given (<see cref="Rig.HangingParts"/>), which its own weight mustn't pull it out of.
        public bool Posed { get; internal set; }
        /// The joint of the arm a hung band is sewn to (<see cref="Rig.HangingParts"/>); null: it hangs from the hips.
        public string? Sleeve { get; internal set; }
        /// Hair that keeps the file's shape at rest (<see cref="Raise"/>). Not long hair that lies over the stowed equipment:
        /// that feature writes its rest places anew (<see cref="HairOverEquipment"/>), so it goes on hanging freely.
        public bool Held { get; internal set; }
        /// How a tail moves; null for hair.
        public TailMove? Move { get; internal set; }
    }

    /// A strand the player's cloth file simulates.
    sealed class Slot
    {
        public required GameCloth.Mesh Mesh { get; init; }
        public required HashSet<int> Particles { get; init; }
        public required List<string> Bones { get; init; }
        public required Vector3[] Points { get; init; }
        public required float Width { get; init; }
        /// The particles row by row from the fixed ones, each row from side to side (the back of the skirt's).
        public List<List<int>> Rows { get; init; } = [];
        public float Length => Path.LengthOf(Points);
        public bool Long => Own ? OnBack : Mesh.Name.EndsWith("Hood", StringComparison.Ordinal);
        /// A strand of someone else's own cloth, not the player's. <see cref="OnBack"/>: it knows the body's shapes, as his cap does.
        public bool Own { get; init; }
        public bool OnBack { get; init; }
        /// At the hips: the loose end of a strap, and the back of the skirt. An import draws neither, so a tail can have them.
        public bool Tail => !Own && (Skirt || Mesh.Name.EndsWith("_Belt", StringComparison.Ordinal));   // not the shoulder's: a child's has one, and it hangs from the chest
        public bool Skirt => !Own && Mesh.Name.EndsWith("Skirt", StringComparison.Ordinal);
    }

    /// Off until it is proven in the game.
    public static bool On { get; set; } = Environment.GetEnvironmentVariable("OMS_HAIR") == "1";

    /// A test's way to make planning ("plan") or writing the cloth ("write") fail.
    internal static Action<string>? Fault;

    public required IReadOnlyList<Strand> Strands { get; init; }
    public required IReadOnlyDictionary<string, Matrix4x4> Binds { get; init; }
    /// Strands of the file that stay stiff: there was no free one for them.
    public required IReadOnlyList<string> Stiff { get; init; }
    public IEnumerable<string> Bones => Binds.Keys;
    /// The bones the player's clips must leave alone: the strands' own, and those that carry a tail's from the hips (the
    /// belt the strap hangs from: his clips turn it with his sword belt, which swung the tail out to one side).
    public required IReadOnlyCollection<string> Still { get; init; }
    /// The meshes of the file the hair (not the tail) took.
    public IEnumerable<string> HairMeshes => _pairs.Where(p => !p.Strand.Tail).Select(p => p.Slot.Mesh.Name).Distinct();
    /// The stowed shield, sheath and sword are left to the equipment feature (<see cref="HairOverEquipment"/>): the hair
    /// keeps colliding with their shapes. Off (that feature switched off), a particle that rests in one doesn't.
    public bool GearToFeature { get; set; }
    /// Which strand of the file each strand of hair took (its mesh's name).
    internal IEnumerable<(Strand Strand, string Mesh)> Taken => _pairs.Select(p => (p.Strand, p.Slot.Mesh.Name));
    /// The same with the mesh's particles that carry it.
    internal IEnumerable<(Strand Strand, string Mesh, IReadOnlySet<int> Particles)> Carried => _pairs.Select(p => (p.Strand, p.Slot.Mesh.Name, (IReadOnlySet<int>)p.Slot.Particles));
    public string RomfsPath { get; private init; } = "";
    /// The skeleton with the bones of the player's cloth, for a character who is lent it; null for one's own cloth.
    public SkeletonMerge? Grown { get; private init; }
    /// The player's model, whose cloth it is.
    PreviewModel? _lender;
    /// What a bone of the cloth file is called in the built skeleton (a lent one can have another name there).
    string Named(string bone) => Grown?.ClothName(bone) ?? bone;
    byte[] _cloth = [];
    /// The body under the hair: its corners in the game's space, each with the bone that holds it most.
    readonly List<(Vector3 P, int Bone)> _body = [];
    List<(Strand Strand, Slot Slot, Placing Place)> _pairs = [];

    static readonly ConcurrentDictionary<string, (byte[] Cloth, PreviewModel Model)?> Files = new(StringComparer.OrdinalIgnoreCase);

    const float ShortestHair = 0.07f;
    /// How far long hair may swing from its rest (a share of its length there), and how firmly it is held to that.
    // long hair swings less and settles faster than Link's hood cloth, and keeps half a shape's radius off each body shape's axis
    const float Swing = 0.4f, Damp = 0.5f, Density = 15, Margin = 0.5f;
    /// The same for hair held in its shape: with more, an upright lock is thrown about by a run.
    const float HeldSwing = 0.25f, HangSwing = 0.32f;
    /// And no further than this in metres: the rest is drawn up along the head, but weight pulls straight down, so on a head bowed
    /// by 60 degrees a lock stands off by all of its room. Only long locks reach it; a hanging one may go further.
    const float HeldMost = 0.08f, HangMost = 0.14f;
    /// That share for a lock: a solid one (a quill, a spike) half as much, as its end would fold over at a hard stop.
    /// A thin one that hangs gets more: it comes to rest there by itself, and a run doesn't throw it about.
    static float RoomShare(Strand s)
    {
        float thin = Math.Clamp(1.25f - 2 * s.Thick / MathF.Max(s.Length, 0.01f), 0.5f, 1), hangs = Math.Clamp((-Vector3.Normalize(s.Points[^1] - s.Points[0]).Y - 0.7f) / 0.25f, 0, 1);
        // a veil is no lock: a sheet over a quarter of a metre wide would flip over the shoulder at a hard stop
        float wide = Math.Clamp(1 - (s.Width - 0.25f) / 0.35f, 0.4f, 1);
        return MathF.Min(wide * (HeldSwing * thin + (HangSwing - HeldSwing) * hangs * (2 * thin - 1)), (HeldMost + (HangMost - HeldMost) * hangs) / MathF.Max(s.Length, 0.01f));
    }
    /// A thick mane isn't a curtain that hangs plumb: falling in, it is squeezed together, so it is held too.
    static bool Solid(Strand s) => s.Thick > 0.15f * s.Length;
    /// How much of the long strand's length hair must have to take it: shorter hair squeezed onto its many particles has
    /// links of about 1 cm that stretch many times over when Link runs.
    const float LongShare = 0.45f;
    static readonly Regex Hair = new("hair|(^|_)hir|pony|braid|bang|fringe|ahoge|kami|ribbon|bandana|twin ?tail|pigtail", RegexOptions.IgnoreCase);
    static readonly Regex TailName = new(@"(?<!pony[ _.]?|twin[ _.]?|pig[ _.]?|side[ _.]?|de|re|cock|coat[ _.]?)tail(?!or|coat|[ _.]?light)|shippo", RegexOptions.IgnoreCase);
    static readonly Regex NotTail = new("coat|jacket|scarf|ribbon|bow(?!ser)|cape|cloak|skirt|dress|belt|cloth|shirt|sash|hair|hat|weapon|sword", RegexOptions.IgnoreCase);
    static readonly Regex NotHair = new(@"eye|brow|lash|lid|mouth|lip|cheek|chin|jaw|teeth|tooth|tongue|nose|iris|pupil|face|ear(?!ring)|antenna|helm|glass|visor|hat(?![a-z])|cap(?![a-z])|scouter|mask|horn|locator|attach|tear|neck|head", RegexOptions.IgnoreCase);
    /// Words that count only as a whole part of a name (LMayu, L_HoodAa): Mayumi is no eyebrow and a neighborhood no hood.
    static readonly Regex Between = new(@"[^A-Za-z]+|(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])");
    static readonly Regex Worn = new("^[lr]?(mayu|mayuge|mimi|nekomimi|usamimi|scarf|scarfs|scarves|muffler|hoods?)$", RegexOptions.IgnoreCase);
    /// Ears in Chinese, Japanese and Korean, but not what hangs on them or the hair beside them.
    static readonly Regex Ear = new("^(?!.*[髪髮发毛飾饰环環]).*(耳|ミミ|みみ|귀(?![걸고]))");
    static readonly Regex Limb = new("^[lr]?((up|low|upper|lower|fore)?arms?|hands?|fists?|fng|fingers?|thumb|elbow|wrist|clavicle|shoulder|legs?|thigh|knee|shin|calf|ankle|foot|feet|toes?|body|torso|chest|spine|pelvis|waist)$", RegexOptions.IgnoreCase);
    /// The part of a headband that lies on the head; only its ends hang loose.
    static readonly Regex Wrap = new("^(base|rim|knot)$", RegexOptions.IgnoreCase), Band = new("bandana", RegexOptions.IgnoreCase);
    static bool Has(string bone, Regex word) => Between.Split(bone).Any(word.IsMatch);
    static bool IsWrap(string bone) => Band.IsMatch(bone) && Has(bone, Wrap) && !Hair.IsMatch(Band.Replace(bone, ""));
    /// Eyebrows, ears, scarves, hoods and a headband's wrap: never hair, unless the bone's own name says hair too.
    static bool IsWorn(string bone) => (Has(bone, Worn) || Ear.IsMatch(bone)) && !Hair.IsMatch(bone) || IsWrap(bone);

    /// A bone named for hair itself, not for what is tied into it.
    public static bool IsHair(string bone) => Hair.IsMatch(TiedIn.Replace(bone, "")) && !IsWorn(bone);
    static readonly Regex TiedIn = new("ribbon|bandana", RegexOptions.IgnoreCase);

    // ------------------------------------------------------------------ what hair the file has

    /// The strands of hair of a fitted import; empty when its bones hold none.
    public static List<Strand> Find(SourceModel src, RigMapping map, IReadOnlyList<MeshData> fitted, PreviewModel target, Vector3 head)
    {
        int n = src.Bones.Count, th = target.Bone("Head");
        if (n == 0 || th < 0 || src.AutoRigged) return [];
        var heads = Enumerable.Range(0, n).Where(i => map.SourceToTarget[i] == th).ToHashSet();
        if (heads.Count == 0) return [];
        var kids = Enumerable.Range(0, n).ToLookup(i => src.Bones[i].Parent);
        var under = new bool[n];
        void Mark(int b) { if (under[b]) return; under[b] = true; foreach (int k in kids[b]) Mark(k); }
        foreach (int h in heads) Mark(h);
        if (Moved(src, fitted, under) is not { } place) return [];

        // each bone's corners
        var verts = new List<(Vector3 P, float W)>?[n];
        foreach (var (sm, fm) in Pairs(src, fitted))
            for (int v = 0; v < sm.VertexCount; v++)
                for (int k = 0; k < MeshData.MaxInfluences; k++)
                    if (sm.Weights[v * MeshData.MaxInfluences + k] is > 0.05f and var w && sm.BoneIndices[v * MeshData.MaxInfluences + k] is var b && b >= 0 && b < n && under[b])
                        (verts[b] ??= []).Add((fm.Positions[v], w));
        var held = new float[n];
        float Held(int b) => held[b] = (verts[b]?.Sum(x => x.W) ?? 0) + kids[b].Sum(Held);
        foreach (int h in heads.Where(h => !heads.Contains(src.Bones[h].Parent))) Held(h);

        Vector3 At(int b) => Vector3.Transform(src.Bones[b].BindWorld.Translation, place);
        // a bone that only holds the corners of the one it hangs on (hair_back_M1_sub on hair_back_M1_) is no strand beside
        // what goes on below: taken as one, a mane is cut into pieces that swing apart
        var twins = new Dictionary<int, int>();
        void Join(int at, List<int> live)
        {
            if (live.Count < 2) return;
            foreach (int k in live.Where(k => verts[k] != null && !kids[k].Any(x => held[x] > 0) && Vector3.Distance(At(k), At(at)) < Same).ToList())
            {
                if (live.Count == 1) break;
                (verts[at] ??= []).AddRange(verts[k]!); twins[k] = at; live.Remove(k);
            }
        }
        // the scalp: bones that sit in the head's own joint hold the hair on the skull. Moved, they tear it off, so a strand
        // starts below them. A ponytail can sit there too: its hair hangs, and nothing else grows from it
        bool Scalp(int b) => heads.Any(h => Vector3.Distance(At(h), At(b)) < 0.01f)
            && (verts[b] is not { } own || kids[b].Count(k => held[k] > 0) > 1 || own.Average(x => x.P.Y) > At(b).Y);

        var chains = new List<List<int>>();
        void Walk(int b)
        {
            if (map.SourceToTarget[b] >= 0) return;
            if (NotHair.IsMatch(src.Bones[b].Name) && !Hair.IsMatch(src.Bones[b].Name) || IsWorn(src.Bones[b].Name)) { Below(b); return; }
            var chain = new List<int>();
            for (int at = b; ;)
            {
                chain.Add(at);
                var next = kids[at].Where(k => map.SourceToTarget[k] < 0).ToList();
                var live = next.Where(k => held[k] > 0).ToList(); Join(at, live);
                if (live.Count > 1 || live.Count == 1 && IsWorn(src.Bones[live[0]].Name)) { foreach (int k in live) Walk(k); break; }   // several strands from one bone, or a hood on it
                if (next.Count == 0) break;
                at = live.Count == 1 ? live[0] : next[0];
            }
            chain.RemoveRange(0, chain.TakeWhile(Scalp).Count());
            if (chain.Any(x => verts[x] != null)) chains.Add(chain);
        }
        // a group bone named for the face or head (G_face_base, FaceJ) can hold the hair: look below it, and start only at
        // bones named as hair, so that eyes, jaw and cheeks never become strands
        void Below(int b) { foreach (int k in kids[b].Where(k => map.SourceToTarget[k] < 0)) if (Hair.IsMatch(src.Bones[k].Name)) Walk(k); else Below(k); }
        foreach (int h in heads) foreach (int k in kids[h].Where(k => !heads.Contains(k))) Walk(k);

        var found = new List<Strand>();
        foreach (var c in chains)
        {
            if (Made(src, c, verts, place, head, c.Any(b => Hair.IsMatch(src.Bones[b].Name))) is not { } strand) continue;
            foreach (var (twin, of) in twins) if (strand.Of.TryGetValue(of, out int line)) strand.Of[twin] = line;
            found.Add(strand);
        }
        found.RemoveAll(Ears(src, found, head).Contains);

        // strands down the back that hang side by side are one curtain
        for (bool again = true; again;)
        {
            again = false;
            for (int i = 0; i < found.Count && !again; i++)
                for (int j = i + 1; j < found.Count && !again; j++)
                {
                    var (a, b) = (found[i], found[j]);
                    if (!a.Back || !b.Back || a.Length > 1.7f * b.Length || b.Length > 1.7f * a.Length) continue;
                    // the longer they are, the further apart their ends may be
                    if (Vector3.Distance(a.Points[0], b.Points[0]) > 0.14f || Vector3.Distance(a.Points[^1], b.Points[^1]) > MathF.Max(0.22f, 0.75f * MathF.Min(a.Length, b.Length))) continue;
                    if (Vector3.Dot(Vector3.Normalize(a.Points[^1] - a.Points[0]), Vector3.Normalize(b.Points[^1] - b.Points[0])) < 0.7f) continue;
                    var of = new Dictionary<int, int>(a.Of); foreach (var (bone, l) in b.Of) of[bone] = l + a.Lines.Count;
                    var lines = a.Lines.Concat(b.Lines).ToList();
                    var mid = Enumerable.Range(0, 9).Select(k => lines.Select(l => new Path(l, head).Point(k / 8f * Path.LengthOf(l))).Aggregate(Vector3.Add) / lines.Count).ToArray();
                    found[i] = new() { Name = a.Name + " + " + b.Name, Points = mid, Of = of, Lines = lines, Rows = Math.Max(a.Rows, b.Rows), Back = true, Thick = MathF.Max(a.Thick, b.Thick), Width = (a.Width + b.Width) / 2 + Vector3.Distance(a.Points[^1], b.Points[^1]) / 2 };
                    found.RemoveAt(j); again = true;
                }
        }
        return [.. found.OrderByDescending(s => s.Length)];
    }

    /// Closer than this two bones are in one place.
    const float Same = 0.02f;

    /// Ears whose bones have no telling name (JOBJ_11 and JOBJ_13): a pair as long as each other that stands up on either side of
    /// the head. Side locks hang or stick out, and hair that says so stays hair.
    static HashSet<Strand> Ears(SourceModel src, List<Strand> found, Vector3 head)
    {
        var up = found.Where(s => !s.Of.Keys.Any(b => Hair.IsMatch(src.Bones[b].Name)) && MathF.Abs(s.Points[0].X - head.X) > 0.04f && Vector3.Normalize(s.Points[^1] - s.Points[0]).Y > 0.6f).ToList();
        Vector3 Over(Vector3 p) => new(2 * head.X - p.X, p.Y, p.Z);
        return [.. up.Where(a => up.Any(b => b != a && MathF.Abs(a.Length - b.Length) < 0.1f * a.Length && Vector3.Distance(Over(a.Points[0]), b.Points[0]) < Same && Vector3.Distance(Over(a.Points[^1]), b.Points[^1]) < 0.2f * a.Length))];
    }

    /// A chain of bones as a strand, as long as its corners reach; null for one too short or too thin to move.
    static Strand? Made(SourceModel src, List<int> chain, List<(Vector3 P, float W)>?[] verts, Matrix4x4 place, Vector3 from, bool named, bool tail = false)
    {
        var own = chain.SelectMany(b => verts[b] ?? []).ToList();
        if (own.Count < 8) return null;
        var pts = new List<Vector3>();
        foreach (int b in chain) { var p = Vector3.Transform(src.Bones[b].BindWorld.Translation, place); if (pts.Count == 0 || Vector3.Distance(p, pts[^1]) > 0.004f) pts.Add(p); }
        if (pts.Count == 1) pts.Add(own.Select(x => x.P).MaxBy(p => Vector3.Distance(p, pts[0])));
        // to where its corners end, not where its bones do
        var path = new Path([.. pts], from);
        var along = own.Select(x => path.At(x.P)).Order().ToList(); float end = along[(int)(0.98f * (along.Count - 1))];
        var line = path.Upto(end); float length = Path.LengthOf(line);
        // corners closer together along it than a twentieth of it are one row
        int rows = 0; float next = float.MinValue; foreach (float a in along) if (a > next) { rows++; next = a + end / 20; }
        if (length < (named ? ShortestHair : 1.5f * ShortestHair) || chain.Count < 2 && !named) return null;
        path = new Path(line, from);
        float wide = MathF.Sqrt(own.Average(x => { var (_, o) = path.Local(x.P); return o.Y * o.Y; })) * 1.6f;
        float thick = MathF.Sqrt(own.Average(x => { var (_, o) = path.Local(x.P); return o.Z * o.Z; })) * 1.3f;
        return new() { Rows = rows, Thick = thick, Name = src.Bones[chain[0]].Name, Points = line, Of = chain.ToDictionary(b => b, _ => 0), Lines = [line], Width = wide, Back = line.Average(p => p.Z) < from.Z - 0.02f, Tail = tail };
    }

    public static bool IsTail(string bone) => TailName.IsMatch(bone) && !NotTail.IsMatch(bone);

    /// The tails of a fitted import: chains of bones named so, anywhere but on the head, that the fit gave to no joint.
    /// A tail a limb hangs from is the body down to there (a snake's): the limb would stay behind and tear off when it
    /// swung, so a tail starts below the last limb.
    public static List<Strand> FindTails(SourceModel src, RigMapping map, IReadOnlyList<MeshData> fitted, PreviewModel target, Vector3 hips, IReadOnlyList<Rig.HangingParts.Row>? hung = null)
    {
        const int K = MeshData.MaxInfluences; int n = src.Bones.Count, th = target.Bone("Head"); var found = new List<Strand>();
        if (n == 0 || src.AutoRigged) return found;
        // what was hung is one whatever it is named
        var down = hung?.SelectMany(r => r.Bones).ToHashSet() ?? [];
        bool Named(int b) => map.SourceToTarget[b] < 0 && (IsTail(src.Bones[b].Name) || down.Contains(b));
        bool OnHead(int b) { for (int c = 0; b >= 0 && c++ <= n; b = src.Bones[b].Parent) if (map.SourceToTarget[b] is >= 0 and var t) return t == th; return false; }
        var kids = Enumerable.Range(0, n).ToLookup(i => src.Bones[i].Parent);
        if (!Enumerable.Range(0, n).Any(Named)) return found;
        var thick = ThickAsALimb(src, map, target, kids, Named); var carries = new bool?[n];
        // set before it is worked out: a file's bones can go round in a ring
        bool Carries(int b)
        {
            if (carries[b] is { } known) return known;
            carries[b] = false;
            return (carries[b] = map.SourceToTarget[b] >= 0 || !Named(b) && (Has(src.Bones[b].Name, Limb) || thick.Contains(b)) || kids[b].Any(Carries)).Value;
        }
        bool Free(int b) => Named(b) && !Carries(b);
        for (int top = 0; top < n; top++)
        {
            if (!Free(top) || src.Bones[top].Parent is >= 0 and var up && Free(up) || OnHead(top)) continue;
            // the longest way down from it; what branches off goes with the bone it leaves
            var under = new bool[n]; var all = new List<int>();
            void Mark(int b) { if (under[b] || map.SourceToTarget[b] >= 0) return; under[b] = true; all.Add(b); foreach (int k in kids[b]) Mark(k); }
            Mark(top);
            int Deep(int b) => 1 + kids[b].Where(k => under[k]).Select(Deep).DefaultIfEmpty(0).Max();
            var chain = new List<int>(); for (int b = top; b >= 0;) { chain.Add(b); b = kids[b].Where(k => under[k]).OrderByDescending(Deep).Select(k => (int?)k).FirstOrDefault() ?? -1; }
            if (Moved(src, fitted, under) is not { } place) continue;
            var verts = new List<(Vector3 P, float W)>?[n];
            int Joint(int b) { while (!chain.Contains(b)) b = src.Bones[b].Parent; return b; }
            foreach (var (sm, fm) in Pairs(src, fitted))
                for (int v = 0; v < sm.VertexCount; v++)
                    for (int k = 0; k < K; k++)
                        if (sm.Weights[v * K + k] is > 0.05f and var w && sm.BoneIndices[v * K + k] is var b && b >= 0 && b < n && under[b]) (verts[Joint(b)] ??= []).Add((fm.Positions[v], w));
            if (Made(src, chain, verts, place, hips, named: false, tail: true) is not { } tail) continue;
            // it grows from the middle of the body, at the hips and behind; a coat's two ends hang beside it
            var root = tail.Points[0];
            tail.Posed = all.Any(down.Contains); var band = hung?.FirstOrDefault(r => all.Contains(r.Bones[0])); if (band is { Cloth: true, OnArm: true }) tail.Sleeve = band.On;
            if (tail.Sleeve == null && (MathF.Abs(root.X - hips.X) > 0.06f || MathF.Abs(root.Y - hips.Y) > 0.3f || tail.Points.Average(q => q.Z) > hips.Z)) continue;
            foreach (int b in all) tail.Of[b] = 0;
            found.Add(tail);
        }
        return [.. found.OrderByDescending(s => s.Length)];
    }

    /// The limbs no name tells: a branch of at least two bones beside a tail that goes on, as long as the model's own
    /// forearm and nearly as thick. A tuft, a ring or a ribbon is shorter or thinner, or ends the tail.
    static HashSet<int> ThickAsALimb(SourceModel src, RigMapping map, PreviewModel target, ILookup<int, int> kids, Func<int, bool> tail)
    {
        const int K = MeshData.MaxInfluences; int n = src.Bones.Count; var limbs = new HashSet<int>();
        var branches = Enumerable.Range(0, n).Where(b => !tail(b) && map.SourceToTarget[b] < 0 && src.Bones[b].Parent is >= 0 and var p && tail(p) && kids[p].Any(tail)).ToList();
        if (branches.Count == 0) return limbs;
        int At(string g) => target.Bone(g) is >= 0 and var t ? Array.IndexOf(map.SourceToTarget, t) : -1;
        Vector3 P(int b) => src.Bones[b].BindWorld.Translation;
        // how long the bones' corners reach from the first, and how far off the line there they lie
        (float Long, float Thick) Size(HashSet<int> bones, Vector3 from, Vector3? to)
        {
            var own = new List<Vector3>();
            foreach (var m in src.Meshes.Where(m => m.BoneIndices.Length == m.VertexCount * K))
                for (int v = 0; v < m.VertexCount; v++) for (int k = 0; k < K; k++) if (m.Weights[v * K + k] > 0.5f && bones.Contains(m.BoneIndices[v * K + k])) own.Add(m.Positions[v]);
            if (own.Count < 8) return default;
            var axis = (to ?? own.MaxBy(q => Vector3.Distance(q, from))) - from; float length = axis.Length(); if (!(length > 1e-6f)) return default;
            axis /= length; var off = own.Select(q => (q - from - axis * Vector3.Dot(q - from, axis)).Length()).Order().ToList();
            return (length, off[off.Count / 2]);
        }
        var arms = new[] { "_L", "_R" }.Select(s => (A: At("Arm_2" + s), B: At("Wrist" + s))).Where(x => x.A >= 0 && x.B >= 0).Select(x => Size([x.A], P(x.A), P(x.B))).Where(x => x.Thick > 0).ToList();
        if (arms.Count == 0) return limbs;
        foreach (int b in branches)
        {
            var under = new HashSet<int>(); void Mark(int x) { if (map.SourceToTarget[x] < 0 && under.Add(x)) foreach (int k in kids[x]) Mark(k); }
            Mark(b); if (under.Count < 2) continue;
            var (reach, thick) = Size(under, P(b), null);
            if (reach >= arms.Min(a => a.Long) && thick >= 0.8f * arms.Min(a => a.Thick)) limbs.Add(b);
        }
        return limbs;
    }

    internal static IEnumerable<(MeshData Src, MeshData Fit)> Pairs(SourceModel src, IReadOnlyList<MeshData> fitted)
    {
        foreach (var f in fitted)
            if (src.Meshes.FirstOrDefault(m => m.Name == f.Name && m.VertexCount == f.VertexCount && m.BoneIndices.Length == m.VertexCount * MeshData.MaxInfluences) is { } s)
                yield return (s, f);
    }

    /// How the fit moved the head: the one transform that takes the file's head corners to the fitted ones. Null when there
    /// is none (a head put in pieces).
    static Matrix4x4? Moved(SourceModel src, IReadOnlyList<MeshData> fitted, bool[] under)
    {
        var used = new List<(Vector3 S, Vector3 F)>();
        foreach (var (s, f) in Pairs(src, fitted))
            for (int v = 0; v < s.VertexCount; v++)
            {
                bool all = true, any = false;
                for (int k = 0; k < MeshData.MaxInfluences; k++)
                    if (s.Weights[v * MeshData.MaxInfluences + k] > 0.01f) { any = true; int b = s.BoneIndices[v * MeshData.MaxInfluences + k]; all &= b >= 0 && b < under.Length && under[b]; }
                if (any && all) used.Add((s.Positions[v], f.Positions[v]));
            }
        if (used.Count < 12) return null;
        var c = used.Select(x => x.S).Aggregate(Vector3.Add) / used.Count; float size = used.Max(x => (x.S - c).Length());
        if (!(size > 0)) return null;
        var a = new double[4, 4]; var r = new double[4, 3];
        foreach (var (s, f) in used)
        {
            var q = (s - c) / size; double[] x = [q.X, q.Y, q.Z, 1], y = [f.X, f.Y, f.Z];
            for (int i = 0; i < 4; i++) { for (int j = 0; j < 4; j++) a[i, j] += x[i] * x[j]; for (int j = 0; j < 3; j++) r[i, j] += x[i] * y[j]; }
        }
        for (int i = 0; i < 4; i++)
        {
            int p = i; for (int k = i + 1; k < 4; k++) if (Math.Abs(a[k, i]) > Math.Abs(a[p, i])) p = k;
            if (Math.Abs(a[p, i]) < 1e-9 * used.Count) return null;
            if (p != i) { for (int j = 0; j < 4; j++) (a[i, j], a[p, j]) = (a[p, j], a[i, j]); for (int j = 0; j < 3; j++) (r[i, j], r[p, j]) = (r[p, j], r[i, j]); }
            for (int k = 0; k < 4; k++)
                if (k != i) { double f = a[k, i] / a[i, i]; for (int j = 0; j < 4; j++) a[k, j] -= f * a[i, j]; for (int j = 0; j < 3; j++) r[k, j] -= f * r[i, j]; }
        }
        float M(int i, int j) => (float)(r[i, j] / a[i, i]);
        var m = Matrix4x4.CreateTranslation(-c) * Matrix4x4.CreateScale(1 / size)
                * new Matrix4x4(M(0, 0), M(0, 1), M(0, 2), 0, M(1, 0), M(1, 1), M(1, 2), 0, M(2, 0), M(2, 1), M(2, 2), 0, M(3, 0), M(3, 1), M(3, 2), 1);
        return used.Average(x => Vector3.Distance(Vector3.Transform(x.S, m), x.F)) < 0.01f ? m : null;
    }

    // ------------------------------------------------------------------ which strand takes which

    /// The file's hair on the strands the character's cloth simulates, or on the player's. Null when there is nothing to move.
    /// <param name="skeleton">the built skeleton, the strands' bones still where the player has them</param>
    /// <param name="stay">strands that stay stiff, by name: they can't be held in their shape (<see cref="Check.HairSag"/>)</param>
    /// <param name="hold">strands to hold even over the stowed equipment: left to hang they fall too far</param>
    /// <param name="noCloth">there is hair or a tail, but no cloth that could safely move it on this character</param>
    public static HairStrands? Plan(Studio studio, ImportPlan plan, SkeletonMerge skeleton, out bool tooCoarse, out bool noCloth, IReadOnlyCollection<string>? stay = null, IReadOnlyCollection<string>? hold = null)
    {
        tooCoarse = noCloth = false; bool player = ModelSwap.IsPlayer(plan.TargetName);
        if (plan.Item != null || plan.Source.FromN64 || plan.Fitted.Whole || skeleton.Index("Head") is not (>= 0 and var h)) return null;
        Fault?.Invoke("plan");
        var head = skeleton.Bones[h].BindWorld.Translation;
        if (skeleton.Index("Head_2") is >= 0 and var h2) head = (head + skeleton.Bones[h2].BindWorld.Translation) / 2;
        var strands = Find(plan.Source, plan.Mapping, plan.Fitted.Meshes, plan.Target, head);
        // too coarse to bend: those stay stiff (a tail keeps its own rule)
        var coarse = strands.Where(s => LowDetail.Why(plan, s) != null).ToList();
        tooCoarse = coarse.Count > 0 && coarse.Count == strands.Count;
        strands.RemoveAll(coarse.Contains);
        if (stay != null) strands.RemoveAll(s => stay.Contains(s.Name));
        var hips = skeleton.Index("Waist") is >= 0 and var hw ? skeleton.Bones[hw].BindWorld.Translation : default;
        var body = plan.Fitted.Meshes.SelectMany(m => m.Positions).Select(p => p.Y).DefaultIfEmpty(0).ToList(); float tall = body.Max() - body.Min();
        var tails = FindTails(plan.Source, plan.Mapping, plan.Fitted.Meshes, plan.Target, hips, plan.Hanging?.Down);
        foreach (var t in tails)
        {
            var shape = TailShape.Of(plan.Source, plan.Fitted.Meshes, t, strands, hips); var hung = plan.Hanging?.Down.FirstOrDefault(r => t.Of.ContainsKey(r.Bones[0]));
            // a tail that was hung is still what the file has: one that hangs would count as hair sooner
            t.Move = TailMove.Of(hung == null ? shape : shape with { Down = hung.Shape.Down }, tall, hung is { Cloth: true } ? TailKind.Cloth : null);
            // held at rest where its weight would not leave it, at the edge of its room, it can go twice as far from there
            if (t.Posed && hung is not { Cloth: true }) t.Move = t.Move.Held();
        }
        strands.AddRange(tails);
        string path = ClothTransplant.RomfsPath(plan.RomfsPath);
        if (strands.Count == 0) return null;
        var file = Files.GetOrAdd(path, p => studio.Vanilla?.Read(p) is { } raw ? (studio.Game.Decompress(raw, p), plan.Target) : null) ?? default;
        if (player && file.Cloth == null) return null;
        List<(Strand, Slot)>? own = null; bool lent = false;
        if (!player && (file.Cloth == null || (own = OwnFit(studio, plan, file.Cloth, strands, skeleton)) == null))
        {
            // the packs that name the character's cloth are what tells the game to run it: without any there is nowhere to say so
            if (file.Cloth != null && Lent(studio) is { } his && SameTrunk(plan.Target, his.Model) && ClothPack.Actors(studio, plan.TargetName).Count > 0) (file, lent) = (his, true);
            // no lending: then at least what the character's own strands can carry, the rest stiff
            else if (file.Cloth == null || (own = OwnFit(studio, plan, file.Cloth, strands, skeleton, some: true)) == null) { noCloth = true; return null; }
        }
        var slots = own != null ? [] : Slots(file.Cloth!, file.Model);
        var was = file.Model.Bones[file.Model.Bone("Head")].BindWorld.Translation;
        if (file.Model.Bone("Head_2") is >= 0 and var m2) was = (was + file.Model.Bones[m2].BindWorld.Translation) / 2;

        var pairs = new List<(Strand, Slot, Placing)>(); var stiff = coarse.Select(s => s.Name).Concat(stay ?? []).ToList();
        var strap = file.Model.Bone("Waist") is >= 0 and var sw ? file.Model.Bones[sw].BindWorld.Translation : default;
        // hair the equipment feature counts as long (HairOverEquipment.BackHair's rule) takes the long strand whatever its
        // share of it: only that one can rest on the stowed equipment
        float chest = skeleton.Index("Spine_2") is >= 0 and var sp ? skeleton.Bones[sp].BindWorld.Translation.Y : float.MaxValue;
        float front = skeleton.Index("Toe_L") is >= 0 and var toe && skeleton.Index("Ankle_L") is >= 0 and var ankle && skeleton.Bones[toe].BindWorld.Translation.Z < skeleton.Bones[ankle].BindWorld.Translation.Z ? -1 : 1;
        bool Rests(Strand s) => s.Points.Max(p => p.Y) - s.Points.Min(p => p.Y) >= HairOverEquipment.LongHair * chest && s.Points.Skip(1).Any(p => p.Y < chest && p.Z * front < 0);
        bool Takes(Slot x, Strand s) => !x.Long || s.Length >= LongShare * x.Length || Rests(s);
        // one of a left and right pair
        bool Pair(Strand s) => strands.Any(o => o != s && !o.Tail && MathF.Abs(o.Length - s.Length) < 0.15f * s.Length && Vector3.Distance(o.Points[^1], s.Points[^1] * new Vector3(-1, 1, 1)) < 0.08f);
        bool Used(Slot x)
        {
            var own = x.Bones.Select(skeleton.Index).ToHashSet();
            return plan.Fitted.Meshes.Any(m => { for (int k = 0; k < m.Weights.Length && k < m.BoneIndices.Length; k++) if (m.Weights[k] > 0.01f && own.Contains(m.BoneIndices[k])) return true; return false; });
        }
        // the long strand is offered first to a single strand down the back that is long enough for it
        var hood = slots.FirstOrDefault(x => x.Long);
        foreach (var s in strands.Where(_ => own == null).OrderByDescending(s => hood != null && !s.Tail && s.Back && !Pair(s) && Takes(hood, s)))
        {
            if (s.Tail)
            {
                // the one with the most joints bends best; one the model itself hangs on (a skirt of its own) isn't free
                if (slots.Where(x => x.Tail && !Used(x) && (s.Sleeve == null || x.Skirt)).MaxBy(x => x.Bones.Count) is not { } on) { stiff.Add(s.Name); continue; }
                slots.Remove(on);
                // the skirt's cloth keeps its own shape, as much wider as longer: a long ribbon twists, and its bones with it
                float across = Math.Clamp(s.Width / MathF.Max(on.Width, 1e-3f), 0.4f, 1.6f); if (on.Skirt) across = MathF.Max(across, s.Length / on.Length);
                pairs.Add((s, on, new Placing(new Path(on.Points, strap), new Path(s.Points, hips), hips, across)));
                continue;
            }
            // the long one, which the body stops, for the hair down the back; one of a left and right pair takes a side's
            var slot = (Pair(s) ? null : slots.FirstOrDefault(x => x.Long && Takes(x, s)))
                       ?? (hood != null && slots.Contains(hood) && !Pair(s) && !Takes(hood, s)
                           // one refused the long strand: the short one nearest its own length is squeezed or drawn out least
                           ? slots.Where(x => !x.Long && !x.Tail).MinBy(x => MathF.Abs(x.Length - s.Length))
                           : slots.Where(x => !x.Long && !x.Tail).OrderBy(x => MathF.Sign(x.Points[^1].X - was.X) == MathF.Sign(s.Points[^1].X - head.X) ? 0 : 1).ThenByDescending(x => x.Bones.Count).ThenByDescending(x => x.Length).FirstOrDefault())
                       ?? slots.FirstOrDefault(x => !x.Tail && Takes(x, s));
            if (slot == null) { stiff.Add(s.Name); continue; }
            slots.Remove(slot);
            var place = new Placing(new Path(slot.Points, was), new Path(s.Points, head), head, Math.Clamp(s.Width / MathF.Max(slot.Width, 1e-3f), 0.4f, 1.6f));
            if (slot.Long && Part(s, place.To, head) is { } sides) { place = new Placing(place.From, place.To, head, 1) { Sides = sides }; Tie(place, slot); }
            pairs.Add((s, slot, place));
        }
        foreach (var (s, slot) in own ?? new())
        {
            var place = new Placing(new Path(slot.Points, was), new Path(s.Points, head), head, Math.Clamp(s.Width / MathF.Max(slot.Width, 1e-3f), 0.4f, 1.6f));
            if (slot.Long && Part(s, place.To, head) is { } sides) { place = new Placing(place.From, place.To, head, 1) { Sides = sides }; Tie(place, slot); }
            pairs.Add((s, slot, place));
        }
        if (pairs.Count == 0) return null;
        foreach (var (s, slot, _) in pairs) s.Held = !s.Tail && !(player && slot.Long && Rests(s) && !Solid(s) && hold?.Contains(s.Name) != true);
        // all of his cloth bones come along, as in a swap (the file names them); only those that carry hair get a skinning matrix
        var grown = !lent ? null : SkeletonMerge.Plan(plan.Target, file.Model, skeleton.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().BindWorld.Translation, StringComparer.Ordinal), useMadeFromJoints: false,
            clothBones: new ClothFile(file.Cloth!).BoneNames, smoothBones: pairs.SelectMany(p => p.Item2.Bones).ToHashSet(StringComparer.Ordinal));
        var binds = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
        foreach (var (_, slot, place) in pairs)
            foreach (var b in slot.Bones) binds[grown?.ClothName(b) ?? b] = place.Ties.TryGetValue(b, out var tie) ? place.On(tie.Side, tie.Share) : place.Bone(file.Model.Bones[file.Model.Bone(b)].BindWorld);
        // the character's clips know nothing of lent bones
        return new() { Still = lent ? [] : StillOf(file.Model, binds.Keys), Strands = pairs.Select(p => p.Item1).ToList(), Binds = binds, Stiff = stiff, RomfsPath = path, _cloth = file.Cloth!, _pairs = pairs, Grown = grown, _lender = lent ? file.Model : null };
    }

    // ------------------------------------------------------------------ someone else than the player

    /// How much shorter or longer than a strand of the character's own cloth hair may be to go on it: further off, its few
    /// particles are squeezed or drawn out.
    const float OwnShort = 0.45f, OwnLong = 1.8f;
    /// Hair longer than this reaches the body, and needs a strand that knows its shapes.
    const float PastTheHead = 0.3f;

    /// Each strand of the import's hair with one of the character's own cloth; null unless every one finds a fitting one (<paramref name="some"/>: unless one does). A tail
    /// never does: skirts are cut in too many ways for the back of one to be told from outside.
    static List<(Strand, Slot)>? OwnFit(Studio studio, ImportPlan plan, byte[] cloth, List<Strand> strands, SkeletonMerge skeleton, bool some = false)
    {
        if (!some && strands.Any(s => s.Tail)) return null;
        var free = OwnSlots(cloth, plan.Target); var ruled = ClothPack.HelperBones(studio, plan.TargetName);
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in plan.Fitted.Meshes) for (int k = 0; k < m.Weights.Length && k < m.BoneIndices.Length; k++) if (m.Weights[k] > 0.01f && m.BoneIndices[k] is >= 0 and var b && b < skeleton.Bones.Count) drawn.Add(skeleton.Bones[b].Name);
        // one the helper-bone document turns, or the import itself hangs on, isn't free
        free.RemoveAll(x => x.Bones.Any(b => ruled.Contains(b) || drawn.Contains(b)));
        var res = new List<(Strand, Slot)>();
        foreach (var s in strands.Where(s => !s.Tail).OrderByDescending(s => s.Length))
        {
            if (free.Where(x => s.Length >= OwnShort * x.Length && s.Length <= OwnLong * x.Length && (x.Long || s.Length <= PastTheHead)).MinBy(x => MathF.Abs(MathF.Log(x.Length / s.Length))) is not { } slot) { if (some) continue; return null; }
            // a mesh is set for the strand it carries
            free.RemoveAll(x => x.Mesh == slot.Mesh && (x == slot || x.Long)); res.Add((s, slot));
        }
        return res.Count > 0 ? res : null;
    }

    /// The strands of a character's cloth that hang from the back or sides of the head and can bend: at least three bones and
    /// three rows below the fixed one.
    static List<Slot> OwnSlots(byte[] cloth, PreviewModel model)
    {
        if (model.Bone("Head") is not (>= 0 and var h)) return [];
        var head = model.Bones[h].BindWorld.Translation; bool OnHead(string b) { for (int i = model.Bone(b); i >= 0; i = model.Bones[i].Parent) if (i == h) return true; return false; }
        return [.. Slots(cloth, model, own: true).Where(x => x.Bones.Count >= 3 && x.Points.Length >= 4 && x.Bones.All(OnHead) && x.Points[0].Z < head.Z + 0.03f)];
    }

    /// The player's cloth, and his model.
    static (byte[] Cloth, PreviewModel Model)? Lent(Studio studio) => Files.GetOrAdd("lent", _ =>
        studio.Vanilla is { } v && Mods.ResourcePaths.Cloth(Lender) is var c && v.Read(c) is { } raw && $"Model/{Lender}.{Lender}.bfres.zs" is var m && v.Read(m) is { } model
            ? (studio.Game.Decompress(raw, c), PreviewModelLoader.Load(studio.Game.Decompress(model, m), Lender)) : null);

    /// The body's shapes in his cloth are laid in the frames of his bones: someone whose trunk is built otherwise would have them askew.
    static bool SameTrunk(PreviewModel a, PreviewModel b) => new[] { "Head", "Spine_1", "Spine_2", "Waist", "Clavicle_L", "Clavicle_R" }.All(n =>
        a.Bone(n) is >= 0 and var i && b.Bone(n) is >= 0 and var j && Matrix4x4.Decompose(a.Bones[i].BindWorld, out _, out var p, out _) && Matrix4x4.Decompose(b.Bones[j].BindWorld, out _, out var q, out _) && MathF.Abs(Quaternion.Dot(p, q)) > 0.966f);   // 30 degrees

    /// The two edges of a strand whose locks part: the middle of the locks on each side. Null for one that stays together.
    static Path[]? Part(Strand s, Path mid, Vector3 head)
    {
        if (s.Lines.Count < 2 || s.Lines.Max(a => s.Lines.Max(b => Vector3.Distance(a[^1], b[^1]))) < 0.16f) return null;
        var sides = s.Lines.ToLookup(l => SideOf(l, mid));
        Path Middle(IEnumerable<Vector3[]> lines) { var p = lines.Select(l => new Path(l, head)).ToList(); return new Path([.. Enumerable.Range(0, 9).Select(k => p.Select(x => x.Point(k / 8f * x.Length)).Aggregate(Vector3.Add) / p.Count)], head); }
        return sides[0].Any() && sides[1].Any() ? [Middle(sides[0]), Middle(sides[1])] : null;
    }

    static int SideOf(Vector3[] line, Path mid) => Vector3.Transform(line[^1] - mid.Point(mid.Length), Matrix4x4.Transpose(mid.Frame(mid.Length))).Y < 0 ? 0 : 1;

    /// Three bones down each edge, each on a triangle that has two corners there.
    static void Tie(Placing place, Slot slot)
    {
        var m = slot.Mesh; float[] wants = [0.15f, 0.5f, 0.85f]; if (slot.Bones.Count < 2 * wants.Length) { place.Sides = null; return; }
        for (int side = 0; side < 2; side++)
        {
            var on = new List<(int Tri, float Share)>();
            for (int t = 0; t * 3 + 2 < m.Triangles.Length; t++)
            {
                var edge = m.Triangles.Skip(t * 3).Take(3).Where(p => slot.Particles.Contains(p) && place.Edge(m.Rest[p]).Side == side).Select(p => place.Edge(m.Rest[p]).Share).ToList();
                if (edge.Count == 2 && MathF.Abs(edge[0] - edge[1]) > 0.02f) on.Add((t, edge.Average()));
            }
            if (on.Count < wants.Length) { place.Ties.Clear(); place.Sides = null; return; }
            for (int k = 0; k < wants.Length; k++)
            {
                var best = on.MinBy(x => MathF.Abs(x.Share - wants[k])); on.Remove(best);
                place.Ties[slot.Bones[2 * k + side]] = (best.Tri, side, best.Share);
            }
        }
    }

    /// The bones of a saved import that carry its own hair and tail: all of every strand of the player's that has a bone no longer
    /// resting turned as his does (the end of one can still lie in line with the bone before). Empty for an import without.
    public static List<string> BonesOf(PreviewModel player, PreviewModel import, byte[] cloth)
    {
        bool Turned(string b) => import.Bone(b) is >= 0 and var i && MathF.Abs(Quaternion.Dot(player.Bones[player.Bone(b)].Rotation, import.Bones[i].Rotation)) < 0.9999f;
        return [.. Slots(cloth, player).Where(s => s.Bones.Any(Turned)).SelectMany(s => s.Bones).Where(b => import.Bone(b) >= 0).Distinct().Order(StringComparer.Ordinal)];
    }

    /// Those bones and the ones that carry a tail's from the hips (<see cref="Still"/>).
    public static List<string> StillOf(PreviewModel player, IEnumerable<string> bones)
    {
        var still = bones.ToHashSet(StringComparer.Ordinal);
        foreach (var b in still.Where(b => b.Contains("Belt", StringComparison.Ordinal) || b.Contains("Skirt", StringComparison.Ordinal)).ToList())
            for (int i = player.Bones[player.Bone(b)].Parent; i >= 0 && player.Bones[i].Name.StartsWith("Ph_", StringComparison.Ordinal); i = player.Bones[i].Parent) still.Add(player.Bones[i].Name);
        return [.. still.Order(StringComparer.Ordinal)];
    }

    // ------------------------------------------------------------------ what Link's cloth file has for them (the names here are his alone)

    /// Whose cloth a character without fitting strands is lent: the one whose strands are proven with imports' hair and tails.
    internal const string Lender = "Player_Adult";

    /// <param name="own">every strand of another character's cloth, whatever its name</param>
    static List<Slot> Slots(byte[] bphcl, PreviewModel model, bool own = false)
    {
        var res = new List<Slot>(); var cf = new ClothFile(bphcl); var gc = new GameCloth(cf);
        int Deep(string b) { int d = 0; for (int i = model.Bone(b); i >= 0; i = model.Bones[i].Parent) d++; return d; }
        if (!own && gc.Meshes.FirstOrDefault(m => m.Name.EndsWith("Skirt", StringComparison.Ordinal)) is { } skirt && SkirtBack(cf, skirt, model) is { } hem) res.Add(hem);
        foreach (var m in gc.Meshes.Where(m => own || m.Name.Contains("Hair", StringComparison.Ordinal) || m.Name.EndsWith("Hood", StringComparison.Ordinal) || m.Name.EndsWith("_Belt", StringComparison.Ordinal)))
        {
            var file = cf.Meshes.First(x => x.Name == m.Name);
            if (file.SimCloths.Count != 1 || file.Skeleton == null || ClothSkin.Read(cf, file) == null) continue;
            var near = new HashSet<int>[m.Rest.Length]; for (int i = 0; i < near.Length; i++) near[i] = [];
            for (int t = 0; t + 2 < m.Triangles.Length; t += 3)
                for (int k = 0; k < 3; k++) { int a = m.Triangles[t + k], b = m.Triangles[t + (k + 1) % 3]; near[a].Add(b); near[b].Add(a); }
            var seen = new HashSet<int>();
            for (int start = 0; start < near.Length; start++)
            {
                if (!seen.Add(start)) continue;
                var part = new HashSet<int> { start }; var todo = new Queue<int>([start]);
                while (todo.TryDequeue(out int p)) foreach (int q in near[p]) if (part.Add(q)) { seen.Add(q); todo.Enqueue(q); }
                var bones = m.BoneTriangles.Where(b => part.Contains(b.A) && model.Bone(b.Bone) >= 0).Select(b => b.Bone).Distinct().ToList();
                // row by row from the fixed ones
                var row = part.Where(p => m.Fixed[p]).ToList(); if (row.Count == 0 || bones.Count < 2) continue;
                var done = new HashSet<int>(row); var line = new List<Vector3>(); float wide = 0;
                while (row.Count > 0)
                {
                    var c = row.Select(p => m.Rest[p]).Aggregate(Vector3.Add) / row.Count; line.Add(c); wide = MathF.Max(wide, row.Max(p => Vector3.Distance(m.Rest[p], c)));
                    row = row.SelectMany(p => near[p]).Distinct().Where(done.Add).ToList();
                }
                if (line.Count > 1) res.Add(new() { Mesh = m, Particles = part, Bones = [.. bones.OrderBy(Deep)], Points = [.. line], Width = wide,
                    Own = own, OnBack = own && part.Count == near.Length && m.Colliders.Any(c => c.Bone.StartsWith("Spine_", StringComparison.Ordinal)) });
            }
        }
        return res;
    }

    /// The back of the player's skirt as a strand for a tail: the piece of the cloth within 45 degrees of straight behind, and
    /// the bones down its middle. It hangs from the hips, has four joints (a child's three) and five rows below the fixed one
    /// where the strap has two and two. The rest of the skirt lets go of it when it is written.
    static Slot? SkirtBack(ClothFile cf, GameCloth.Mesh m, PreviewModel model)
    {
        var file = cf.Meshes.First(x => x.Name == m.Name); var top = Enumerable.Range(0, m.Rest.Length).Where(p => m.Fixed[p]).Select(p => m.Rest[p]).ToList();
        if (file.SimCloths.Count != 1 || file.Skeleton == null || top.Count == 0 || ClothSkin.Read(cf, file) == null) return null;
        var mid = top.Aggregate(Vector3.Add) / top.Count;
        var part = Enumerable.Range(0, m.Rest.Length).Where(p => m.Rest[p] - mid is var d && -d.Z > MathF.Abs(d.X)).ToHashSet();
        var bones = m.BoneTriangles.Where(b => part.Contains(b.A) && part.Contains(b.B) && part.Contains(b.C) && model.Bone(b.Bone) is >= 0 and var i && MathF.Abs(model.Bones[i].BindWorld.Translation.X - mid.X) < 0.02f).Select(b => b.Bone).Distinct().ToList();
        var near = new HashSet<int>[m.Rest.Length]; for (int i = 0; i < near.Length; i++) near[i] = [];
        for (int t = 0; t + 2 < m.Triangles.Length; t += 3)
            for (int k = 0; k < 3; k++) { int a = m.Triangles[t + k], b = m.Triangles[t + (k + 1) % 3]; if (part.Contains(a) && part.Contains(b)) { near[a].Add(b); near[b].Add(a); } }
        // row by row from the fixed ones; one that hangs only on the rest of the skirt stays with that
        var row = part.Where(p => m.Fixed[p]).ToList(); var done = new HashSet<int>(row); var line = new List<Vector3>(); var rows = new List<List<int>>(); float wide = 0;
        while (row.Count > 0)
        {
            rows.Add([.. row.OrderBy(p => m.Rest[p].X)]);
            var c = row.Select(p => m.Rest[p]).Aggregate(Vector3.Add) / row.Count; line.Add(c); wide = MathF.Max(wide, row.Max(p => MathF.Abs(m.Rest[p].X - c.X)));
            row = row.SelectMany(p => near[p]).Distinct().Where(done.Add).ToList();
        }
        int Deep(string b) { int d = 0; for (int i = model.Bone(b); i >= 0; i = model.Bones[i].Parent) d++; return d; }
        return bones.Count < 2 || line.Count < 3 ? null : new() { Mesh = m, Particles = done, Bones = [.. bones.OrderBy(Deep)], Points = [.. line], Width = wide, Rows = rows };
    }

    // ------------------------------------------------------------------ the drawn hair

    /// The parts with the hair's weights on the strands' bones, from the head at its root to the last bone at its tip.
    public List<MeshData> Weigh(IReadOnlyList<MeshData> parts, SourceModel src, SkeletonMerge skeleton, out int corners)
    {
        const int K = MeshData.MaxInfluences; corners = 0;
        var at = new Dictionary<int, (Path Line, (float S, int Bone)[] Stops, float Length)>(); var rigid = new HashSet<int>();
        foreach (var (s, slot, place) in _pairs)
        {
            var to = new Path(s.Points, place.Head);
            if (place.Sides != null)
            {
                foreach (var (bone, line) in s.Of)
                {
                    int side = SideOf(s.Lines[line], to);
                    at[bone] = (new Path(s.Lines[line], place.Head), place.Ties.Where(t => t.Value.Side == side).Select(t => (S: t.Value.Share, Bone: skeleton.Index(Named(t.Key)))).Where(x => x.Bone >= 0).OrderBy(x => x.S).ToArray(), Path.LengthOf(s.Lines[line]));
                }
                continue;
            }
            var stops = slot.Bones.Select(Named).Select(b => (S: to.At(Binds[b].Translation) / s.Length, Bone: skeleton.Index(b))).Where(x => x.Bone >= 0).OrderBy(x => x.S).ToArray();
            // the same mix of bones all along can't bend it: the two in the middle, which turn as the whole of it does
            if (s.Move is { Rigid: true } && stops.Length >= 2) { stops = [.. stops.Skip((stops.Length - 1) / 2).Take(2)]; rigid.UnionWith(s.Of.Keys); }
            if (stops.Length > 0) foreach (var (bone, line) in s.Of) at[bone] = (new Path(s.Lines[line], place.Head), stops, Path.LengthOf(s.Lines[line]));
        }
        _body.Clear();
        var res = new List<MeshData>(); var mix = new Dictionary<int, float>();
        void Add(int b, float x) { if (x > 0) mix[b] = mix.GetValueOrDefault(b) + x; }
        foreach (var f in parts)
        {
            var sm = src.Meshes.FirstOrDefault(m => m.Name == f.Name && m.VertexCount == f.VertexCount && m.BoneIndices.Length == m.VertexCount * K);
            if (sm == null || f.BoneIndices.Length != f.VertexCount * K) { res.Add(f); continue; }
            int[]? bi = null; float[]? bw = null;
            for (int v = 0; v < f.VertexCount; v++)
            {
                mix.Clear(); float hair = 0, root = 0;
                for (int k = 0; k < K; k++)
                {
                    float w = sm.Weights[v * K + k];
                    if (w <= 0 || !at.TryGetValue(sm.BoneIndices[v * K + k], out var on)) continue;
                    hair += w; float s = on.Line.At(f.Positions[v]) / on.Length;
                    if (rigid.Contains(sm.BoneIndices[v * K + k])) { float t = Math.Clamp(s / RigidRoot, 0, 1); foreach (var stop in on.Stops) Add(stop.Bone, w * t / on.Stops.Length); root += w * (1 - t); continue; }
                    int i = Array.FindLastIndex(on.Stops, x => x.S <= s);
                    if (i < 0) { float t = Math.Clamp(s / MathF.Max(on.Stops[0].S, 1e-3f), 0, 1); Add(on.Stops[0].Bone, w * t); root += w * (1 - t); }
                    else if (i == on.Stops.Length - 1) Add(on.Stops[i].Bone, w);
                    else { float t = (s - on.Stops[i].S) / MathF.Max(on.Stops[i + 1].S - on.Stops[i].S, 1e-4f); Add(on.Stops[i].Bone, w * (1 - t)); Add(on.Stops[i + 1].Bone, w * t); }
                }
                if (mix.Count == 0)
                {
                    int most = 0; for (int k = 1; k < K; k++) if (f.Weights[v * K + k] > f.Weights[v * K + most]) most = k;
                    _body.Add((f.Positions[v], f.BoneIndices[v * K + most]));
                    continue;
                }
                float rest = Math.Clamp(1 - hair, 0, 1) + root;
                for (int k = 0; k < K; k++) if (f.Weights[v * K + k] is > 0 and var w) Add(f.BoneIndices[v * K + k], w * rest);
                var top = mix.Where(x => x.Value > 1e-3f).OrderByDescending(x => x.Value).Take(K).ToList(); float sum = top.Sum(x => x.Value);
                bi ??= (int[])f.BoneIndices.Clone(); bw ??= (float[])f.Weights.Clone();
                for (int k = 0; k < K; k++) { bi[v * K + k] = k < top.Count ? top[k].Key : 0; bw[v * K + k] = k < top.Count ? top[k].Value / sum : 0; }
                corners++;
            }
            res.Add(bi == null ? f : Build.BuiltModel.WithWeights(f, bi, bw!));
        }
        return res;
    }

    // ------------------------------------------------------------------ the cloth file

/// Over this share of a stiff tail its root goes over from the hips to it.
    const float RigidRoot = 0.12f;

    /// Where a tail's point must be drawn to so that it rests where the model has it: its weight carries it to the edge of its
    /// room, all of it when it points back or up, none when it hangs (it hangs from its root then).
    /// <param name="full">a tail on a slope too: its links bear only what pulls along it, and what is left takes it to the edge of its room</param>
    static Vector3 Lift(Path tail, float s, float room, bool full = false)
    {
        var f = tail.Frame(s); var t = new Vector3(f.M11, f.M12, f.M13); float down = MathF.Max(0, -t.Y);
        var up = Vector3.UnitY + t * down; if (full) up /= MathF.Max(up.Length(), 0.15f);
        return room * up;
    }

    /// Draws each particle's rest up by as much as it may move: its weight carries it to the bottom of its room, and that is then
    /// where the file has it. Without this a lock that stands up or sticks out folds down by its whole room.
    static void Raise(ClothFile c, ClothSkin skin, Dictionary<int, int> particle, Dictionary<int, float> by)
    {
        if (by.Count == 0) return;
        foreach (var (i, v) in skin.Vertices)
            if (particle.TryGetValue(i, out int p) && by.TryGetValue(p, out float up)) ClothSkin.Pack(ClothSkin.Unpack(v.Packed) + up * Vector3.UnitY).CopyTo(v.Packed, 0);
        skin.WriteInPlace(c);
    }

    /// The player's cloth file with the strands on the new hair.
    /// <param name="held">false: hair hangs as its weight takes it, to see how far that is from the file's shape</param>
    public byte[] Write(SkeletonMerge skeleton, bool held = true)
    {
        Fault?.Invoke("write");
        var c = new ClothFile(_cloth); var t = c.Tag;
        // by the names the cloth file has
        var bind = Grown != null ? skeleton.FromMadeFrom.ToDictionary(x => x.Key, x => skeleton.Bones[x.Value].BindWorld, StringComparer.Ordinal)
                                 : skeleton.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => g.First().BindWorld, StringComparer.Ordinal);
        foreach (var group in _pairs.GroupBy(p => p.Slot.Mesh.Name))
        {
            var mesh = c.Meshes.First(m => m.Name == group.Key); var old = group.First().Slot.Mesh; var sk = mesh.Skeleton!;
            var oldBind = c.PoseWorld(sk);
            Matrix4x4 Now(int i) => bind.TryGetValue(sk.Bones[i].Name, out var w) ? w : oldBind[i];
            // the strands of this mesh nothing took go along with the head
            var carried = Matrix4x4.Identity;
            foreach (var hn in new[] { "Head_2", "Head" })
                if (sk.Index(hn) is >= 0 and var hi && Matrix4x4.Invert(oldBind[hi], out var ih)) { carried = ih * Now(hi); break; }
            Placing? Of(int p) => group.FirstOrDefault(g => g.Slot.Particles.Contains(p)).Place;
            Vector3 Put(int p, Vector3 x) => Of(p) is { } at ? at.Point(x) : Vector3.Transform(x, carried);
            var rest = old.Rest.Select((x, i) => Put(i, x)).ToArray();

            int At(ClothFile.Obj o, string f) => o.Offset + c.Fld(o, f).Offset;
            // a tail has its own room to move in, and is drawn to where its weight lets it rest in place
            float RoomOf(Placing at, int p) => group.First(g => g.Place == at).Strand.Move is { } move && !old.Fixed[p] ? MathF.Max(0.01f, move.Swing * at.To.Length * MathF.Pow(Math.Clamp(at.Edge(old.Rest[p]).Share, 0, 1), move.Free)) : 0;
            Vector3 Drawn(int p, Vector3 x) => Of(p) is { } at && RoomOf(at, p) is > 0 and var room ? Put(p, x) + Lift(at.To, at.Edge(old.Rest[p]).Share * at.To.Length, room, group.First(g => g.Place == at).Strand.Posed) : Put(p, x);
            // the skin that places each particle's rest
            var skin = ClothSkin.Read(c, mesh)!; var toModel = skin.SkinToModel(c); var particle = skin.Particles(c, old.Rest);
            int hold = group.First().Slot.Skirt ? skin.Vertices.First(v => particle.TryGetValue(v.Key, out int q) && old.Fixed[q] && Of(q) != null).Value.Influences.MaxBy(x => x.W).Sub : 0;
            // two of the skirt's own bones, which nothing drawn needs any more, are the sleeve's and the back's instead
            int sleeve = -1, trunk = -1, armBone = group.First().Strand.Sleeve is { } joint ? sk.Index(joint) : -1, trunkBone = sk.Index("Spine_2");
            if (armBone >= 0 && trunkBone >= 0) { var free = Enumerable.Range(0, skin.Subset.Count).Where(k => k != hold).Take(2).ToList(); if (free.Count == 2) (sleeve, trunk) = (free[0], free[1]); }
            foreach (var (i, v) in skin.Vertices)
            {
                var x = Vector3.Transform(ClothSkin.Unpack(v.Packed), toModel);
                int p = particle.TryGetValue(i, out int q) ? q : Enumerable.Range(0, old.Rest.Length).MinBy(k => Vector3.DistanceSquared(old.Rest[k], x));
                ClothSkin.Pack(Drawn(p, x)).CopyTo(v.Packed, 0);
                // the skirt turns with the legs, a tail only with what the skirt is fixed to
                if (group.First().Slot.Skirt && Of(p) != null) v.Influences = [(hold, 255)];
                // a band on a sleeve starts there and hangs beside the back: an arm that swings doesn't throw its end about
                if (sleeve >= 0 && Of(p) is { } on) { int arm = (int)MathF.Round(255 * Rig.HangingPose.OnArm(on.Edge(old.Rest[p]).Share)); v.Influences = [(sleeve, arm), (trunk, 255 - arm)]; }
            }
            var op = c.ItemObj(skin.Operator); var (bf, _, _) = c.Arr(op, "boneFromSkinMeshTransforms");
            // below the shoulders hair down the back rests on the back, not where the head carries it: the head turns on the
            // body, and a rest that turned with it would lie inside the shoulders
            var (subset, _, _) = c.Arr(op, "transformSubset"); int back = sk.Index("Spine_2"); bool lies = false;
            float shoulders = new[] { "Clavicle_L", "Clavicle_R" }.Select(sk.Index).Where(i => i >= 0).Select(i => Now(i).Translation.Y).DefaultIfEmpty(float.MinValue).Max();
            for (int k = 0; k < skin.Subset.Count; k++)
            {
                int b = skin.Subset[k];
                if (back >= 0 && group.First().Slot.Long && group.First().Strand.Back && Binds.ContainsKey(Named(sk.Bones[b].Name)) && Now(b).Translation.Y < shoulders)
                { b = back; lies = true; BinaryPrimitives.WriteUInt16LittleEndian(t.Data.AsSpan(c.Elem(subset, k).Offset), (ushort)b); }
                if (k == sleeve || k == trunk) { b = k == sleeve ? armBone : trunkBone; BinaryPrimitives.WriteUInt16LittleEndian(t.Data.AsSpan(c.Elem(subset, k).Offset), (ushort)b); }
                c.SetMatrix(c.Elem(bf, k).Offset, Matrix4x4.Invert(Now(b), out var inv) ? inv : Matrix4x4.Identity);
            }
            skin.WriteInPlace(c);
            if (lies) ClothCollidables.MarkRead(c, mesh, back, "hclObjectSpaceSkinPOperator");
            if (sleeve >= 0) foreach (int b in new[] { armBone, trunkBone }) ClothCollidables.MarkRead(c, mesh, b, "hclObjectSpaceSkinPOperator");

            // the bones on their triangles
            var deform = c.ItemObj(mesh.Operators.First(o => o.Class == "hclSimpleMeshBoneDeformOperator").Item); var (lb, nlb, _) = c.Arr(deform, "localBoneTransforms");
            var (pairs, _, _) = c.Arr(deform, "triangleBonePairs"); var ties = group.SelectMany(g => g.Place.Ties).ToDictionary(x => x.Key, x => x.Value.Tri, StringComparer.Ordinal);
            for (int i = 0; i < nlb && i < old.BoneTriangles.Count; i++)
            {
                var (bone, p, q, r) = old.BoneTriangles[i];
                if (ties.TryGetValue(bone, out int tri))
                {
                    (p, q, r) = (old.Triangles[tri * 3], old.Triangles[tri * 3 + 1], old.Triangles[tri * 3 + 2]);
                    BinaryPrimitives.WriteUInt16LittleEndian(t.Data.AsSpan(At(c.Elem(pairs, i), "triangleOffset")), (ushort)(tri * 6));
                }
                if (Matrix4x4.Invert(Triangle(rest[p], rest[q], rest[r]), out var it)) c.SetMatrix(c.Elem(lb, i).Offset, Now(sk.Index(bone)) * it);
            }

            var sim = c.ItemObj(mesh.SimCloths[0]);
            var (poses, np, _) = c.Arr(sim, "simClothPoses");
            for (int i = 0; i < np; i++)
            {
                var (pos, n, _) = c.Arr(c.ItemObj(t.SlotItem(c.Elem(poses, i).Offset)), "positions");
                for (int k = 0; k < n && k < rest.Length; k++) c.SetV4(c.Elem(pos, k).Offset, new Vector4(rest[k], c.F32(c.Elem(pos, k).Offset + 12)));
            }
            float Grown(int p) => Of(p)?.Along ?? 1;
            foreach (var list in new[] { "staticConstraintSets", "antiPinchConstraintSets" })
            {
                var (sets, ns, _) = c.Arr(sim, list);
                for (int i = 0; i < ns; i++) Set(c, c.ItemObj(t.SlotItem(c.Elem(sets, i).Offset)), old.Rest, rest, Grown);
            }

            var shapes = group.First().Slot.Long ? OnBody(c, mesh, old, skeleton, Now, group.First().Strand, rest) : old.Colliders;
            var (pm, npm, _) = c.Arr(sim, "staticCollisionMasks");
            // how far a particle may go before it is past the middle of a shape of the body (it would then be pushed out the
            // far side, into the body, and held there)
            // the skirt's shapes are the legs, wide as they are under a skirt, and a horse's saddle: a tail beside them would be
            // thrown about by every step and torn long. Its room keeps it off them instead
            var legs = group.First().Slot.Skirt ? old.Colliders.Select(x => x.Index).Concat(old.Planes.Select(x => x.Index)).Where(x => x < 32).ToList() : [];
            // the player's stowed pieces, which nobody else carries
            bool Nobodys(string shape) => _lender != null && HairOverEquipment.IsPieceName(shape);
            bool Features(string shape) => _lender == null && GearToFeature && !group.First().Slot.Tail && HairOverEquipment.IsPieceName(shape);
            float Room(int p)
            {
                uint mask = p < npm ? BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(c.Elem(pm, p).Offset)) : 0; float room = float.MaxValue;
                foreach (var col in shapes)
                {
                    if ((mask >> col.Index & 1) == 0 || Features(col.Name) || Nobodys(col.Name) || sk.Index(col.Bone) is not (>= 0 and var cb)) continue;
                    var w = col.Offset * Now(cb); float d = ToSegment(rest[p], Vector3.Transform(col.Start, w), Vector3.Transform(col.End, w));
                    if (d > col.Radius + 0.004f) room = MathF.Min(room, d - Margin * col.Radius);   // one it rests in it won't collide with
                }
                return room;
            }
            Strand? Kept(int p) => held && group.FirstOrDefault(g => g.Slot.Particles.Contains(p)).Strand is { Held: true } s ? s : null;
            var raised = new Dictionary<int, float>(); bool slack = false;
            // the cap hangs freely; hair keeps some of its shape
            foreach (var l in old.Locals)
            {
                if (Of(l.Particle) is not { } place || old.Fixed[l.Particle]) continue;
                if (group.First().Slot.Tail)
                {
                    c.SetF32(l.MaxOffset, RoomOf(place, l.Particle));
                    if (l.StiffnessOffset >= 0) c.SetF32(l.StiffnessOffset, 1);   // held to it outright, as long hair is
                    continue;
                }
                if (Kept(l.Particle) is { } lockOf)
                {
                    float room = group.First().Slot is { Long: false, Own: false } ? c.F32(l.MaxOffset) : Room(l.Particle);
                    room = MathF.Max(0.01f, MathF.Min(room, RoomShare(lockOf) * place.Edge(old.Rest[l.Particle]).Share * place.To.Length));
                    c.SetF32(l.MaxOffset, room); raised[l.Particle] = room;
                    if (l.StiffnessOffset >= 0) c.SetF32(l.StiffnessOffset, 1); else slack = true;   // given way to, its weight would take it on down
                    continue;
                }
                if (group.First().Slot is { Long: false, Own: false })
                {
                    // the side and front strands know the head's shapes only: one that reaches the shoulders swings less
                    if (bind.TryGetValue("Clavicle_L", out var shoulder) && place.To.Point(place.To.Length).Y < shoulder.Translation.Y + 0.05f)
                        c.SetF32(l.MaxOffset, MathF.Min(c.F32(l.MaxOffset), 0.25f * place.Edge(old.Rest[l.Particle]).Share * place.To.Length));
                    continue;
                }
                c.SetF32(l.MaxOffset, MathF.Max(0.02f, MathF.Min(Swing * place.Edge(old.Rest[l.Particle]).Share * place.Along * place.From.Length, Room(l.Particle))));
                // long hair is held to its range outright: pulled only part of the way, a run flings it far past it
                if (l.StiffnessOffset >= 0) c.SetF32(l.StiffnessOffset, 1);
            }

            if (slack) foreach (int at in old.SetStiffnessOffsets) c.SetF32(at, 1);   // the one number for all of the mesh's
            Raise(c, skin, particle, raised);

            // hair is not a cap: heavier in the air and losing its swing
            if (group.First().Slot is { Long: true } or { Tail: true } or { Own: true })
            {
                var info = c.Sub(sim, "simulationInfo"); int dOff = At(info, "globalDampingPerSecond");
                var move = group.First().Strand.Move;
                c.SetF32(dOff, MathF.Max(c.F32(dOff), move?.Damp ?? Damp));
                if (c.Has(sim, "aerodynamicsData")) { var ae = c.Sub(sim, "aerodynamicsData"); int sOff = At(ae, "surfaceDensity"); c.SetF32(sOff, MathF.Max(c.F32(sOff), move?.Density ?? Density)); }
            }
            if (group.First() is { Slot.Skirt: true } piece) Loosen(c, sim, old, piece.Slot, rest, piece.Strand.Move?.Firm ?? 0);

            // a plane keeps all of space on one side. The one on the skirt's front left panel holds the strap out of the skirt;
            // a tail rests behind it, and would be pushed through the hips and held in front of the legs
            var behind = !group.First().Slot.Tail ? [] : old.Planes.Where(f => f.Index < 32 && sk.Index(f.Bone) is >= 0 and var on
                && Enumerable.Range(0, rest.Length).Any(p => !old.Fixed[p] && f.Beyond(rest[p], Now(on)) < 0)).Select(f => f.Index).ToList();

            // as wide as the new strand, and never pushed at rest by a shape of the body
            var (pd, npd, _) = c.Arr(sim, "particleDatas"); var (masks, nm, _) = c.Arr(sim, "staticCollisionMasks");
            for (int p = 0; p < npd && p < rest.Length; p++)
            {
                if (Of(p) is not { } place) continue;
                var e = c.Elem(pd, p); float r = c.F32(At(e, "radius")) * MathF.Min(place.Across, 1);
                if ((group.First().Slot.Long || group.First().Slot.Skirt) && r > 0) r = Math.Clamp(group.First().Strand.Thick, r, MathF.Max(r, 0.04f));
                uint mask = p < nm ? BinaryPrimitives.ReadUInt32LittleEndian(t.Data.AsSpan(c.Elem(masks, p).Offset)) : 0;
                foreach (int flat in behind.Concat(legs)) mask &= ~(1u << flat);
                // nor a held lock by a flat shape it rests behind
                if (Kept(p) != null) foreach (var f in old.Planes.Where(f => f.Index < 32 && sk.Index(f.Bone) is >= 0 and var on && f.Beyond(rest[p], Now(on)) < r)) mask &= ~(1u << f.Index);
                foreach (var col in shapes)
                {
                    if (Nobodys(col.Name)) mask &= ~(1u << col.Index);
                    if ((mask >> col.Index & 1) == 0 || Features(col.Name) || sk.Index(col.Bone) is not (>= 0 and var cb)) continue;
                    var w = col.Offset * Now(cb); float room = ToSegment(rest[p], Vector3.Transform(col.Start, w), Vector3.Transform(col.End, w)) - col.Radius;
                    if (room >= r) continue;
                    if (room > 0.004f) r = room; else mask &= ~(1u << col.Index);
                }
                c.SetF32(At(e, "radius"), r);
                if (p < nm) BinaryPrimitives.WriteUInt32LittleEndian(t.Data.AsSpan(c.Elem(masks, p).Offset), mask);
            }

            // the bones' rest
            for (int i = 0; i < sk.Bones.Count; i++)
            {
                var b = sk.Bones[i]; var local = b.Parent >= 0 && Matrix4x4.Invert(Now(b.Parent), out var ip) ? Now(i) * ip : Now(i);
                SkeletonMerge.Decompose(local, out var s, out var r, out var tr);
                c.SetV4(b.Pose, new Vector4(tr, c.F32(b.Pose + 12))); c.SetV4(b.Pose + 16, new Vector4(r.X, r.Y, r.Z, r.W)); c.SetV4(b.Pose + 32, new Vector4(s, c.F32(b.Pose + 44)));
            }
        }
        if (_lender == null) return c.Write();
        // the rest of his cloth, which nothing drawn hangs on, goes along as a swap takes it
        var mine = _pairs.Select(p => p.Slot.Mesh.Name).ToHashSet(StringComparer.Ordinal);
        return ClothTransplant.Rewrite(c.Write(), skeleton, _lender, meshes: m => !mine.Contains(m)).Bphcl;
    }

    /// The body's shapes for hair down the back, on this body instead of the player's: the spine's and arms' as thick as it
    /// is there, and the shapes the cap has for itself (under the hood and in the head) laid across the lower back and the
    /// skirt, where a cap never reaches. The shapes keep clear of the hair's rest, so it hangs as it was drawn.
    List<GameCloth.Collider> OnBody(ClothFile c, ClothFile.Mesh mesh, GameCloth.Mesh old, SkeletonMerge skeleton, Func<int, Matrix4x4> now, Strand hair, Vector3[] rest)
    {
        var sk = mesh.Skeleton!; var t = c.Tag; var res = old.Colliders.ToList();
        Vector3 At(string b) => skeleton.Index(b) is >= 0 and var i ? skeleton.Bones[i].BindWorld.Translation : default;
        var sim = c.ItemObj(mesh.SimCloths[0]); var map = c.Sub(sim, "collidableTransformMap");
        var (indices, _, _) = c.Arr(map, "transformIndices"); var (offsets, _, _) = c.Arr(map, "offsets"); var (items, _, _) = c.Arr(sim, "perInstanceCollidables");
        // how far back the body is at a height (the few corners furthest out don't count)
        float? Back(float y, float within, out float wide)
        {
            var there = _body.Where(v => MathF.Abs(v.P.Y - y) < within && MathF.Abs(v.P.X) < 0.22f && v.P.Z < 0.05f).Select(v => v.P).ToList(); wide = 0;
            if (there.Count < 6) return null;
            wide = there.Select(p => MathF.Abs(p.X)).Order().ElementAt(there.Count * 3 / 4);
            return there.Where(p => MathF.Abs(p.X) < 0.14f).Select(p => p.Z).DefaultIfEmpty(0).Order().ElementAt(there.Count(p => MathF.Abs(p.X) < 0.14f) / 25);
        }
        // how far forward a shape must move so that its back is the body's there, and the hair hangs clear of it at rest (its
        // root aside, which the neck and shoulders hold). Moved, not made thinner: hair slips past a thin shape
        float Ahead(Vector3 a, Vector3 b, float r, float back)
        {
            float by = back - (MathF.Min(a.Z, b.Z) - r); var hang = Enumerable.Range(0, rest.Length).Where(p => !old.Fixed[p] && rest[p].Y < hair.Points[0].Y - 0.1f * hair.Length).Select(p => rest[p]).ToList();
            for (int n = 0; n < 12 && hang.Count > 0; n++)
            {
                var d = new Vector3(0, 0, by); float room = hang.Min(p => ToSegment(p, a + d, b + d)) - r;
                if (room >= 0.004f) break;
                by += 0.006f - room;
            }
            return Math.Clamp(by, -0.15f, 0.25f);
        }

        for (int i = 0; i < res.Count; i++)
        {
            var col = res[i]; if (sk.Index(col.Bone) is not (>= 0 and var b) || col.RadiusOffset < 0 || (GearToFeature || _lender != null) && HairOverEquipment.IsPieceName(col.Name)) continue;
            var w = col.Offset * now(b); Vector3 s = Vector3.Transform(col.Start, w), e = Vector3.Transform(col.End, w); float r = col.Radius;
            if (col.Bone.StartsWith("Spine_", StringComparison.Ordinal) && !col.Name.Contains("Sword") && !col.Name.Contains("Sheath"))
            {
                if (Back((s.Y + e.Y) / 2, MathF.Abs(s.Y - e.Y) / 2 + 0.03f, out _) is not { } z) continue;
                if (!Matrix4x4.Invert(now(b), out var ib)) continue;
                var moved = w * Matrix4x4.CreateTranslation(0, 0, Ahead(s, e, r, z)) * ib;
                c.SetMatrix(c.Elem(offsets, col.Index).Offset, moved); res[i] = col with { Offset = moved };
                continue;
            }
            else if (col.Bone.StartsWith("Arm_", StringComparison.Ordinal))
            {
                int own = skeleton.Index(col.Bone); var d = _body.Where(v => v.Bone == own).Select(v => ToSegment(v.P, s, e)).Order().ToList();
                if (d.Count < 12) continue;
                r = Math.Clamp(d[d.Count * 3 / 4], 0.5f * r, 1.6f * r);
            }
            else continue;
            c.SetF32(col.RadiusOffset, r); res[i] = col with { Radius = r };
        }

        // the lower back and the skirt
        var spare = Enumerable.Range(0, res.Count).Where(i => res[i].Name.Contains("_Cap_", StringComparison.Ordinal) && res[i].RadiusOffset >= 0).ToList(); int on = sk.Index("Spine_1");
        float top = At("Spine_2").Y - 0.25f * (At("Spine_2").Y - At("Waist").Y), low = MathF.Max(hair.Points[^1].Y - 0.04f, At("Waist").Y - 0.45f * (At("Waist").Y - At("Ankle_L").Y));
        if (spare.Count > 0 && on >= 0 && Matrix4x4.Invert(now(on), out var inverse) && top - low > 0.08f)
        {
            float step = (top - low) / spare.Count; bool laid = false;
            for (int k = 0; k < spare.Count; k++)
            {
                int i = spare[k]; float y = top - (k + 0.5f) * step;
                if (Back(y, step / 2, out float wide) is not { } z) continue;
                float r = Math.Clamp(0.7f * step, 0.1f, 0.16f), half = MathF.Max(wide - 0.5f * r, 0.02f); var mid = new Vector3(0, y, z + r);
                mid.Z += Ahead(mid - new Vector3(half, 0, 0), mid + new Vector3(half, 0, 0), r, z);
                var place = Matrix4x4.CreateTranslation(mid) * inverse; var (a, b) = (new Vector3(-half, 0, 0), new Vector3(half, 0, 0));
                ClothCollidables.WriteShape(c, t.SlotItem(c.Elem(items, res[i].Index).Offset), new(res[i].Name, a, b, r));
                c.SetMatrix(c.Elem(offsets, res[i].Index).Offset, place);
                BinaryPrimitives.WriteUInt32LittleEndian(t.Data.AsSpan(c.Elem(indices, res[i].Index).Offset), (uint)on);
                res[i] = res[i] with { Bone = "Spine_1", Offset = place, Start = a, End = b, Radius = r }; laid = true;
            }
            if (laid) ClothCollidables.MarkRead(c, mesh, on, "hclSimulateOperator");
        }
        return res;
    }

    internal static Matrix4x4 Triangle(Vector3 a, Vector3 b, Vector3 c)
    {
        var o = (a + b + c) / 3; var x = a - o; var y = b - o; var z = Vector3.Cross(x, y);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, o.X, o.Y, o.Z, 1);
    }

    internal static float ToSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        var d = b - a; float l = d.LengthSquared();
        return Vector3.Distance(p, l > 1e-12f ? a + d * Math.Clamp(Vector3.Dot(p - a, d) / l, 0, 1) : a);
    }

    /// Cuts the back of the skirt loose for a tail. The links to the rest of the skirt do nothing any more, and as many of
    /// them as it takes tie each row to the next but one instead: that is what keeps it from folding, which the skirt has
    /// nothing against. Its own links hold their length in full, and all come row by row from the root: the game goes through
    /// them once a frame, and in the skirt's order a pull at the root would not reach the end in time.
    static void Loosen(ClothFile c, ClothFile.Obj sim, GameCloth.Mesh old, Slot slot, Vector3[] rest, float firm)
    {
        var t = c.Tag; var row = new Dictionary<int, int>(); for (int r = 0; r < slot.Rows.Count; r++) foreach (int p in slot.Rows[r]) row[p] = r;
        var braces = new List<(int A, int B, float Hold)>();
        for (int r = 2; r < slot.Rows.Count && firm > 0; r++)
            foreach (int p in slot.Rows[r]) if (!old.Fixed[p]) braces.Add((slot.Rows[r - 2].MinBy(q => MathF.Abs(old.Rest[q].X - old.Rest[p].X)), p, firm));
        float Free(int p) => old.Fixed[p] ? 0 : old.InvMass[p];
        var (sets, n, _) = c.Arr(sim, "staticConstraintSets"); var done = new HashSet<int>();
        for (int i = 0; i < n; i++)
        {
            var set = c.ItemObj(t.SlotItem(c.Elem(sets, i).Offset)); if (t.TypeName(set.Type) != "hclStandardLinkConstraintSet" || !done.Add(set.Offset)) continue;
            var (links, count, _) = c.Arr(set, "links"); var own = new List<(int A, int B, float Hold)>(); var cut = new List<(int A, int B, float Hold)>(); var places = new List<ClothFile.Obj>();
            for (int k = 0; k < count; k++)
            {
                var e = c.Elem(links, k); int Of(string f) => BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(e.Offset + c.Fld(e, f).Offset));
                int a = Of("particleA"), b = Of("particleB"); bool ma = row.ContainsKey(a), mb = row.ContainsKey(b); if (!ma && !mb) continue;
                places.Add(e); if (ma && mb) own.Add((a, b, 1)); else cut.Add((a, b, 0));
            }
            int fit = Math.Min(braces.Count, cut.Count); own.AddRange(braces.Take(fit)); braces.RemoveRange(0, fit); cut.RemoveRange(0, fit);
            // in a row: what holds its curve, then its width, then its length, which so has the last word
            var order = own.OrderBy(l => Math.Max(row[l.A], row[l.B])).ThenBy(l => Math.Abs(row[l.A] - row[l.B]) switch { > 1 => 0, 0 => 1, _ => 2 }).ThenByDescending(l => MathF.Abs(old.Rest[l.A].X - old.Rest[l.B].X)).Concat(cut).ToList();
            for (int k = 0; k < places.Count; k++)
            {
                var e = places[k]; int At(string f) => e.Offset + c.Fld(e, f).Offset; var (a, b, hold) = order[k];
                BinaryPrimitives.WriteUInt16LittleEndian(t.Data.AsSpan(At("particleA")), (ushort)a); BinaryPrimitives.WriteUInt16LittleEndian(t.Data.AsSpan(At("particleB")), (ushort)b);
                c.SetF32(At("restLength"), Vector3.Distance(rest[a], rest[b])); c.SetF32(At("stiffness"), Free(a) + Free(b) is > 0 and var w ? hold / w : 0);
            }
        }
    }

    /// One constraint set's lengths for the particles' new rest places.
    internal static void Set(ClothFile c, ClothFile.Obj set, Vector3[] was, Vector3[] now, Func<int, float> grown)
    {
        var t = c.Tag;
        int U16(ClothFile.Obj o, string f) => BinaryPrimitives.ReadUInt16LittleEndian(t.Data.AsSpan(o.Offset + c.Fld(o, f).Offset));
        void Times(ClothFile.Obj o, string f, float k) { if (c.Has(o, f)) { int at = o.Offset + c.Fld(o, f).Offset; float v = c.F32(at); if (MathF.Abs(v) < 1e6f) c.SetF32(at, v * k); } }
        if (c.Has(set, "links"))
        {
            var (links, n, _) = c.Arr(set, "links");
            for (int i = 0; i < n; i++)
            {
                var e = c.Elem(links, i); int a = U16(e, "particleA"), b = U16(e, "particleB");
                float d0 = Vector3.Distance(was[a], was[b]), d1 = Vector3.Distance(now[a], now[b]), k = d0 > 1e-6f ? d1 / d0 : 1;
                foreach (var f in new[] { "restLength", "bendMinLength", "stretchMaxLength" }) Times(e, f, k);
                if (!c.Has(e, "weightD")) continue;
                int p = U16(e, "particleC"), q = U16(e, "particleD"); var ab = now[b] - now[a]; float l = ab.LengthSquared();
                if (l < 1e-10f) continue;
                float Foot(int x) => Vector3.Dot(now[x] - now[a], ab) / l;
                float Height(int x) => Vector3.Distance(now[x], now[a] + ab * Foot(x));
                float hp = Height(p), hq = Height(q); if (hp + hq < 1e-6f) continue;
                float wp = hq / (hp + hq), wq = hp / (hp + hq), s = wp * Foot(p) + wq * Foot(q);
                foreach (var (f, w) in new[] { ("weightA", 1 - s), ("weightB", s), ("weightC", -wp), ("weightD", -wq) }) c.SetF32(e.Offset + c.Fld(e, f).Offset, w);
                Times(e, "restCurvature", 1 / MathF.Max(grown(a), 0.2f));
            }
        }
        if (c.Has(set, "maxRestPoseHeightSq")) { float g = Enumerable.Range(0, now.Length).Max(grown); Times(set, "maxRestPoseHeightSq", g * g); }
        foreach (var l in new[] { "localConstraints", "localStiffnessConstraints" })
            if (c.Has(set, l))
            {
                var (item, n, _) = c.Arr(set, l);
                for (int k = 0; k < n; k++) { var e = c.Elem(item, k); float g = grown(U16(e, "particleIndex")); foreach (var f in new[] { "shapeRadius", "maxNormalDistance", "minNormalDistance" }) Times(e, f, g); }
            }
        if (c.Has(set, "perParticleData"))
        {
            var (item, n, _) = c.Arr(set, "perParticleData");
            for (int k = 0; k < n; k++) { var e = c.Elem(item, k); Times(e, "toSimMaxDistance", MathF.Max(1, grown(U16(e, "particleIndex")))); }
        }
    }

    // ------------------------------------------------------------------ places along a strand

    /// The old strand's places on the new one: the same share of the way, the same side.
    sealed class Placing(Path from, Path to, Vector3 head, float across)
    {
        public Vector3 Head { get; } = head;
        /// How much longer the new strand is.
        public float Along { get; } = to.Length / from.Length;
        public float Across { get; } = across;

        public Path From => from;
        public Path To => to;
        /// The two edges of a strand that parts (<see cref="Part"/>), and the bones tied to them.
        public Path[]? Sides { get; set; }
        public Dictionary<string, (int Tri, int Side, float Share)> Ties { get; } = new(StringComparer.Ordinal);
        public (int Side, float Share) Edge(Vector3 p) { var (s, o) = from.Local(p); return (MathF.Abs(o.Y) < 0.015f ? -1 : o.Y < 0 ? 0 : 1, s / from.Length); }
        public Matrix4x4 On(int side, float share) { var l = Sides![side]; var w = l.Frame(share * l.Length); w.Translation = l.Point(share * l.Length); return w; }

        public Vector3 Point(Vector3 p)
        {
            var (s, o) = from.Local(p);
            if (Sides != null) { var (side, share) = Edge(p); var l = side < 0 ? to : Sides[side]; return l.From(share * l.Length, new Vector3(0, 0, o.Z)); }
            return to.From(s * Along, new Vector3(o.X * Along, o.Y * Across, o.Z * Across));
        }

        public Matrix4x4 Bone(Matrix4x4 w)
        {
            float s = from.At(w.Translation); var at = Point(w.Translation);
            w.Translation = default; var r = w * Matrix4x4.Transpose(from.Frame(s)) * to.Frame(s * Along); r.Translation = at; return r;
        }
    }

    /// A line of points with a frame all along it: x ahead, z away from the head, y across.
    internal sealed class Path
    {
        readonly Vector3[] _p, _t, _n; readonly float[] _s;
        public float Length => _s[^1];
        public static float LengthOf(Vector3[] p) { float l = 0; for (int i = 1; i < p.Length; i++) l += Vector3.Distance(p[i - 1], p[i]); return l; }

        public Path(Vector3[] points, Vector3 head)
        {
            _p = points; int n = points.Length; _s = new float[n]; _t = new Vector3[n]; _n = new Vector3[n];
            for (int i = 1; i < n; i++) _s[i] = _s[i - 1] + Vector3.Distance(points[i - 1], points[i]);
            for (int i = 0; i < n; i++) _t[i] = Unit((i + 1 < n ? Unit(points[i + 1] - points[i], default) : default) + (i > 0 ? Unit(points[i] - points[i - 1], default) : default), Vector3.UnitY);
            // away from the head in the middle, turned as little as possible from there
            int m = n / 2; var mid = points[m] - head; var z = mid - _t[m] * Vector3.Dot(mid, _t[m]);
            if (z.LengthSquared() < 1e-8f) z = Vector3.Cross(_t[m], Vector3.UnitX);
            _n[m] = Unit(z, Vector3.UnitZ);
            Vector3 On(Vector3 v, Vector3 t) => Unit(v - t * Vector3.Dot(v, t), v);
            for (int i = m + 1; i < n; i++) _n[i] = On(_n[i - 1], _t[i]);
            for (int i = m - 1; i >= 0; i--) _n[i] = On(_n[i + 1], _t[i]);
        }

        static Vector3 Unit(Vector3 v, Vector3 or) { float l = v.Length(); return l > 1e-7f ? v / l : or; }

        /// How far along the line a point is; before the start and past the end too.
        public float At(Vector3 p)
        {
            float best = float.MaxValue, at = 0;
            for (int i = 1; i < _p.Length; i++)
            {
                var d = _p[i] - _p[i - 1]; float l = _s[i] - _s[i - 1]; if (l < 1e-6f) continue;
                float u = Math.Clamp(Vector3.Dot(p - _p[i - 1], d) / (l * l), i == 1 ? float.MinValue : 0, i == _p.Length - 1 ? float.MaxValue : 1);
                float far = Vector3.DistanceSquared(p, _p[i - 1] + d * u); if (far < best) { best = far; at = _s[i - 1] + u * l; }
            }
            return at;
        }

        (int I, float U) Span(float s) { int i = 1; while (i < _p.Length - 1 && s > _s[i]) i++; float l = _s[i] - _s[i - 1]; return (i, l > 1e-6f ? (s - _s[i - 1]) / l : 0); }
        public Vector3 Point(float s) { var (i, u) = Span(s); return _p[i - 1] + (_p[i] - _p[i - 1]) * u; }
        public Matrix4x4 Frame(float s)
        {
            var (i, u) = Span(s); u = Math.Clamp(u, 0, 1);
            var t = Unit(Vector3.Lerp(_t[i - 1], _t[i], u), _t[i]); var n = Vector3.Lerp(_n[i - 1], _n[i], u); n = Unit(n - t * Vector3.Dot(n, t), _n[i]); var b = Vector3.Cross(n, t);
            return new(t.X, t.Y, t.Z, 0, b.X, b.Y, b.Z, 0, n.X, n.Y, n.Z, 0, 0, 0, 0, 1);
        }
        public (float S, Vector3 Offset) Local(Vector3 p) { float s = At(p); return (s, Vector3.Transform(p - Point(s), Matrix4x4.Transpose(Frame(s)))); }
        public Vector3 From(float s, Vector3 offset) => Point(s) + Vector3.Transform(offset, Frame(s));
        public Vector3[] Upto(float end) { var r = _p.Where((_, i) => i == 0 || _s[i] < end - 0.003f).ToList(); r.Add(Point(MathF.Max(end, 0.01f))); return [.. r]; }
    }
}
