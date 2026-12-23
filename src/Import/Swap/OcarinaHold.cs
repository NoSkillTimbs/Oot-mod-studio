using System.Numerics;
using OotModStudio.Import.Anim;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Swap;

/// Where the ocarina is while it is played. It hangs on Weapon_L, which the ocarina clips move on their own, from the left
/// wrist: with arms unlike Link's (a round body with stubs) it ended inside the body, 39 cm from the mouth, and couldn't be
/// seen in game. Then it goes where Link has it from his head, out in front of the body, and the arms
/// bring the hands to it as Link's are, when they can. A model that has it right already is left alone. Any
/// model a clip is fitted to is measured; none is known by name. Only these clips change: the sword's and the slingshot's grips,
/// on the same bone, stay as they are.
public sealed class OcarinaHold
{
    public const string Grip = "Weapon_L";
    /// The ocarina's middle may be this much nearer to or further from the head than on Link (m).
    public const float Reach = 0.08f;
    /// Its middle this close to the body's front, or behind it, counts as sunk in (m).
    public const float Sunk = 0.025f;
    /// How far its middle stays in front of the body (m): the ocarina is 8 cm thick.
    public const float Clear = 0.05f;

    // the game's ocarinas on their own Root (Item_Ocarina_Fairy: -0.11..0.12, -0.05..0.11, -0.04..0.04): the middle, the ends, top and bottom
    static readonly Vector3 Middle = new(0.005f, 0.03f, 0);
    static readonly Vector3[] Spots = [Middle, new(-0.09f, 0.03f, 0), new(0.10f, 0.03f, 0), new(0.005f, 0.09f, 0), new(0.005f, -0.03f, 0)];

    readonly PreviewModel _from, _to; readonly int _grip, _head, _fromGrip, _fromHead; readonly float _size;

    /// What was found, before anything is moved: cm the middle is inside the body (below 0: in front of it), cm from the
    /// head beyond Link's own.
    public float InsideCm { get; private set; }
    public float AwayCm { get; private set; }
    /// The ocarina is placed from the head in every ocarina clip of the archive.
    public bool Moves { get; private set; }
    /// The arms can bring the hands to it there.
    public bool Hands { get; private set; }
    /// How far it was brought out in front of the body (m).
    public float Out { get; private set; }
    public string Note => $"ocarina: in the hand it was {(InsideCm > 0 ? $"{InsideCm:0} cm inside the body" : InsideCm > -100 * Sunk ? "half inside the body" : $"{AwayCm:0} cm off its place at the mouth")}, so it is held in front of the mouth{(Hands ? " and the arms bring the hands to it" : "; its arms can't reach it")}";

    OcarinaHold(PreviewModel from, PreviewModel to)
    {
        (_from, _to) = (from, to); _grip = to.Bone(Grip); _head = to.Bone("Head"); _fromGrip = from.Bone(Grip); _fromHead = from.Bone("Head");
        if (!Known) return;
        float a = from.Bones[_fromHead].BindWorld.Translation.Y, b = to.Bones[_head].BindWorld.Translation.Y;
        _size = a > 0.01f && b > 0.01f ? Math.Clamp(b / a, 0.6f, 1.6f) : 1;
    }

    bool Known => _grip >= 0 && _head >= 0 && _fromGrip >= 0 && _fromHead >= 0;

    /// The clip plays the ocarina (<paramref name="archive"/>: its archive's name; the scenes where it is played for
    /// someone name only the shot).
    public static bool Plays(SkeletalClip clip, string archive) =>
        clip.TrackIndex(Grip) >= 0 && (clip.Name.Contains("Ocarina", StringComparison.OrdinalIgnoreCase) || archive.Contains("BlewOcarina", StringComparison.OrdinalIgnoreCase));

    /// The hold for an archive's ocarina clips; null when it has none or the models have no such bones. All of them take
    /// the same place, found on the one that plays on, so the ocarina doesn't jump from clip to clip.
    /// <param name="fitted">the clip as it is fitted onto the new model, at one frame</param>
    public static OcarinaHold? For(IEnumerable<SkeletalClip> clips, string archive, PreviewModel from, PreviewModel to, Func<SkeletalClip, float, RetargetResult> fitted)
    {
        var plays = clips.Where(c => Plays(c, archive)).ToList(); if (plays.Count == 0) return null;
        var hold = new OcarinaHold(from, to); if (!hold.Known) return null;
        var on = plays.FirstOrDefault(c => c.Name.EndsWith("Blow_lp", StringComparison.OrdinalIgnoreCase))
                 ?? plays.FirstOrDefault(c => c.Name.EndsWith("Lp", StringComparison.OrdinalIgnoreCase) || c.Name.EndsWith("Loop", StringComparison.OrdinalIgnoreCase))
                 ?? plays.MaxBy(c => c.FrameCount)!;
        hold.Look(on, on.FrameCount / 2, fitted(on, on.FrameCount / 2));
        return hold;
    }

    void Look(SkeletalClip clip, float frame, RetargetResult r)
    {
        var was = FromAt(clip, frame); var now = ToAt(r.Rotation[0], r.Translation[0]);
        var out_ = Forward(was);
        var tris = Body(now);
        var here = now[_grip]; var linkMid = Vector3.Transform(Middle, was[_fromGrip]); var mid = Vector3.Transform(Middle, here);
        AwayCm = 100 * MathF.Abs(Vector3.Distance(mid, now[_head].Translation) - _size * Vector3.Distance(linkMid, was[_fromHead].Translation));
        InsideCm = 100 * Buried(tris, [mid], out_, 0);
        if (!(InsideCm > -100 * Sunk || AwayCm > 100 * Reach)) return;
        Moves = true;
        var at = Place(was, now, out_, 0) - here.Translation;
        Out = MathF.Max(0, Buried(tris, Spots.Select(s => Vector3.Transform(s, here) + at), out_, Clear));
        var place = Place(was, now, out_, Out); Hands = true;
        foreach (var side in Sides)
            Hands &= Arm(side) is { } a && WristAt(side, was, place) is { } to && Reaches(now, a, to) && r.Driven[a.Upper] && r.Driven[a.Fore] && r.Driven[a.Wrist];
    }

    /// An arm with a real elbow that gets a hand to <paramref name="to"/>, or near it: held straight, it may end a third short.
    static bool Reaches(Matrix4x4[] now, (int Upper, int Fore, int Wrist) a, Vector3 to)
    {
        float l1 = Vector3.Distance(now[a.Upper].Translation, now[a.Fore].Translation), l2 = Vector3.Distance(now[a.Fore].Translation, now[a.Wrist].Translation), d = Vector3.Distance(now[a.Upper].Translation, to);
        return MathF.Min(l1, l2) > 0.15f * (l1 + l2) && l1 + l2 > 0.05f && d < 1.35f * (l1 + l2) && d > MathF.Abs(l1 - l2);
    }

    static readonly string[] Sides = ["_L", "_R"];

    (int Upper, int Fore, int Wrist)? Arm(string side)
    {
        int u = _to.Bone("Arm_1" + side), f = _to.Bone("Arm_2" + side), w = _to.Bone("Wrist" + side);
        return u >= 0 && f >= 0 && w >= 0 && _to.Bones[u].Parent >= 0 && _to.Bones[f].Parent == u && _to.Bones[w].Parent == f ? (u, f, w) : null;
    }

    /// Where the wrist belongs for an ocarina at <paramref name="place"/>: as far from it as Link's is.
    Vector3? WristAt(string side, Matrix4x4[] was, Vector3 place) =>
        _from.Bone("Wrist" + side) is >= 0 and var w ? place + was[w].Translation - was[_fromGrip].Translation : null;

    /// Bends an arm so its wrist is at <paramref name="goal"/>: the elbow keeps to its side, the hand keeps its turn.
    void Bend((int Upper, int Fore, int Wrist) arm, Vector3 goal, Quaternion[] rotation, Matrix4x4[] now)
    {
        Vector3 a = now[arm.Upper].Translation, b = now[arm.Fore].Translation, c = now[arm.Wrist].Translation;
        float l1 = Vector3.Distance(a, b), l2 = Vector3.Distance(b, c), d = Vector3.Distance(a, goal);
        if (l1 < 1e-4f || l2 < 1e-4f || d < 1e-4f) return;
        var way = (goal - a) / d; d = Math.Clamp(d, MathF.Abs(l1 - l2) + 1e-4f, 0.999f * (l1 + l2)); goal = a + d * way;
        var pole = b - a; pole -= Vector3.Dot(pole, way) * way; if (pole.LengthSquared() < 1e-8f) return;
        float cos = Math.Clamp((l1 * l1 + d * d - l2 * l2) / (2 * l1 * d), -1, 1);
        var elbow = a + l1 * (cos * way + MathF.Sqrt(1 - cos * cos) * Vector3.Normalize(pole));
        var q = new Quaternion[now.Length]; for (int i = 0; i < q.Length; i++) q[i] = _to.Bones[i].Parent is >= 0 and var p ? Quaternion.Normalize(q[p] * rotation[i]) : rotation[i];
        var t1 = Between(b - a, elbow - a); var t2 = Between(Vector3.Transform(c - b, t1), goal - elbow);
        var upper = t1 * q[arm.Upper]; var fore = t2 * t1 * q[arm.Fore];
        rotation[arm.Upper] = Quaternion.Normalize(Quaternion.Inverse(q[_to.Bones[arm.Upper].Parent]) * upper);
        rotation[arm.Fore] = Quaternion.Normalize(Quaternion.Inverse(upper) * fore);
        rotation[arm.Wrist] = Quaternion.Normalize(Quaternion.Inverse(fore) * q[arm.Wrist]);
    }

    static Quaternion Between(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a); b = Vector3.Normalize(b); float d = Vector3.Dot(a, b);
        if (d < -0.9999f) return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(a, MathF.Abs(a.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY)), MathF.PI);
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(a, b), 1 + d));
    }

    /// Puts the ocarina of <paramref name="clip"/> in its place, on every frame of the fitted clip.
    /// <param name="at">the one frame <paramref name="r"/> holds; null: all of them, from 0</param>
    public void Apply(SkeletalClip clip, RetargetResult r, float? at)
    {
        if (!Moves || !r.Driven[_grip]) return;
        int par = _to.Bones[_grip].Parent; if (par < 0) return;
        for (int f = 0; f < r.Rotation.Length; f++)
        {
            var was = FromAt(clip, at ?? f); var now = ToAt(r.Rotation[f], r.Translation[f]);
            var place = Place(was, now, Forward(was), Out);
            if (Hands)
            {
                foreach (var side in Sides) if (Arm(side) is { } arm && WristAt(side, was, place) is { } goal) Bend(arm, goal, r.Rotation[f], now);
                now = ToAt(r.Rotation[f], r.Translation[f]);
            }
            if (Matrix4x4.Invert(now[par], out var inv)) r.Translation[f][_grip] = Vector3.Transform(place, inv);
        }
    }

    // ------------------------------------------------------------------ the user's own place for it

    /// The equipment editor's point for the ocarina while it is played (<see cref="EquipmentOffsets"/>): not a bone, since
    /// the grip it hangs on also holds the sword. Its move and turn go into the ocarina clips.
    public const string Point = "Ocarina";

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (Matrix4x4 Grip, PreviewModel Link)?> Grips = new();

    /// Link's grip while he plays (from Root), which the point's directions are seen from: the same in every clip and for
    /// every model, since a fitted clip keeps the grip's turn. Null: not the player, or the game's files aren't there.
    public static (Matrix4x4 Grip, PreviewModel Link)? PlayedGrip(string player, Func<string, byte[]?> game)
    {
        if (Grips.TryGetValue(player, out var had) && had != null) return had;
        if (!player.StartsWith("Player_", StringComparison.Ordinal) || game(Mods.ResourcePaths.Model(player, player)) is not { } lb || game(Mods.ResourcePaths.AnimArchive(player + "_Demo_Animation")) is not { } ab) return null;
        var link = PreviewModelLoader.Load(lb); int grip = link.Bone(Grip);
        if (grip < 0 || AnimationArchive.Load(ab).Skeletal.FirstOrDefault(c => IsPlayed(c.Name)) is not { } clip) return null;
        var hold = new OcarinaHold(link, link);
        return Grips[player] = (hold.FromAt(clip, clip.FrameCount / 2)[grip], link);
    }

    /// The clip Link plays on in, which the equipment editor shows: Ocarina_Child_Blow_lp.
    public static bool IsPlayed(string clip) => clip.StartsWith("Ocarina_", StringComparison.Ordinal) && clip.EndsWith("_Blow_lp", StringComparison.Ordinal);

    /// The user's move and turn (the model's axes) as a change in the grip's own space, put before the grip's place.
    public static Matrix4x4 Shift(Vector3 move, Vector3 turn, Matrix4x4 grip)
    {
        Matrix4x4.Invert(grip, out var inv); var at = grip.Translation;
        return grip * Matrix4x4.CreateTranslation(-at) * EquipmentOffsets.TurnMatrix(turn) * Matrix4x4.CreateTranslation(at + move) * inv;
    }

    /// The archive (plain) with the ocarina at the user's place in every ocarina clip; unchanged when it has none or the
    /// point isn't moved. <paramref name="had"/>: the place the archive already has.
    public static byte[] Nudge(byte[] archive, string player, EquipmentOffsets.Point to, Func<string, byte[]?> game, EquipmentOffsets.Point had = default)
    {
        if (EquipmentOffsets.IsZero(to.Offset - had.Offset) && EquipmentOffsets.SameTurn(to.Turn, had.Turn)) return archive;
        if (PlayedGrip(player, game) is not { } g || archive.Length < 4 || !archive.AsSpan(0, 4).SequenceEqual("FRES"u8)) return archive;
        var arc = AnimationArchive.Load(archive); var clips = arc.Skeletal.Where(c => Plays(c, arc.Name)).ToList(); if (clips.Count == 0) return archive;
        Matrix4x4.Invert(Shift(had.Offset, had.Turn, g.Grip), out var undo); var change = Shift(to.Offset, to.Turn, g.Grip) * undo;
        var turned = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(change)); int grip = g.Link.Bone(Grip), n = g.Link.Bones.Count;
        var driven = new bool[n]; driven[grip] = true;
        var all = new Dictionary<string, FskaClip>(StringComparer.Ordinal); foreach (var c in Fska.ReadAll(new Write.BfresImage(archive))) all.TryAdd(c.Name, c);
        var edits = new List<AnimArchiveWriter.Edit>();
        foreach (var clip in clips)
        {
            if (!all.TryGetValue(clip.Name, out var whole) || whole.Bones.FindIndex(b => b.Name == Grip) is not (>= 0 and var at)) continue;
            var binding = ClipBinding.Same(clip, g.Link); int frames = clip.FrameCount + 1; var rot = new Quaternion[frames][]; var tr = new Vector3[frames][];
            for (int f = 0; f < frames; f++)
            {
                var p = Pose.Bind(g.Link); clip.Sample(f, p, binding);
                p.Translation[grip] += Vector3.Transform(change.Translation, p.Rotation[grip]); p.Rotation[grip] = Quaternion.Normalize(p.Rotation[grip] * turned);
                (rot[f], tr[f]) = (p.Rotation, p.Translation);
            }
            var one = new FskaClip { Name = clip.Name, Path = whole.Path, Flags = whole.Flags }; one.Bones.Add(whole.Bones[at]);
            var made = FskaEncoder.Encode(new RetargetResult { Target = g.Link, FrameCount = clip.FrameCount, Fps = 30, Rotation = rot, Translation = tr, Driven = driven, Mapping = new RigMapping { SourceToTarget = [] } },
                                          clip.Name, one, new FskaEncoder.Options { Loop = whole.Loop, AllowLongClips = true });
            whole.Bones[at] = made.Bones[0]; whole.Finish();
            edits.Add(new AnimArchiveWriter.Edit(clip.Name, whole));
        }
        return edits.Count == 0 ? archive : AnimArchiveWriter.Patch(archive, edits);
    }

    /// Link's grip as seen from his head, from the new head.
    Vector3 Place(Matrix4x4[] was, Matrix4x4[] now, Vector3 forward, float further) =>
        now[_head].Translation + _size * (was[_fromGrip].Translation - was[_fromHead].Translation) + further * forward;

    /// Which way Link faces, level with the ground.
    Vector3 Forward(Matrix4x4[] was)
    {
        var f = Matrix4x4.Invert(_from.Bones[_fromHead].BindWorld, out var bind) ? Vector3.TransformNormal(Vector3.TransformNormal(Vector3.UnitZ, bind), was[_fromHead]) : Vector3.UnitZ;
        f.Y = 0; return f.LengthSquared() > 1e-6f ? Vector3.Normalize(f) : Vector3.UnitZ;
    }

    Matrix4x4[] FromAt(SkeletalClip clip, float frame)
    {
        var p = Pose.Bind(_from); clip.Sample(frame, p, ClipBinding.Same(clip, _from));
        return World(_from, p.Rotation, p.Translation);
    }

    Matrix4x4[] ToAt(Quaternion[] rotation, Vector3[] translation) => World(_to, rotation, translation);

    /// Bone places with the rest scales, seen from Root's own place (a cutscene's place on the map, and its size, left out).
    static Matrix4x4[] World(PreviewModel m, Quaternion[] rotation, Vector3[] translation)
    {
        var w = new Matrix4x4[m.Bones.Count];
        for (int i = 0; i < w.Length; i++)
        {
            var b = m.Bones[i]; bool root = b.Parent < 0;
            var l = Matrix4x4.CreateScale(b.Scale) * Matrix4x4.CreateFromQuaternion(rotation[i]) * Matrix4x4.CreateTranslation(root ? Vector3.Zero : translation[i]);
            w[i] = root ? l : l * w[b.Parent];
        }
        return w;
    }

    /// The body without its arms, as triangles, three corners each.
    List<Vector3> Body(Matrix4x4[] world)
    {
        var arm = new bool[_to.Bones.Count]; var skin = new Matrix4x4[arm.Length];
        for (int i = 0; i < arm.Length; i++)
        {
            var b = _to.Bones[i]; skin[i] = b.InverseBind * world[i];
            arm[i] = b.Name.StartsWith("Arm_1", StringComparison.Ordinal) || b.Parent >= 0 && arm[b.Parent];
        }
        var res = new List<Vector3>();
        foreach (var m in _to.Meshes.Where(m => m.Visible))
        {
            var at = new Vector3[m.Positions.Length]; var skip = new bool[at.Length]; int k = m.Influences;
            for (int v = 0; v < at.Length; v++)
            {
                float held = 0;
                for (int j = v * k; j < v * k + k; j++) if (m.Weights[j] > 0) { at[v] += Vector3.Transform(m.Positions[v], skin[m.Bones[j]]) * m.Weights[j]; if (arm[m.Bones[j]]) held += m.Weights[j]; }
                skip[v] = held > 0.5f;
            }
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int a = (int)m.Indices[t], b = (int)m.Indices[t + 1], c = (int)m.Indices[t + 2];
                if (!(skip[a] || skip[b] || skip[c])) { res.Add(at[a]); res.Add(at[b]); res.Add(at[c]); }
            }
        }
        return res;
    }

    /// How far the spots must go along <paramref name="forward"/> to be <paramref name="clear"/> in front of the body's
    /// foremost surface there; below 0 when they are; negative infinity with no body behind or before them.
    static float Buried(List<Vector3> tris, IEnumerable<Vector3> spots, Vector3 forward, float clear)
    {
        float worst = float.NegativeInfinity;
        foreach (var s in spots)
            for (int t = 0; t < tris.Count; t += 3)
            {
                Vector3 e1 = tris[t + 1] - tris[t], e2 = tris[t + 2] - tris[t], h = Vector3.Cross(forward, e2); float d = Vector3.Dot(e1, h);
                if (MathF.Abs(d) < 1e-10f) continue;
                var o = s - tris[t]; float u = Vector3.Dot(o, h) / d; if (u is < 0 or > 1) continue;
                var q = Vector3.Cross(o, e1); float v = Vector3.Dot(forward, q) / d; if (v < 0 || u + v > 1) continue;
                worst = MathF.Max(worst, Vector3.Dot(e2, q) / d + clear);
            }
        return worst;
    }
}
