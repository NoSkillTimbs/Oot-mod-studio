using System.Numerics;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Rig;
using OotModStudio.Import.Write;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Import.Swap;

/// Cutscene clips for a swapped character. The game plays a cutscene's clips (Dm_…_&lt;model project&gt;.anim) straight
/// onto whatever model the actor shows, without the retargeting its animation sets get, so a swapped model would
/// take the old skeleton's bone lengths and rest rotations. Both working community mods ship every such archive
/// retargeted offline; measured on their files, the rule they follow is:
///  * every bone keeps the world orientation the clip gives it on the old skeleton (so a limb points where it did:
///    Link's A-pose arm follows Malon's arm): world = clipWorld · C, with C the rest-frame difference after the new bone
///    is swung to point along the old one. The swing follows the swap's own rule for "a pose difference, not an axis
///    layout" (<see cref="SwapAxes.Swings(Vector3, Vector3)"/>, beyond <see cref="SwapAxes.Swung"/>). A bone whose axes
///    are laid out differently from the old skeleton's (young Malon's Waist, 120° from Link's) is given the old
///    skeleton's axes by the swap before the bake (<see cref="SwapAxes"/>; the bake runs on the turned model), so its C
///    is only the pose difference left over, near identity; built with --keep-axes, C carries the whole difference;
///  * every bone's translation moves by the difference in rest translation (new rest + clip − old rest), so bone
///    lengths are the new skeleton's and animated offsets (cloth helpers) are kept (a much shorter limb or finger bone takes them at its own size);
///  * the face rig (Face_Root and below) turns and moves relative to the head the way Link's does relative to his,
///    seen from the heads' rest frames and put on the new head as it is now. Its offsets are sized per region:
///    eyelids by the eye gap, brows by the brow spacing, the mouth (lips, chin, cheeks, nose) by the mouth width.
///    Dampé's face, which hangs off Head where Link's hangs off Head_2, had been left behind his head, and his
///    chin and lids were pulled out of shape in the Master Sword cutscenes. Faces laid out like Link's (Malon,
///    Zelda, Saria) come out as before;
///  * the swing that lines a limb up with the old one (A-pose arms) is for limbs only, not the neck, head or face:
///    Dampé's hunched neck, swung up like Link's, pitched his head and face 88° away from where Link looks;
///  * Root plays as it is (the character stays where the cutscene puts it); so does Skl_Root, the pelvis, unless the two
///    models' pelvis heights differ by more than 10%: then its height is scaled by their ratio so the feet stay on the
///    ground (a child's cutscene played by a grown-up), and its travel across the floor stays the clip's.
/// Every clip keeps its name, slot, length and loop flag; the archive's other animations are untouched.
public static class CutsceneRetarget
{
    /// The game's clip archives made for <paramref name="modelProject"/> that are not one of its animation sets:
    /// Model/*_&lt;project&gt;.anim.bfres.zs (Dm_HrlField_0070_Npc_Hylia_WN_Malon_Adult, Npc_Pierre_BlewOcarinaByPlayer_Player_Child).
    public static List<string> Archives(Studio studio, string modelProject, IEnumerable<string> animationSets)
    {
        if (studio.Vanilla == null) return [];
        var sets = animationSets.Select(Mods.ResourcePaths.AnimArchive).ToHashSet(StringComparer.Ordinal);
        string suffix = "_" + modelProject + ".anim.bfres.zs";
        return studio.Vanilla.Paths
            .Where(p => p.StartsWith("Model/", StringComparison.Ordinal) && p.EndsWith(suffix, StringComparison.Ordinal) && !sets.Contains(p))
            .OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    public sealed class Report
    {
        public int Clips, Retargeted;
        /// Root's scale when the model is shown at the old one's size (Bake's sizeToOriginal), else 1.
        public float Size = 1;
        /// The factor the pelvis (Skl_Root) motion was scaled by: the new model's pelvis height over the old one's,
        /// or 1 when they are within <see cref="PelvisTolerance"/> of each other.
        public double PelvisScale = 1;
        public List<string> Kept { get; } = [];
        /// Quaternion tracks (Link's clavicles) copied from the game's clip unchanged (<see cref="KeepQuaternionTracks"/>).
        public int KeptTracks;
        /// Where the ocarina is held in this archive's ocarina clips (null: it has none).
        public OcarinaHold? Ocarina;
    }

    /// A bone the game's clip stores as a quaternion (mode 0x2000 clips mix them in: Link's clavicles, base w 0.7 and
    /// a RotateW curve) is copied from the game's clip unchanged when the new model's bone rests like the old one
    /// (same rest, same parent): the game reads it as it always does. Both reference mods ship these tracks exactly
    /// as the game's. Re-encoded as Euler from the preview's reading, the shoulders came out about 50° off (adult
    /// Zelda stood with her arms out sideways in Link's cutscenes). The clip keeps the game's rotation mode then, so
    /// its other (Euler) bones read as in the game's own clips. Returns how many tracks were kept.
    static int KeepQuaternionTracks(FskaClip enc, FskaClip template, Map map, IReadOnlyDictionary<string, Quaternion>? turns)
    {
        int kept = 0;
        for (int i = 0; i < enc.Bones.Count; i++)
        {
            var tpl = template.Bones.FirstOrDefault(b => b.Name == enc.Bones[i].Name);
            if (tpl == null || !IsQuaternionTrack(tpl) || turns?.ContainsKey(tpl.Name) == true) continue;
            int b = map.To.Bone(tpl.Name), s = map.From.Bone(tpl.Name);
            if (b < 0 || s < 0) continue;
            int tp = map.To.Bones[b].Parent, sp = map.From.Bones[s].Parent;
            bool sameParent = tp < 0 ? sp < 0 : sp >= 0 && map.To.Bones[tp].Name == map.From.Bones[sp].Name;
            float turn = 2 * MathF.Acos(Math.Min(1, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(map.To.Bones[b].Rotation), Quaternion.Normalize(map.From.Bones[s].Rotation)))));
            if (!sameParent || turn > 1f * MathF.PI / 180 || (map.To.Bones[b].Translation - map.From.Bones[s].Translation).Length() > 0.02f) continue;
            enc.Bones[i] = Copy(tpl);
            if (map.Size != 1) enc.Bones[i].Flags &= ~FskaBone.SegmentScaleCompensate;
            kept++;
        }
        if (kept > 0) { enc.Flags = (enc.Flags & ~0x7000u) | (template.Flags & 0x7000u); enc.Finish(); }
        return kept;
    }

    /// The game's own quaternion tracks in a mode 0x2000 clip: a RotateW curve, or a base rotation whose w isn't 1.
    static bool IsQuaternionTrack(FskaBone b)
    {
        if ((b.Flags & 0x1000) != 0) return true;
        if ((b.Flags & FskaBone.BaseRotate) == 0) return false;
        int at = (b.Flags & FskaBone.BaseScale) != 0 ? 3 : 0;
        return b.Base.Length > at + 3 && MathF.Abs(b.Base[at + 3] - 1) > 1e-4f;
    }

    static FskaBone Copy(FskaBone b)
    {
        var c = new FskaBone { Name = b.Name, Flags = b.Flags, BeginRotate = b.BeginRotate, BeginTranslate = b.BeginTranslate, BeginBaseTranslate = b.BeginBaseTranslate, Base = [.. b.Base] };
        foreach (var x in b.Curves)
            c.Curves.Add(new FskaCurve { Flags = x.Flags, Target = x.Target, Start = x.Start, End = x.End, Scale = x.Scale, Offset = x.Offset, Delta = x.Delta, Pad = x.Pad, Count = x.Count, FrameData = [.. x.FrameData], KeyData = [.. x.KeyData] });
        return c;
    }

    /// The archive with each skeletal clip retargeted from <paramref name="from"/> (the model it was made for) onto
    /// <paramref name="to"/> (the model the actor shows now). Clips longer than <see cref="FskaEncoder.MaxFrames"/> get
    /// float key frames, as the game's own long cutscene clips have.
    /// <param name="sizeToOriginal">the swap's <see cref="SwapOptions.CutsceneSize"/> (on by default): the new model is shown at the old model's size in
    /// the cutscene (a uniform scale on Root, by the pelvis heights) so the cutscene's camera frames it as it framed the
    /// old one; its motion then plays as the clip's. The tracks are written without segment scale compensation so the
    /// scale carries down the skeleton. See <see cref="Report.Size"/>.</param>
    /// <param name="importedFace">the new model is an import with its own face (<see cref="Map.Surface"/>): its lids,
    /// brows, lips and cheeks are moved to where the old face's go, not turned</param>
    /// <param name="turns">joints turned by hand in the import preview (ImportPlan.HandTurns): each turns about its own
    /// axes on every frame and carries what hangs from it</param>
    /// <param name="only">the clips to fit; the others stay as they are (null: all)</param>
    /// <param name="import">the new model was made from a file, not one of the game's own characters: said by the caller, who
    /// knows (<see cref="Map"/>: its hands are turned by their knuckles; a swap keeps the rule it was made by)</param>
    public static byte[] Bake(byte[] archivePlain, PreviewModel from, PreviewModel to, out Report report, bool sizeToOriginal = false, bool importedFace = false,
                              IReadOnlyDictionary<string, Quaternion>? turns = null, IReadOnlySet<string>? only = null, bool import = false)
    {
        report = new Report();
        var arc = AnimationArchive.Load(archivePlain);
        var existing = arc.Stored ?? Fska.ReadAll(new BfresImage(archivePlain));
        var map = new Map(from, to, sizeToOriginal, importedFace, import);
        bool floats = Floating.Suits(from, to);
        report.Size = map.Size;
        report.PelvisScale = map.PelvisScale;
        var edits = new List<AnimArchiveWriter.Edit>();
        // a turned joint no clip here moves (the model's own hair or cloth bones) gets a track of its own
        var free = turns is { Count: > 0 } ? turns.Keys.Where(n => arc.Skeletal.All(c => c.TrackIndex(n) < 0)).ToHashSet(StringComparer.Ordinal) : null;
        var templates = new Dictionary<string, FskaClip>(StringComparer.Ordinal); foreach (var c in existing) templates.TryAdd(c.Name, c);
        // the ocarina, held in front of the mouth by a model whose hands don't bring it there
        var ocarina = floats ? null : OcarinaHold.For(arc.Skeletal, arc.Name, from, to, (c, f) => Retarget(c, map, turns, free, f));
        report.Ocarina = ocarina;
        // the clips are fitted side by side (a set has hundreds) and written in their order
        var made = new (FskaClip Clip, int Kept)?[arc.Skeletal.Count];
        Parallel.For(0, made.Length, Workspace.Throttle.CpuOptions(), i =>
        {
            var clip = arc.Skeletal[i];
            if (only?.Contains(clip.Name) == false) return;
            if (!templates.TryGetValue(clip.Name, out var template)) return;
            var rt = floats ? Floating.Make(clip, from, to) : Retarget(clip, map, turns, free);
            if (ocarina is { Moves: true } && OcarinaHold.Plays(clip, arc.Name)) ocarina.Apply(clip, rt, null);
            var enc = FskaEncoder.Encode(rt, clip.Name, template, new FskaEncoder.Options { Loop = template.Loop, AllowLongClips = true, NoSegmentScaleCompensate = floats || map.Size != 1 });
            made[i] = (enc, floats ? 0 : KeepQuaternionTracks(enc, template, map, turns));
            if (!floats) map.Reuse(rt);   // the encoded clip has its own copy
            clip.Release();   // three sets are fitted at once, and each holds hundreds of clips
        });
        for (int i = 0; i < made.Length; i++)
        {
            report.Clips++;
            if (made[i] is not { } m) { report.Kept.Add($"{arc.Skeletal[i].Name}: not found in the archive's clip table"); continue; }
            report.KeptTracks += m.Kept; report.Retargeted++;
            edits.Add(new AnimArchiveWriter.Edit(arc.Skeletal[i].Name, m.Clip));
        }
        return edits.Count == 0 ? archivePlain : AnimArchiveWriter.Patch(archivePlain, edits);
    }

    /// Clips as <see cref="Bake"/> writes them onto a model, one frame at a time: what the game shows of an import whose
    /// clips ship baked. The import's preview and its checks play through this, so they can't show anything else. (The
    /// foot-plant marks aren't moved here; nothing is skinned to them.)
    public sealed class Played(PreviewModel from, PreviewModel to)
    {
        readonly Map _map = new(from, to, importedFace: true, import: true);
        OcarinaHold? _ocarina;

        public void Sample(SkeletalClip clip, float frame, Pose pose)
        {
            var r = Retarget(clip, _map, at: frame);
            if (OcarinaHold.Plays(clip, "") && (_ocarina ??= OcarinaHold.For([clip], "", from, to, (c, f) => Retarget(c, _map, at: f))) is { Moves: true } hold) hold.Apply(clip, r, frame);
            pose.CopyFrom(Pose.Bind(to));
            for (int b = 0; b < r.Driven.Length; b++)
                if (r.Driven[b]) { pose.Rotation[b] = r.Rotation[0][b]; pose.Translation[b] = r.Translation[0][b]; }
        }
    }

    /// Per new bone: the old bone of the same name and the rest correction C.
    internal sealed class Map
    {
        public readonly PreviewModel From, To;
        public readonly int[] Source;             // new bone -> old bone (-1: none)
        public readonly Quaternion[] Correction;  // C: oldWorld · C = newWorld at rest, after the swing
        public readonly Vector3[] RestOffset;     // new rest translation − old rest translation
        public readonly float[] Slide;            // how much of the clip's slide off the old rest is kept (see SlideOf)
        public readonly float PelvisScale = 1;    // Skl_Root's motion scale (see Report.PelvisScale)
        // the face rig (Face_Root and the bones under it) moves relative to the head, see the class notes
        public readonly bool[] Face;              // new bone is under Face_Root and has an old bone
        public readonly float[] FaceScale = [];   // per face bone: its region's size on the new face / on the old
        public readonly int HeadFrom = -1, HeadTo = -1;
        public readonly Quaternion HeadTurn;      // old head's rest frame -> new head's: inv(newHeadWorld) · oldHeadWorld
        public readonly Quaternion[] FaceRestFrom = [], FaceRestTo = [];   // bone's rest rotation in its head's frame

        public readonly float Size = 1;          // Root's scale when the model is shown at the old one's size (1: its own)

        /// Per new bone, for an imported face: a surface face bone (lid, brow, lip, cheek, nose, chin point and the pivots
        /// and helpers among them, teeth and tongue; not the eyeballs or the jaw) is moved, not turned: it goes where the old
        /// bone goes relative to the head (scaled by <see cref="FaceScale"/>) and keeps its rest turn. The old face's
        /// bones turn about points laid out for its own lids and lips; an import's skin reaches much further from them
        /// (lash wings 2-3 cm from the lid bones, a mouth's unmapped bones' skin moved onto the lip bones),
        /// and the 46 degree lid turn of Link's ocarina blink swung the lashes off the face, the 38 degree lip turns tore
        /// the mouth 3.5 cm open. Moved only, the skin keeps its shape and follows the old face's lid and lip lines.
        public readonly bool[] Surface = [];
        public readonly Vector3[] RestInHeadTo = [], RestInHeadFrom = [];   // rest position in the head's rest frame
        /// The new face's up (lower lid to upper lid) and forward (out of the face) in its head's rest frame, zero when
        /// it has no lids or nose; and per side (0 = _L, 1 = _R) its mid lid bones and their rest gap along up, and the way from the upper lid to the lower.
        public readonly Vector3 FaceUp, FaceForward;
        /// How much further a narrow mouth's lips move up and down than sideways (1: alike). By the width alone an anime
        /// mouth hardly opened to speak; the width only matters sideways, where it pinched.
        public readonly float MouthTall = 1;
        /// The lips of an import's narrow mouth, null for any other: per new bone where along the mouth it is (-1 and 1 the corners, NaN: no lip bone).
        /// Such a lip is a short straight line at rest; the game's is a wide bow whose bones even that bow out as they go, and bone by bone
        /// the small lip folded into an M, an inverted V or a zigzag. So its bones go up and down along one bow: the upper lip's by the bow nearest to
        /// the game's bones, by the mouth's width; the lower lip's from the same corners to its own middle, which opens by <see cref="MouthTall"/>.
        public readonly float[]? LipAt;
        readonly (int Source, float A, float B, float C)[] _lipFit = [];
        readonly int _lipMid = -1;

        /// The lips' bow in one frame (a + b x + c x x for the upper one, and the lower one's middle), by how far each old bone has gone up, scaled to the face.
        public (float A, float B, float C, float Low) LipBow(Func<int, float> up)
        {
            float a = 0, b = 0, c = 0; foreach (var (s, fa, fb, fc) in _lipFit) { float y = up(s); a += fa * y; b += fb * y; c += fc * y; }
            return (a, b, c, MouthTall * up(_lipMid));
        }

        public float LipRise(int bone, (float A, float B, float C, float Low) bow)
        {
            float x = LipAt![bone]; bool upper = To.Bones[bone].Name.Contains("Up", StringComparison.Ordinal);
            return upper ? bow.A + bow.B * x + bow.C * x * x : bow.B * x + bow.Low + (bow.A + bow.C - bow.Low) * x * x;
        }
        public readonly (int Up, int Down, float Gap, Vector3 Way)[] Lids = [];
        /// How much of a blink an imported face's upper lid does; the lower one hardly rises, so the shut eye has the
        /// lower lid's own curve. Link's lids meet half way down, which pulled both flat.
        public const float UpperLidPart = CutsceneRetarget.UpperLidPart;
        /// How far (of the eye's height) a shutting lid comes forward, to pass over the eye instead of through it.
        public const float LidOut = CutsceneRetarget.LidOut;
        /// Out of the face, in the new head's rest frame (the nose says it; else the game's forward).
        public readonly Vector3 LidForward;
        /// The brows of an import over its own forehead (<see cref="Rig.BrowFit"/>; null: none, or a swap), and the rest pose's axes in the head's rest frame.
        public readonly Action<Vector3[], float[]>? Brows;
        public readonly Matrix4x4 HeadRest, IntoHead;
        /// Frames of fitted clips that are done with, for the next clip: a set has hundreds of clips of hundreds of frames,
        /// and new ones for each were most of what an import threw away. Every bone of a frame is written before it is read.
        readonly System.Collections.Concurrent.ConcurrentBag<(Quaternion[] R, Vector3[] T)> _spare = [];
        public (Quaternion[] R, Vector3[] T) Frame() => _spare.TryTake(out var f) ? f : (new Quaternion[To.Bones.Count], new Vector3[To.Bones.Count]);
        public void Reuse(RetargetResult done)
        {
            for (int f = 0; f < done.Rotation.Length; f++) _spare.Add((done.Rotation[f], done.Translation[f]));
        }

        public Map(PreviewModel from, PreviewModel to, bool sizeToOriginal = false, bool importedFace = false, bool import = false)
        {
            From = from; To = to;
            if (sizeToOriginal && PelvisHeight(from) is > 0.05f and var sf && PelvisHeight(to) is > 0.05f and var st && MathF.Abs(sf / st - 1) > PelvisTolerance) Size = sf / st;
            else if (PelvisHeight(from) is > 0.05f and var hf && PelvisHeight(to) is > 0.05f and var ht && MathF.Abs(ht / hf - 1) > PelvisTolerance) PelvisScale = ht / hf;
            int n = to.Bones.Count;
            var faceNames = ClipBinding.FaceBoneNames(to);
            Face = new bool[n];
            HeadFrom = from.Bone("Head"); HeadTo = to.Bone("Head");
            if (HeadFrom >= 0 && HeadTo >= 0)
            {
                for (int b = 0; b < n; b++) Face[b] = InFace(to, b) && from.Bone(to.Bones[b].Name) >= 0 && InFace(from, from.Bone(to.Bones[b].Name));
                var hf_ = WorldOf(from, HeadFrom); var ht_ = WorldOf(to, HeadTo);
                HeadTurn = Quaternion.Normalize(Quaternion.Inverse(ht_) * hf_);
                FaceRestFrom = new Quaternion[n]; FaceRestTo = new Quaternion[n];
                for (int b = 0; b < n; b++)
                    if (Face[b])
                    {
                        FaceRestFrom[b] = Quaternion.Normalize(Quaternion.Inverse(hf_) * WorldOf(from, from.Bone(to.Bones[b].Name)));
                        FaceRestTo[b] = Quaternion.Normalize(Quaternion.Inverse(ht_) * WorldOf(to, b));
                    }
                FaceScale = new float[n];
                var across = import ? SkinnedWidth(to) : MouthWidth;
                for (int b = 0; b < n; b++) if (Face[b]) FaceScale[b] = RegionScale(from, to, to.Bones[b].Name, across);
                if (importedFace)
                {
                    // never wider open, for the size of the face, than the old one: a mouth rigged with two lip bones far from
                    // the nose (a small one) was scaled up until its corners tore
                    if (Ratio(from, to, [("Eyeball_Root_L", "Eyeball_Root_R")]) is { } size)
                        for (int b = 0; b < n; b++)
                            if (Face[b] && IsMouth(to.Bones[b].Name)) FaceScale[b] = MathF.Min(FaceScale[b], size);
                            // brow bones much further apart than the eyes say stand in the middle of the brows, not at their inner ends
                            else if (Face[b] && to.Bones[b].Name.Contains("Eyebrow", StringComparison.Ordinal) && FaceScale[b] > 1.5f * size) FaceScale[b] = size;
                    Surface = new bool[n]; RestInHeadTo = new Vector3[n]; RestInHeadFrom = new Vector3[from.Bones.Count];
                    var tw = to.World(Pose.Bind(to)); var fw = from.World(Pose.Bind(from));
                    Matrix4x4.Invert(tw[HeadTo], out var thi); HeadRest = tw[HeadTo]; IntoHead = thi; Matrix4x4.Invert(fw[HeadFrom], out var fhi);
                    for (int b = 0; b < n; b++)
                    {
                        RestInHeadTo[b] = Vector3.Transform(tw[b].Translation, thi);
                        Surface[b] = Face[b] && IsSurface(to.Bones[b].Name);
                    }
                    for (int b = 0; b < from.Bones.Count; b++) RestInHeadFrom[b] = Vector3.Transform(fw[b].Translation, fhi);
                    var lids = new List<(int, int, float, Vector3)>(); var level = Vector3.TransformNormal(Vector3.UnitY, thi); bool crooked = import && Crooked(to, tw);
                    if (crooked) FaceUp = Vector3.Normalize(level);
                    foreach (var side in new[] { "_L", "_R" })
                        if (to.Bone("Eyelid_Up_Mid" + side) is var u and >= 0 && to.Bone("Eyelid_Down_Mid" + side) is var d and >= 0 && from.Bone("Eyelid_Up_Mid" + side) >= 0 && from.Bone("Eyelid_Down_Mid" + side) >= 0)
                        {
                            if (FaceUp == Vector3.Zero && (RestInHeadTo[u] - RestInHeadTo[d]).Length() > 1e-4f) FaceUp = Vector3.Normalize(RestInHeadTo[u] - RestInHeadTo[d]);
                            var way = crooked && LidSkin(to, u, d) is { } skin ? Vector3.TransformNormal(skin, thi) : RestInHeadTo[d] - RestInHeadTo[u];
                            lids.Add((u, d, -Vector3.Dot(way, FaceUp), way));
                        }
                    if (Ratio(from, to, MouthHeight) is { } tall && Ratio(from, to, across) is { } wide && wide < 0.75f * tall) MouthTall = MathF.Sqrt(MathF.Min(tall, 1.2f) / wide) is > 1 and var mt ? mt : 1;
                    if (import && MouthTall > 1 && FaceUp != Vector3.Zero && (_lipMid = from.Bone("Lip_Down")) >= 0
                        && across.Select(p => Span(to, p.Item1, p.Item2) / 2).Where(x => x > 1e-4f).DefaultIfEmpty(0).Max() is > 0 and var half)
                    {
                        var skin = Skinned(to); float mid = across.Where(p => to.Bone(p.Item1) >= 0 && to.Bone(p.Item2) >= 0).Average(p => (tw[to.Bone(p.Item1)].Translation.X + tw[to.Bone(p.Item2)].Translation.X) / 2);
                        var at = Enumerable.Range(0, n).Select(b => Face[b] && to.Bones[b].Name.StartsWith("Lip_", StringComparison.Ordinal) ? Math.Clamp((tw[b].Translation.X - mid) / half, -1, 1) : float.NaN).ToArray();
                        var row = Enumerable.Range(0, n).Where(b => !float.IsNaN(at[b]) && to.Bones[b].Name.StartsWith("Lip_Up", StringComparison.Ordinal) && skin[b] >= 1).ToArray();
                        if (Bow([.. row.Select(b => at[b])]) is { } fit) { _lipFit = [.. row.Select((b, k) => (from.Bone(to.Bones[b].Name), fit[k].X, fit[k].Y, fit[k].Z))]; LipAt = at; }
                    }
                    if (FaceUp != Vector3.Zero && to.Bone("Nose") is var nose and >= 0)
                    {
                        var f = RestInHeadTo[nose] - Vector3.Dot(RestInHeadTo[nose], FaceUp) * FaceUp;
                        if (f.Length() > 1e-4f) FaceForward = Vector3.Normalize(f);
                    }
                    Lids = FaceUp != Vector3.Zero ? [.. lids] : [];
                    var ahead = Vector3.TransformNormal(Vector3.UnitZ, thi); ahead -= Vector3.Dot(ahead, FaceUp) * FaceUp;
                    if (FaceUp != Vector3.Zero && ahead.Length() > 1e-6f) LidForward = Vector3.Normalize(ahead);
                    if (import && to.Meshes.Count > 0) Brows = Rig.BrowFit.RideOf(to);
                }
            }
            Source = new int[n]; Correction = new Quaternion[n]; RestOffset = new Vector3[n]; Slide = new float[n]; Array.Fill(Slide, 1f);
            // C[b] (old bone frame -> new bone frame), from the root down: the new bone's rest relative to its parent
            // (the parent's correction carried over: inv(oldLocal) · C[parent] · newLocal), then, when both bones point
            // at a child they share, swung in the old bone's frame so the new one points the same way. A limb whose
            // rest pose differs (Link's A-pose arm) gets C = identity and copies the clip's world rotation; a bone whose
            // axes are laid out differently keeps that difference (on a swapped model SwapAxes has already given such
            // bones the old skeleton's axes, so what is left is small).
            for (int b = 0; b < n; b++)
            {
                int s = from.Bone(to.Bones[b].Name);
                Source[b] = s;
                if (s < 0) { Correction[b] = Quaternion.Identity; continue; }
                int tp = to.Bones[b].Parent, sp = from.Bones[s].Parent;
                // the parent correction applies when both parents are the same bone. When they aren't (Link's face hangs
                // off Head_2, Dampé's off Head), the new parent's correction is still carried over, through the old
                // bones between the two (inv(oldWorld(sp)) · oldWorld(new parent's old bone) · C[new parent]): from
                // the rest frames alone, a turn given to the new parent (Dampé's hunched neck swung up like Link's)
                // left his face out, 88° off his head, and the face mesh stretched between them in cutscenes
                var cp = tp >= 0 && sp >= 0 && Source[tp] == sp ? Correction[tp]
                       : tp >= 0 && sp >= 0 && Source[tp] >= 0 ? Quaternion.Normalize(Quaternion.Inverse(WorldOf(from, sp)) * WorldOf(from, Source[tp]) * Correction[tp])
                       : sp >= 0 && tp >= 0 ? Quaternion.Normalize(Quaternion.Inverse(WorldOf(from, sp)) * WorldOf(to, tp)) : Quaternion.Identity;
                var c = Quaternion.Normalize(Quaternion.Inverse(from.Bones[s].Rotation) * cp * to.Bones[b].Rotation);
                // the swing is for limbs: the face turns with the head it sits on (a swing here put Dampé's face back
                // where Link's face points, off his own head), and the neck and head keep their rest-relative motion
                // (swung up like Link's, Dampé's hunched neck pitched his head and face 88° from where Link looks)
                if (!InFace(to, b) && !NeckOrHead(to.Bones[b].Name) && !Trunk(to.Bones[b].Name) && CommonChild(from, to, s, b) is var (sc, tc))
                {
                    var dt = Vector3.Transform(Vector3.Normalize(to.Bones[tc].Translation), c);
                    var ds = Vector3.Normalize(from.Bones[sc].Translation);
                    // only a different rest pose (A-pose arms, 45°) is matched; small differences in how a limb is set
                    // (legs, 14°) keep the rest-relative motion, as the reference mods do. The limit is the swap's
                    // (SwapAxes.Swung); the directions here are the first shared child's, in the bones' rest frames
                    // (a hand's first child is a palm bone a finger's breadth from the wrist, which says nothing of where the
                    // hand points: by it an import's hand was turned up to 40 degrees under its own fingers and the palm tore. Its knuckles say it;
                    // a game character's swap keeps the rule it was made by)
                    if (import && SwapAxes.Swings(dt, ds) && Knuckles(from, s) is { } ks && Knuckles(to, b) is { } kt) (dt, ds) = (Vector3.Transform(kt, c), ks);
                    if (SwapAxes.Swings(dt, ds)) c = Quaternion.Normalize(SwapAxes.Arc(dt, ds) * c);
                }
                Correction[b] = c;
                RestOffset[b] = to.Bones[b].Translation - from.Bones[s].Translation;
                Slide[b] = SlideOf(to.Bones[b].Name, from.Bones[s].Translation.Length(), to.Bones[b].Translation.Length());
            }
        }

        /// How much of a limb, neck or finger bone's slide is kept on a much shorter bone: the two lengths' ratio. Clips
        /// slide the joints of big characters (Darunia's fingers 9 cm on a 25 cm hand, a Stalfos's neck 4 cm); kept
        /// whole on a girl's 3 cm finger bone they pulled her fingers into sticks. Bones within a quarter of the old
        /// length keep the clip's slide, as the reference mods do.
        static float SlideOf(string name, float old, float now) =>
            old > 0.01f && now < 0.75f * old && SlideBones.Any(p => name.StartsWith(p, StringComparison.Ordinal)) ? now / old : 1f;

        static readonly string[] SlideBones = ["Spine", "Neck", "Head", "Clavicle", "Arm_", "Wrist", "Finger_", "Leg_", "Ankle", "Toe"];

        /// The way from a wrist to its middle knuckle, in the wrist's own frame; null for any other bone, or a hand without that finger.
        static Vector3? Knuckles(PreviewModel m, int wrist)
        {
            string n = m.Bones[wrist].Name; if (n is not ("Wrist_L" or "Wrist_R") || m.Bone("Finger_C_1" + n[5..]) is not (>= 0 and var k)) return null;
            var at = Vector3.Zero; int i = k;
            for (; i >= 0 && i != wrist; i = m.Bones[i].Parent) at = Vector3.Transform(at, m.Bones[i].Rotation) + m.Bones[i].Translation;
            return i == wrist && at.LengthSquared() > 1e-8f ? Vector3.Normalize(at) : null;
        }

        /// The trunk (Skl_Root, Waist, Spine_1, Spine_2): not limbs, never swung. Their first child is one branch of
        /// several (the left hip, the left clavicle): an import whose hips sit level with its Waist had the pelvis rolled
        /// about 45° toward the left hip, one foot 17 cm above the other in the idle; its spine was swung toward the
        /// left clavicle (about 20°).
        static bool Trunk(string name) => name is "Skl_Root" or "Waist" || name.StartsWith("Spine", StringComparison.Ordinal);

        /// The neck and head chain (Neck, Neck_1, Head, Head_2): not limbs, never swung.
        static bool NeckOrHead(string name) => name.StartsWith("Neck", StringComparison.Ordinal) || name.StartsWith("Head", StringComparison.Ordinal);

        /// Face_Root or a bone under it.
        static bool InFace(PreviewModel m, int b)
        {
            for (int i = b; i >= 0; i = m.Bones[i].Parent) if (m.Bones[i].Name == "Face_Root") return true;
            return false;
        }

        /// The first child of the old bone (by bone order) that the new bone also has as a child, both with a length.
        static (int, int)? CommonChild(PreviewModel from, PreviewModel to, int s, int b)
        {
            for (int c = 0; c < from.Bones.Count; c++)
            {
                if (from.Bones[c].Parent != s || from.Bones[c].Translation.LengthSquared() < 1e-8f) continue;
                int tc = to.Bone(from.Bones[c].Name);
                if (tc >= 0 && to.Bones[tc].Parent == b && to.Bones[tc].Translation.LengthSquared() >= 1e-8f) return (c, tc);
            }
            return null;
        }
    }

    /// Pelvis heights within this fraction of each other keep the clip's pelvis motion as it is (the reference mods'
    /// young Link and young Malon differ by 2.6%); beyond it the motion is scaled so the feet stay on the ground (a
    /// child's clip on adult Zelda: 1.74 times).
    public const float PelvisTolerance = 0.1f;
    internal const float UpperLidPart = 0.85f, LidOut = 0.35f, Upright = 0.85f;

    /// Whether a side's two mid lid bones don't stand one over the other: a file can hang a lid from a point inside the eye or
    /// beside its middle. The line between them is then not the face's up, nor their distance the eye's height.
    static bool Crooked(PreviewModel m, Matrix4x4[] rest) => new[] { "_L", "_R" }.Any(side => m.Bone("Eyelid_Up_Mid" + side) is var u and >= 0 && m.Bone("Eyelid_Down_Mid" + side) is var d and >= 0
        && rest[u].Translation - rest[d].Translation is var line && line.Length() > 1e-4f && Vector3.Normalize(line).Y < Upright);

    /// From the upper lid's edge to the lower one's at rest, in the middle of the eye, by the skin that goes with the two lid bones: the
    /// part that leaves the eye widest, for lashes hang over the edge. Null where no skin says.
    internal static Vector3? LidSkin(PreviewModel m, int up, int down)
    {
        Vector3? widest = null;
        foreach (var x in m.Meshes)
        {
            List<Vector3> On(int bone)
            {
                var on = Enumerable.Range(0, x.Bones.Length).Where(q => x.Bones[q] == bone && x.Weights[q] > 0.05f).ToList(); if (on.Count == 0) return [];
                float half = on.Max(q => x.Weights[q]) / 2; return [.. on.Where(q => x.Weights[q] >= half).Select(q => x.Positions[q / x.Influences])];
            }
            var (a, b) = (On(up), On(down)); if (a.Count == 0 || b.Count == 0) continue;
            float lo = a.Min(p => p.X), hi = a.Max(p => p.X), mid = (lo + hi) / 2, near = (hi - lo) / 6;
            a.RemoveAll(p => MathF.Abs(p.X - mid) > near); b.RemoveAll(p => MathF.Abs(p.X - mid) > near); if (a.Count == 0 || b.Count == 0) continue;
            var way = b.MaxBy(p => p.Y) - a.MinBy(p => p.Y); way.X = 0; if (-way.Y > MathF.Max(1e-3f, -(widest?.Y ?? 0))) widest = way;
        }
        return widest;
    }

    /// How much bigger the face region a face bone belongs to is on the new face than on the old one, from spans
    /// both rigs have (the first pair found in both): eyelids and eyeballs by the eye gap, brows by the brow spacing,
    /// the mouth (lips, chin, teeth, tongue, cheeks, smile lines, nose) by its height, or its width when that is under 3/4 of it (the jaw opens
    /// up and down: by the width, 4.4x on Dampé against 2.6x tall, his lower lip dropped twice as far as Link's for
    /// his face); anything else, or a region with no such pair, by the eyes' spacing; 1 when nothing can be measured.
    /// Not the reach of the face from the head: that is set by where the head's pivot sits (Dampé's chin is 2x
    /// Link's from it, his eye gap 0.78x), and Dampé's lids opened to 3x their rest gap.
    /// A face bone moved, not turned (see <see cref="Map.Surface"/>): every one but the eyeballs and the jaw.
    static bool IsSurface(string bone)
    {
        string n = bone.StartsWith("Ph_", StringComparison.Ordinal) ? bone[3..] : bone;
        if (n == "Chin" || n.StartsWith("Eyeball", StringComparison.Ordinal)) return false;
        // teeth and tongue too: turned, an import's lower teeth swung 5.8 cm in the organ scene
        return n.StartsWith("Teeth", StringComparison.Ordinal) || n.StartsWith("Tongue", StringComparison.Ordinal) || n.StartsWith("Eyelid", StringComparison.Ordinal) || n.StartsWith("Eyebrow", StringComparison.Ordinal) || n.StartsWith("Lip", StringComparison.Ordinal)
            || n.StartsWith("Cheek", StringComparison.Ordinal) || n.StartsWith("SmileLine", StringComparison.Ordinal) || n.StartsWith("Mouth", StringComparison.Ordinal)
            || n == "Nose" || n == "Chin_Point";
    }

    static readonly (string, string)[] MouthHeight = [("Nose", "Chin_Point"), ("Lip_Up", "Chin_Point"), ("Nose", "Chin")], MouthWidth = [("Lip_Up_2_L", "Lip_Up_2_R"), ("Lip_Up_3_L", "Lip_Up_3_R"), ("Lip_Up_1_L", "Lip_Up_1_R")];
    static bool IsMouth(string bone) => bone.Contains("Lip_", StringComparison.Ordinal) || bone.Contains("Teeth", StringComparison.Ordinal) || bone.Contains("Chin", StringComparison.Ordinal) || bone.Contains("Tongue", StringComparison.Ordinal);

    /// How much skin hangs on each bone (the sum of its weights).
    static float[] Skinned(PreviewModel m)
    {
        var skin = new float[m.Bones.Count];
        foreach (var x in m.Meshes) for (int q = 0; q < x.Bones.Length; q++) if (x.Weights[q] > 0 && x.Bones[q] is >= 0 and var b && b < skin.Length) skin[b] += x.Weights[q];
        return skin;
    }

    /// For points at these places the parts each one's height has in the nearest a + b x + c x x (least squares); null when they are too few to say a bow.
    static Vector3[]? Bow(float[] at)
    {
        float s1 = at.Sum(), s2 = at.Sum(x => x * x), s3 = at.Sum(x => x * x * x), s4 = at.Sum(x => x * x * x * x);
        var sums = new Matrix4x4(at.Length, s1, s2, 0, s1, s2, s3, 0, s2, s3, s4, 0, 0, 0, 0, 1);
        return at.Length < 3 || MathF.Abs(sums.GetDeterminant()) < 1e-3f || !Matrix4x4.Invert(sums, out var back) ? null : [.. at.Select(x => Vector3.Transform(new Vector3(1, x, x * x), back))];
    }

    /// The pairs of lip bones that say how wide an import's mouth is: those that carry skin. The ones its file has no bone for stay where the
    /// game's face had them, twice as far apart as a small mouth is wide, and by them its lips were moved as far as the game's.
    static (string, string)[] SkinnedWidth(PreviewModel m)
    {
        var skin = Skinned(m); bool On(string bone) => m.Bone(bone) is >= 0 and var b && skin[b] >= 1;
        return MouthWidth.Where(p => On(p.Item1) && On(p.Item2)).ToArray() is { Length: > 0 } on ? on : MouthWidth;
    }

    static float RegionScale(PreviewModel from, PreviewModel to, string bone, (string, string)[] mouthWidth)
    {
        string n = bone.StartsWith("Ph_", StringComparison.Ordinal) ? bone[3..] : bone;
        (string, string)[] eyes = [("Eyelid_Up_Mid_L", "Eyelid_Down_Mid_L"), ("Eyelid_Up_Mid_R", "Eyelid_Down_Mid_R")];
        (string, string)[] spacing = [("Eyeball_Root_L", "Eyeball_Root_R")];
        (string, string)[] brows = [("Eyebrow_In_L", "Eyebrow_In_R"), ("Eyebrow_Mid_L", "Eyebrow_Mid_R")];
        var mouth = MouthHeight;
        static bool Starts(string x, params string[] p) => p.Any(q => x.StartsWith(q, StringComparison.Ordinal));
        var region = Starts(n, "Eyelid", "Eyeball") ? eyes
                   : Starts(n, "Eyebrow") ? brows
                   : Starts(n, "Lip", "Chin", "Teeth", "Tongue", "Mouth", "SmileLine", "Cheek", "Nose") ? mouth
                   : spacing;
        // a mouth much narrower than its height says moves by its width: an anime mouth is small on a long face (one
        // import's: 1.6x Ganondorf's nose to chin, 0.25x his width), and by the height alone its lips were pulled 1.6x
        // as far as his on a mouth a quarter as wide, pinching the face in the cutscenes. Faces of the game's own build
        // (Malon on Link) are within this and keep the height (CutsceneBakeBaseline)
        if (region == mouth && Ratio(from, to, mouth) is { } tall && Ratio(from, to, mouthWidth) is { } wide && wide < 0.75f * tall) return wide;
        return Ratio(from, to, region) ?? (region == mouth ? Ratio(from, to, mouthWidth) : null) ?? Ratio(from, to, spacing) ?? 1f;
    }

    static float? Ratio(PreviewModel from, PreviewModel to, (string A, string B)[] pairs)
    {
        foreach (var (a, b) in pairs)
            if (Span(from, a, b) is > 1e-4f and var f && Span(to, a, b) is > 1e-4f and var t) return Math.Clamp(t / f, 0.25f, 4f);
        return null;
    }

    /// The rest distance between two bones, or 0 when the model lacks one.
    static float Span(PreviewModel m, string a, string b)
    {
        int i = m.Bone(a), j = m.Bone(b);
        if (i < 0 || j < 0) return 0;
        var w = m.World(Pose.Bind(m));
        return (w[i].Translation - w[j].Translation).Length();
    }

    /// The pelvis (Skl_Root) height above the model's origin at rest, or 0 when it has none.
    static float PelvisHeight(PreviewModel m)
    {
        int b = m.Bone("Skl_Root");
        return b < 0 ? 0 : m.World(Pose.Bind(m))[b].Translation.Y;
    }

    /// A bone's rest world rotation.
    static Quaternion WorldOf(PreviewModel m, int bone)
    {
        var q = Quaternion.Identity;
        for (int i = bone; i >= 0; i = m.Bones[i].Parent) q = Quaternion.Normalize(m.Bones[i].Rotation * q);
        return q;
    }

    /// Root's scale when the model is shown at the old one's size, else null (rest scales).
    static Vector3[]? SizeScales(Map map)
    {
        if (map.Size == 1) return null;
        var r = map.To.Bones.Select(b => b.Scale).ToArray();
        int root = map.To.Bone("Root") is var x and >= 0 ? x : 0;
        r[root] *= map.Size;
        return r;
    }

    /// A Surface bone's offset from its rest in the new head's rest frame: the old bone's (source <paramref name="s"/>)
    /// offset from its rest relative to the old head, turned into the new head's frame and scaled to the face.
    static Vector3 SurfaceOffset(Map map, int s, int b, Vector3[] sPos, Quaternion[] sWorld)
    {
        var moved = InHead(map, s, b, sPos, sWorld);
        return map.MouthTall > 1 && IsMouth(map.To.Bones[b].Name) && !(map.LipAt != null && map.To.Bones[b].Name == "Teeth_Up")   // the upper teeth stay with the lip's bow
            ? moved + (map.MouthTall - 1) * Vector3.Dot(moved, map.FaceUp) * map.FaceUp : moved;
    }

    static Vector3 InHead(Map map, int s, int b, Vector3[] sPos, Quaternion[] sWorld) =>
        Vector3.Transform(Vector3.Transform(sPos[s] - sPos[map.HeadFrom], Quaternion.Inverse(sWorld[map.HeadFrom])) - map.RestInHeadFrom[s], map.HeadTurn) * map.FaceScale[b];

    /// Brows slide over the face, not into it (Link's sink back up to 0.35 cm under his brow ridge).
    static Vector3 Slid(Map map, Vector3 offset) => map.FaceForward != Vector3.Zero ? offset - Vector3.Dot(offset, map.FaceForward) * map.FaceForward : offset;

    /// The foot-plant marks this clip drives that can follow the new ankles: (mark, ankle, old Root, new Root), new bones
    /// except the old Root. Only with the model at its own size and the marks hanging off Root in both skeletons.
    static List<(int Mark, int Ankle, int SourceRoot, int Root)> Feet(Map map, SkeletalClip clip)
    {
        var res = new List<(int, int, int, int)>();
        if (map.Size != 1) return res;
        int tRoot = map.To.Bone("Root"), sRoot = map.From.Bone("Root");
        if (tRoot < 0 || sRoot < 0) return res;
        foreach (var side in new[] { "_L", "_R" })
            if (map.To.Bone("Ph_Pred_Ankle" + side) is var m and >= 0 && map.To.Bone("Ankle" + side) is var a and >= 0
                && map.Source[m] >= 0 && map.Source[a] >= 0 && map.To.Bones[m].Parent == tRoot
                && map.From.Bones[map.Source[m]].Parent == sRoot && clip.TrackIndex(map.To.Bones[m].Name) >= 0)
                res.Add((m, a, sRoot, tRoot));
        return res;
    }

    /// Moves a foot-plant mark by where the new ankle lands against the old one, one move per plant (see the body);
    /// a plant the old ankle never reaches takes the nearest plant's move, a clip with no contact the ankles' rest difference.
    static void MoveFootMarks(Vector3[][] tr, int mark, Vector3[] oldAnkle, Vector3[] newAnkle, Map map, bool loop = false)
    {
        // A mark holds still in the world from one reset to the next (one plant): Link's run clips step it by Root's
        // motion back each frame and jump it ahead when the next plant is chosen. Each plant gets ONE move (the new
        // ankle minus the old at that plant's contact, the frame of the plant where the old ankle is nearest the mark),
        // so the moved mark stays as still as the game's. A move per frame made it slide up to 1 cm a frame under the
        // planted foot and jump 1.5 cm at the loop seam (Move_Run): the foot IK pulled the foot along, a jerk per loop.
        int nf = tr.Length;
        if (nf == 0) return;
        const float Reset = 0.3f;   // a jump of more than 30 cm in a frame starts the next plant
        var seg = new int[nf]; int n = 0;
        for (int f = 1; f < nf; f++) { if (Vector3.Distance(tr[f][mark], tr[f - 1][mark]) > Reset) n++; seg[f] = n; }
        int count = n + 1;
        if (loop && count > 1 && Vector3.Distance(tr[0][mark], tr[nf - 1][mark]) <= Reset)
        {   // the last plant goes on past the seam into the first
            for (int f = 0; f < nf; f++) if (seg[f] == n) seg[f] = 0;
            count = n;
        }
        var moves = new Vector3?[count]; var bestD = new float[count];
        Array.Fill(bestD, 0.03f);
        for (int f = 0; f < nf; f++)
        {
            float d = Vector3.Distance(oldAnkle[f], tr[f][mark]);
            if (d < bestD[seg[f]]) { bestD[seg[f]] = d; moves[seg[f]] = newAnkle[f] - oldAnkle[f]; }
        }
        var rest = RestInRoot(map.To, map.To.Bone(map.To.Bones[mark].Name.Replace("Ph_Pred_", "")))
                 - RestInRoot(map.From, map.From.Bone(map.To.Bones[mark].Name.Replace("Ph_Pred_", "")));
        for (int f = 0; f < nf; f++)
        {
            var move = moves[seg[f]];
            for (int k = 1; move == null && k < count; k++) move = (seg[f] - k >= 0 ? moves[seg[f] - k] : null) ?? (seg[f] + k < count ? moves[seg[f] + k] : null);
            tr[f][mark] += move ?? rest;
        }
    }

    static Vector3 RestInRoot(PreviewModel m, int b) => b >= 0 ? m.Bones[b].BindWorld.Translation - (m.Bone("Root") is var r and >= 0 ? m.Bones[r].BindWorld.Translation : Vector3.Zero) : Vector3.Zero;

    /// <param name="at">only this frame (the foot-plant marks then stay as the clip has them); null: every frame</param>
    static RetargetResult Retarget(SkeletalClip clip, Map map, IReadOnlyDictionary<string, Quaternion>? turns = null, IReadOnlySet<string>? free = null, float? at = null)
    {
        var from = map.From; var to = map.To;
        var binding = ClipBinding.Same(clip, from);
        int nf = at != null ? 1 : clip.FrameCount + 1, nt = to.Bones.Count, ns = from.Bones.Count;
        var driven = new bool[nt];
        var tracked = new bool[nt];
        for (int b = 0; b < nt; b++) { tracked[b] = clip.TrackIndex(to.Bones[b].Name) >= 0; driven[b] = map.Source[b] >= 0 && tracked[b]; }
        var rot = new Quaternion[nf][]; var tr = new Vector3[nf][];
        var sWorld = new Quaternion[ns]; var tWorld = new Quaternion[nt];
        bool surface = map.Surface.Length > 0;
        var shut = new float[2]; var gaps = new float[2];   // per side: how far the eye is shut (0..1), and its rest gap
        var lidK = new float[3];   // per side (_L, _R, neither): how much of the lids' offsets is kept this frame
        var sPos = new Vector3[ns]; var tPos = new Vector3[nt];   // positions (rest scales, Root's size left out) for Surface
        // the foot-plant marks (Ph_Pred_Ankle_L/R, children of Root): the game's run clips set each one where that ankle
        // lands next (Link's ankle sits exactly on it at contact). Kept as they are, an import whose ankles land elsewhere
        // (one model's 4.3 cm in, 1.3 cm up) is pulled to Link's marks every step, and runs in jerks; they follow her ankles
        var feet = at == null ? Feet(map, clip) : [];
        var turned = new List<(int Bone, Quaternion Turn)>();
        foreach (var (name, turn) in turns ?? new Dictionary<string, Quaternion>())
        {
            int b = to.Bone(name);
            if (b < 0) continue;
            if (!driven[b] && free?.Contains(name) == true && to.Bones[b].Parent is var par and >= 0 && driven[par]) driven[b] = true;
            if (driven[b]) turned.Add((b, turn));
        }
        bool positions = surface || feet.Count > 0;
        var brows = !surface || map.Brows == null ? [] : Enumerable.Range(0, nt).Where(b => map.Surface[b] && driven[b] && to.Bones[b].Name.Contains("Eyebrow", StringComparison.Ordinal)).ToArray();
        var forward = brows.Length > 0 ? new float[nt] : null; var slid = new Vector3[brows.Length > 0 ? nt : 0];
        int lip = map.LipAt == null || !surface ? -1 : Array.FindIndex(map.LipAt, x => !float.IsNaN(x));
        var srcAnkle = feet.Select(_ => new Vector3[nf]).ToArray(); var dstAnkle = feet.Select(_ => new Vector3[nf]).ToArray();
        var rest = Pose.Bind(from); var p = new Pose(ns);
        for (int f = 0; f < nf; f++)
        {
            p.CopyFrom(rest);
            clip.Sample(at ?? f, p, binding);
            for (int i = 0; i < ns; i++) { int par = from.Bones[i].Parent; sWorld[i] = Quaternion.Normalize(par >= 0 ? sWorld[par] * p.Rotation[i] : p.Rotation[i]); }
            if (positions) for (int i = 0; i < ns; i++) { int par = from.Bones[i].Parent; sPos[i] = par >= 0 ? sPos[par] + Vector3.Transform(p.Translation[i] * from.Bones[par].Scale, sWorld[par]) : p.Translation[i]; }
            lidK[0] = lidK[1] = lidK[2] = 1; shut[0] = shut[1] = 0;
            for (int side = 0; side < map.Lids.Length && surface; side++)
            {
                var (u, d, gap, _) = map.Lids[side];
                float closing = Vector3.Dot(SurfaceOffset(map, map.Source[u], u, sPos, sWorld) - SurfaceOffset(map, map.Source[d], d, sPos, sWorld), map.FaceUp);
                int at01 = map.To.Bones[u].Name.EndsWith('L') ? 0 : 1; gaps[at01] = gap;
                if (gap > 0 && gap + closing < 0) lidK[at01] = Math.Clamp(-gap / closing, 0, 1);
                if (gap > 0) shut[at01] = Math.Clamp(-closing / gap, 0, 1);
            }
            if (forward != null)
            {
                foreach (int b in brows) slid[b] = Vector3.TransformNormal(Slid(map, SurfaceOffset(map, map.Source[b], b, sPos, sWorld)), map.HeadRest);
                map.Brows!(slid, forward);
            }
            var bow = lip < 0 ? default : map.LipBow(s => Vector3.Dot(InHead(map, s, lip, sPos, sWorld), map.FaceUp));
            var (r, t) = map.Frame();
            for (int b = 0; b < nt; b++)
            {
                int par = to.Bones[b].Parent;
                var parentWorld = par >= 0 ? tWorld[par] : Quaternion.Identity;
                int s = map.Source[b];
                string name = to.Bones[b].Name;
                if (!driven[b] || s < 0 || !tracked[b]) { r[b] = to.Bones[b].Rotation; t[b] = to.Bones[b].Translation; }
                else if (surface && map.Surface[b] && par >= 0)
                {
                    // moved, not turned (Map.Surface): the old bone's offset from its rest, in the old head's rest frame,
                    // turned into the new head's and scaled to the face, from the new bone's rest; the rest turn kept
                    var headNow = tWorld[map.HeadTo];
                    var offset = SurfaceOffset(map, s, b, sPos, sWorld);
                    if (lip >= 0 && !float.IsNaN(map.LipAt![b])) offset += (map.LipRise(b, bow) - Vector3.Dot(offset, map.FaceUp)) * map.FaceUp;
                    // the lids meet but don't cross: Link's lids squeeze 0.8 cm past each other (his lid mesh is made
                    // for it); scaled onto an import's they still crossed 0.5 cm and folded its eyes shut into creases
                    if (name.Contains("Eyelid", StringComparison.Ordinal) && name.Length > 2) offset *= lidK[name.EndsWith('L') ? 0 : name.EndsWith('R') ? 1 : 2];
                    int lidSide = name.EndsWith('L') ? 0 : 1;
                    if (map.Lids.Length > 0 && (name is "Eyelid_Up_Mid_L" or "Eyelid_Up_Mid_R" or "Eyelid_Down_Mid_L" or "Eyelid_Down_Mid_R") && shut[lidSide] is > 0 and var c)
                    {
                        bool upper = name.Contains("_Up_", StringComparison.Ordinal);
                        // from the new face's own lid to its other lid, in depth too, and a little out over the bulge of the
                        // eye between them; the old lid's own path fits only the old eye
                        var way = map.Lids[lidSide < map.Lids.Length ? lidSide : 0].Way;
                        offset = c * (upper ? Map.UpperLidPart : 1 - Map.UpperLidPart) * ((upper ? way : -way) + Map.LidOut * gaps[lidSide] * map.LidForward);
                    }
                    if (name.Contains("Eyebrow", StringComparison.Ordinal))
                    {
                        offset = Slid(map, offset);
                        if (forward != null) offset += Vector3.TransformNormal(new(0, 0, forward[b]), map.IntoHead);
                    }
                    var place = tPos[map.HeadTo] + Vector3.Transform(map.RestInHeadTo[b] + offset, headNow);
                    var world = Quaternion.Normalize(headNow * map.FaceRestTo[b]);
                    r[b] = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * world);
                    t[b] = Vector3.Transform(place - tPos[par], Quaternion.Inverse(parentWorld)) / to.Bones[par].Scale;
                }
                else if (map.Face[b] && par >= 0 && from.Bones[s].Parent is var sp and >= 0)
                {
                    // a face bone: Link's turn and offset relative to his head (head motion taken out), seen from the
                    // heads' rest frames (both face forward at rest), put on the new head as it is now
                    var headNow = tWorld[map.HeadTo];
                    var inHead = Quaternion.Normalize(Quaternion.Inverse(sWorld[map.HeadFrom]) * sWorld[s] * Quaternion.Inverse(map.FaceRestFrom[b]));
                    var turn = Quaternion.Normalize(map.HeadTurn * inHead * Quaternion.Inverse(map.HeadTurn));
                    var world = Quaternion.Normalize(headNow * turn * map.FaceRestTo[b]);
                    r[b] = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * world);
                    // the offset from rest: old parent -> old head -> new head (rest frames) -> new head now -> new parent
                    var moved = Vector3.Transform(p.Translation[s] - from.Bones[s].Translation, Quaternion.Inverse(sWorld[map.HeadFrom]) * sWorld[sp]);
                    var mine = Vector3.Transform(moved, Quaternion.Inverse(parentWorld) * headNow * map.HeadTurn);
                    t[b] = to.Bones[b].Translation + mine * map.FaceScale[b];
                }
                else
                {
                    var world = Quaternion.Normalize(sWorld[s] * map.Correction[b]);
                    r[b] = Quaternion.Normalize(Quaternion.Inverse(parentWorld) * world);
                    // Skl_Root: only its height is scaled (feet on the ground); its travel across the floor is the clip's, so a
                    // resized model stays on the cutscene's marks (scaled whole, a grown-up drifted off them)
                    // shown at the old size (Root scaled by Size), the clip's motion plays as it is in the world
                    t[b] = name == "Root" ? p.Translation[s]
                         : map.Size != 1 ? (name == "Skl_Root" ? p.Translation[s] / map.Size : to.Bones[b].Translation + (p.Translation[s] - from.Bones[s].Translation) * map.Slide[b] / map.Size)
                         : name == "Skl_Root" ? new Vector3(p.Translation[s].X, p.Translation[s].Y * map.PelvisScale, p.Translation[s].Z)
                         : map.Slide[b] != 1 ? to.Bones[b].Translation + (p.Translation[s] - from.Bones[s].Translation) * map.Slide[b]
                         : p.Translation[s] + map.RestOffset[b];
                }
                tWorld[b] = Quaternion.Normalize(parentWorld * r[b]);
                if (positions) tPos[b] = par >= 0 ? tPos[par] + Vector3.Transform(t[b] * to.Bones[par].Scale, parentWorld) : (name == "Root" ? Vector3.Zero : t[b]);
            }
            // the hand turns last: in the loop the bones under a turned one would be fitted back to where the clip has them
            if (turned.Count > 0)
            {
                foreach (var (b, turn) in turned) r[b] = Quaternion.Normalize(r[b] * turn);
                if (feet.Count > 0)
                    for (int b = 0; b < nt; b++)
                    {
                        int par = to.Bones[b].Parent;
                        tPos[b] = par >= 0 ? tPos[par] + Vector3.Transform(t[b] * to.Bones[par].Scale, tWorld[par]) : tPos[b];
                        tWorld[b] = Quaternion.Normalize(par >= 0 ? tWorld[par] * r[b] : r[b]);
                    }
            }
            rot[f] = r; tr[f] = t;
            for (int k = 0; k < feet.Count; k++)
            {
                var (_, ankle, sRoot, tRoot) = feet[k];
                srcAnkle[k][f] = Vector3.Transform(sPos[map.Source[ankle]] - sPos[sRoot], Quaternion.Inverse(sWorld[sRoot]));
                dstAnkle[k][f] = Vector3.Transform(tPos[ankle] - tPos[tRoot], Quaternion.Inverse(tWorld[tRoot]));
        }
        }
        for (int k = 0; k < feet.Count; k++) MoveFootMarks(tr, feet[k].Mark, srcAnkle[k], dstAnkle[k], map, clip.Loop);
        return new RetargetResult
        {
            Target = to, FrameCount = clip.FrameCount, Fps = 30, Rotation = rot, Translation = tr, Driven = driven, BaseScale = SizeScales(map),
            Mapping = new RigMapping { SourceToTarget = [] }, HeightRatio = 1, Pelvis = to.Bone("Skl_Root"), Coverage = 1, SourceClip = clip.Name,
        };
    }
}
