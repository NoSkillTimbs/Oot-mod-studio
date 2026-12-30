using System.Diagnostics;
using System.Numerics;
using System.Text.RegularExpressions;

namespace OotModStudio.Import.Source;

/// The search through the whole download for what a figure still lacks after the files named like it were joined. A whole
/// figure is only looked at, no other file is read for it.
public static partial class ModelPieces
{
    /// What a figure can lack. Seen by its shape: a joint that is there and nothing on it, a head that is open.
    [Flags] public enum Gap { None = 0, Most = 1, Head = 2, Face = 4, Hair = 8, Hands = 16, Feet = 32 }

    internal static int MostFiles = 12;
    internal static TimeSpan MostTime = TimeSpan.FromSeconds(25);
    /// How many files searches have read since the program started (for the tests).
    internal static int FilesRead;

    /// <param name="File">null: only its name was looked at</param>
    /// <param name="Fits">what of the missing it fills; <see cref="Gap.None"/>: <paramref name="Why"/> says why it doesn't</param>
    public sealed record Offer(DownloadFiles.Entry Entry, Gap Fits, string? Why, string? File);

    static string Said(Gap g) => g switch
    {
        Gap.Most => "the file holds only a part of the body", Gap.Head => "the file holds a body without a head", Gap.Face => "the file's head has no face",
        Gap.Hair => "the file's head is open at the top", Gap.Hands => "the file's figure has no hands", _ => "the file's figure has no feet"
    };
    static IEnumerable<Gap> Each(Gap g) => Enum.GetValues<Gap>().Where(x => x != Gap.None && g.HasFlag(x));

    // ------------------------------------------------------------------ what is lacking

    /// <param name="named">the file's name says it is one piece (<see cref="Rank"/>); once pieces are joined only the shape counts</param>
    public static Gap Lacks(SourceModel m, bool named = true)
    {
        if (m.FromN64 || m.AutoRigged || m.Meshes.Count == 0 || m.Bones.Count < 15 && !(named && Rank(m.File) > 0)) return Gap.None;
        var lack = named || Rank(m.File) == 0 ? Missing(m) : ByShape(m); if (lack == Lack.Most) return Gap.Most;
        float tall = Tall(m); if (!(tall > 1e-4f)) return Gap.None;
        var res = lack == Lack.Head ? Gap.Head : Gap.None; var slots = m.Bones.Select(b => Rig.NameClassifier.Classify(b.Name)).ToList();
        // (a few triangles tell nothing of a head)
        if (res == Gap.None && m.TriangleCount >= 100 && Head(m) is >= 0 and var head) res |= Open(m, head, tall);
        // (loose fingers without their hand are MissingHands' to complete: it knows the hand by its joints, looks next door too, and tells)
        if (Ends(m, slots, Rig.Part.Hand, Rig.Part.Forearm, tall) && MissingHands.Sides(m).Count == 0) res |= Gap.Hands;
        if (Ends(m, slots, Rig.Part.Foot, Rig.Part.Calf, tall)) res |= Gap.Feet;
        return res;
    }

    /// Both arms (or legs) are there down to the wrist and nothing comes after it. One alone is the figure's look.
    static bool Ends(SourceModel m, List<Rig.Slot?> slots, Rig.Part end, Rig.Part before, float tall)
    {
        Vector3 P(int b) => m.Bones[b].BindWorld.Translation; int bare = 0;
        foreach (int side in new[] { 1, -1 })
        {
            int at = Enumerable.Range(0, slots.Count).Where(b => slots[b] is { Twist: false } s && s.Part == end && s.Side == side).OrderBy(b => Depth(m, b)).FirstOrDefault(-1); if (at < 0) return false;
            int up = m.Bones[at].Parent; for (int c = 0; up >= 0 && !(slots[up] is { Twist: false } s && s.Part == before) && c++ < slots.Count; up = m.Bones[up].Parent) { }
            if (up < 0 || Vector3.Distance(P(up), P(at)) is var along && !(along > 0.02f * tall && along < 0.4f * tall)) return false;
            var way = Vector3.Normalize(P(at) - P(up)); bool limb = false; int past = 0; var middle = (P(at) + P(up)) / 2;
            foreach (var x in m.Meshes)
                foreach (var p in x.Positions)
                {
                    if (!limb && Vector3.Distance(p, middle) < 0.09f * tall) limb = true;
                    if (Vector3.Distance(p, P(at)) < 0.14f * tall && Vector3.Dot(p - P(at), way) > 0.012f * tall && ++past > 8) return false;
                }
            if (!limb) return false;
            bare++;
        }
        return bare == 2;
    }

    /// The head seen from inside: open at the top (no hair, no scalp), or at one side (no face).
    static Gap Open(SourceModel m, int head, float tall)
    {
        var from = m.Bones[head].BindWorld.Translation + new Vector3(0, 0.03f * tall, 0); float reach = 0.5f * tall, above = tall;   // (a small figure's head can be half of it: its top is looked for further up)
        // every look goes upward: only what lies above the start can be in the way
        var near = new List<MeshData>();
        foreach (var x in m.Meshes)
        {
            var tris = new List<uint>();
            for (int t = 0; t + 2 < x.Indices.Length; t += 3)
            {
                Vector3 a = x.Positions[x.Indices[t]], b = x.Positions[x.Indices[t + 1]], c = x.Positions[x.Indices[t + 2]];
                if (MathF.Max(a.Y, MathF.Max(b.Y, c.Y)) > from.Y && MathF.Min((a - from).Length(), MathF.Min((b - from).Length(), (c - from).Length())) < above) tris.AddRange([x.Indices[t], x.Indices[t + 1], x.Indices[t + 2]]);
            }
            if (tris.Count > 0) near.Add(new MeshData { Name = x.Name, Positions = x.Positions, Indices = [.. tris] });
        }
        const int Round = 12; bool Shut(float up, int a, float reach) { float turn = a * MathF.Tau / Round; var way = new Vector3(MathF.Cos(up) * MathF.Cos(turn), MathF.Sin(up), MathF.Cos(up) * MathF.Sin(turn)); return near.Any(x => Hits(x, from, way, reach)); }
        var side = new bool[Round]; Parallel.For(0, Round, a => side[a] = Shut(0.1f, a, reach) || Shut(0.35f, a, reach) || Shut(0.6f, a, reach));
        var top = new bool[3 * Round]; Parallel.For(0, top.Length, i => top[i] = Shut(0.9f + 0.25f * (i / Round), i % Round, above));
        int widest = 0; for (int a = 0, run = 0; a < 2 * Round; a++) widest = Math.Max(widest, run = side[a % Round] ? 0 : run + 1); widest = Math.Min(widest, Round);
        bool noHair = top.Count(t => t) * 2 < top.Length;
        // open all round and above: only a collar or a mask is there
        return (noHair ? Gap.Hair : Gap.None) | (widest >= (noHair ? 5 : 4) ? Gap.Face : Gap.None);
    }

    // ------------------------------------------------------------------ which files to look at

    [GeneratedRegex(@"^(dmg\w*|damaged?|broken|condition|dirty|blood\w*|torn|wounded|injured|nude|naked|outline|shadow|aura|preview|eff\d\w*)$", RegexOptions.IgnoreCase)] private static partial Regex OtherLook();
    [GeneratedRegex(@"^(high|low|hi|lo|hd|sd|mid|sp|ssp|lod\d*|mesh|model|sk|skm|sm|chr|ch|cos|base|common|shared|default|generic|new|old|left|right|male|female|fbx|out|part|piece)$", RegexOptions.IgnoreCase)] private static partial Regex SaysNothing();
    [GeneratedRegex(@"^(?<w>[A-Za-z]+?)(?<q>high|low)?\d*$", RegexOptions.IgnoreCase)] private static partial Regex Word();
    [GeneratedRegex(@"[_\-. ]+|(?<=[a-z])(?=[A-Z])")] private static partial Regex Cuts();

    static string[] Words(string stem) => [.. Cuts().Split(stem).Where(t => t.Length > 0)];
    /// "headhigh": the word "head".
    static string Bare(string t) => Word().Match(t) is { Success: true } m ? m.Groups["w"].Value : t;

    static Gap For(string word) => word.ToLowerInvariant() switch
    {
        "head" or "kao" => Gap.Head | Gap.Face | Gap.Hair, "face" => Gap.Head | Gap.Face, "hair" or "scalp" => Gap.Hair,
        "hand" or "hands" or "glove" or "gloves" or "gauntlet" or "gauntlets" or "arm" or "arms" => Gap.Hands,
        "foot" or "feet" or "shoe" or "shoes" or "boot" or "boots" or "leg" or "legs" or "sock" or "socks" => Gap.Feet, _ => Gap.None
    };
    static bool Trunked(string w) => Trunk().IsMatch(w); static bool PieceWord(string w) => For(w) != Gap.None || Trunked(w) || Limb().IsMatch(w) || Top().IsMatch(w);

    /// The words of a name that say whose it is: none of a part of the body, none of a size.
    static HashSet<string> Whose(string stem) => Words(stem).Where(t => !PieceWord(Bare(t)) && !SaysNothing().IsMatch(t) && !t.All(char.IsAsciiDigit)).Select(t => t.ToLowerInvariant()).ToHashSet();

    /// How good a file is by its name and place, the best first.
    sealed record Look(DownloadFiles.Entry Entry, Gap For, bool Own, int Apart, bool Low, string What);

    /// The download's other models, sorted by how likely they hold what is missing; what can't be a piece by its name is left out.
    static List<Look> Sorted(string file, Gap gap, DownloadFiles download, IReadOnlyCollection<string> used)
    {
        string stem = Path.GetFileNameWithoutExtension(file), ext = Path.GetExtension(file); string? id = Id(stem); var mine = Whose(stem); var home = download.HomeOf(file);
        // the figure's own name says it is a weapon, a hat: whoever picked it wants just that
        if (gap == Gap.Most && id == null && (FileIdentification.IsExtra(stem) || Words(stem).Any(w => NotAPiece().IsMatch(w) || Top().IsMatch(Bare(w)) || Limb().IsMatch(Bare(w))))) return [];
        var taken = used.Append(file).Select(Plain).ToHashSet(); var models = download.Models.Where(e => Types.Contains(Path.GetExtension(e.Name).ToLowerInvariant()) && e.Size > 0).ToList();
        // the other characters of the download, by their bodies; and what is joined already, by its kind ("hair03" for "hair00")
        var bodies = models.Where(e => Words(e.Stem).Any(w => Trunked(Bare(w)))).Select(e => Whose(e.Stem)).Where(w => w.Count > 0 && !w.Overlaps(mine)).ToList();
        string? Sort(string s) => id != null ? Id(s) != null ? Kind(s, id).What : null : Named(s)?.What; var kinds = used.Select(f => Sort(Path.GetFileNameWithoutExtension(f))).OfType<string>().Where(k => k.Length > 0).ToHashSet();
        static string Plain(string f) => Regex.Replace(ModelPackage.PlainStem(f), "_opencollada$", "");
        var res = new List<Look>();
        foreach (var same in models.GroupBy(e => (Plain(e.Name), string.Join('/', e.Folders))))
        {
            // one file in several formats: the figure's own format
            var e = same.OrderByDescending(x => Path.GetExtension(x.Name).Equals(ext, StringComparison.OrdinalIgnoreCase)).ThenBy(x => Array.IndexOf(Types, Path.GetExtension(x.Name).ToLowerInvariant())).First(); var words = Words(e.Stem);
            if (taken.Contains(same.Key.Item1) || FileIdentification.IsExtra(e.Name) || ModelPackage.IsMotion(e.Name) || FileIdentification.Outfit(e.Name) != null || words.Any(w => NotAPiece().IsMatch(Bare(w)) || OtherLook().IsMatch(w))) continue;
            var its = words.Select(w => For(Bare(w))).Aggregate(Gap.None, (a, b) => a | b); bool piece = words.Any(w => PieceWord(Bare(w))); if (gap == Gap.Most && piece) its |= Gap.Most;
            if (piece && (its & gap) == 0) continue;
            var whose = Whose(e.Stem); bool own = whose.Overlaps(mine); string? its_id = Id(e.Stem);
            if (id != null && its_id != null) { if (!e.Stem.Split('_', '-', ' ', '.').Any(t => Same(t, id))) continue; own = true; if (kinds.Contains(Sort(e.Stem)!)) continue; }
            else if (Named(e.Stem)?.What is { } k && kinds.Contains(k)) continue;
            // a head is always somebody's; a pair of gloves may have a name of its own unless that name has a body too
            if (!own && whose.Count > 0 && mine.Count > 0 && (bodies.Any(b => b.Overlaps(whose)) || (its & (Gap.Head | Gap.Face | Gap.Hair)) != 0)) continue;
            if (download.Loose && !own && !(piece && whose.Count == 0)) continue;
            res.Add(new(e, its & gap, own, DownloadFiles.Apart(home, e.Folders), words.Any(w => w.Equals("low", StringComparison.OrdinalIgnoreCase) || Word().Match(w).Groups["q"].Value.Equals("low", StringComparison.OrdinalIgnoreCase)), string.Join(' ', words.Select(Bare).Where(PieceWord)).ToLowerInvariant()));
        }
        int number = id != null ? Kind(stem, id).Number : -1; bool Outfit(Look l) => id != null && Id(l.Entry.Stem) != null && Kind(l.Entry.Stem, id).Number == number;
        // a whole head before its face, a face before the hair
        static int First(Gap g) => (g & (Gap.Head | Gap.Face)) != 0 ? 0 : 1;
        return [.. res.OrderBy(l => l.For == Gap.None).ThenByDescending(l => l.Own).ThenBy(l => First(l.For)).ThenBy(l => l.Apart).ThenByDescending(Outfit).ThenBy(l => l.Low).ThenByDescending(l => l.Entry.Size).ThenBy(l => l.Entry.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// The files that would be looked at for these gaps, by their names alone.
    internal static List<string> ByName(string file, Gap gap, DownloadFiles download) => [.. Sorted(file, gap, download, []).Select(l => l.Entry.Name)];

    // ------------------------------------------------------------------ whether a file fits

    /// Sets the piece on the figure when it fills something the figure lacks and lies where the figure has nothing. The figure
    /// is only changed when it does; the piece as read is never changed.
    /// <param name="told">its name says it is what is missing; else a head must be one all round</param>
    static (Gap Fills, string? Why) Fit(SourceModel m, SourceModel piece, Gap gap, bool named, bool told = true)
    {
        float tall = Tall(m); var (lo, hi) = Ends(piece); if (gap != Gap.Most && hi - lo > 0.75f * tall) return (Gap.None, "it is a whole figure of its own");
        var trial = m.WithOwnPose(); var own = piece.WithOwnPose(); foreach (var x in own.Meshes) { x.Positions = [.. x.Positions]; x.BoneIndices = [.. x.BoneIndices]; }
        // (its materials get other names when the figure has them already: put back when it isn't used)
        var names = own.Materials.Select(x => x.Name).ToList(); int had = m.Meshes.Count; void Back() { for (int i = 0; i < names.Count; i++) own.Materials[i].Name = names[i]; }
        string? why = AddFile(trial, own);
        if (why != null && (gap & (Gap.Hands | Gap.Feet)) != 0) { if (Add(trial, own, Lack.Most)) why = null; }
        if (why != null) { Back(); return (Gap.None, why); }
        if (Covers(m, trial.Meshes.Skip(had), tall) > 0.6f) { Back(); return (Gap.None, "it lies where the figure has skin already"); }
        var left = Lacks(trial, false); var fills = gap & ~left; if (!told && left.HasFlag(Gap.Face | Gap.Hair)) fills &= ~Gap.Head; if (gap == Gap.Most) fills = Gap.Most;
        if (fills == Gap.None) { Back(); return (Gap.None, "it doesn't fill what is missing"); }
        m.Bones.Clear(); m.Bones.AddRange(trial.Bones); m.Meshes.Clear(); m.Meshes.AddRange(trial.Meshes); m.Materials.Clear(); m.Materials.AddRange(trial.Materials);
        m.PartObject.Clear(); foreach (var (k, v) in trial.PartObject) m.PartObject[k] = v;
        return (fills, null);

        // (a few points at the origin are an exporter's dummy)
        static (float, float) Ends(SourceModel s) { var y = s.Meshes.SelectMany(x => x.Positions).Select(p => p.Y).DefaultIfEmpty().Order().ToList(); return (y[y.Count / 50], y[^(y.Count / 50 + 1)]); }
    }

    [GeneratedRegex(@"helm|mask|visor|hood|armet|kabuto|cowl", RegexOptions.IgnoreCase)] private static partial Regex Cover();
    /// Something that covers the head, by the name of the part or of its material, and painted.
    static bool Masked(SourceModel m) => m.Meshes.Any(x => x.Material >= 0 && x.Material < m.Materials.Count && m.Materials[x.Material] is var of && (of.AlbedoFile != null || of.EmbeddedAlbedo != null) && (Cover().IsMatch(m.ObjectOf(x.Name)) || Cover().IsMatch(of.Name)));

    /// How much of the new skin lies on the figure's own.
    static float Covers(SourceModel m, IEnumerable<MeshData> added, float tall)
    {
        float cell = MathF.Max(1e-5f, 0.012f * tall); (int, int, int) Key(Vector3 p) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell)); var have = new HashSet<(int, int, int)>();
        foreach (var x in m.Meshes)
        {
            foreach (var p in x.Positions) have.Add(Key(p));
            for (int t = 0; t + 2 < x.Indices.Length; t += 3) have.Add(Key((x.Positions[x.Indices[t]] + x.Positions[x.Indices[t + 1]] + x.Positions[x.Indices[t + 2]]) / 3));
        }
        int on = 0, all = 0;
        foreach (var p in added.SelectMany(x => x.Positions))
        {
            var (a, b, c) = Key(p); all++; bool hit = false;
            for (int i = -1; i < 2 && !hit; i++) for (int j = -1; j < 2 && !hit; j++) for (int k = -1; k < 2 && !hit; k++) hit = have.Contains((a + i, b + j, c + k));
            if (hit) on++;
        }
        return all == 0 ? 1 : on / (float)all;
    }

    // ------------------------------------------------------------------ the search

    /// Joins what the whole download has for what the figure still lacks, and says what was found and what wasn't.
    static void Search(SourceModel m, string file, Func<string, SourceModel> read, List<string> used)
    {
        bool named = used.Count == 0; var gap = Lacks(m, named); if (gap == Gap.None) return;
        var clock = Stopwatch.StartNew(); var download = DownloadFiles.Of(file); int count = 0; double pace = 0; bool late = false;
        SourceModel? Try(string f) { try { FilesRead++; count++; return read(f); } catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { return null; } }
        void Took(string f, string name, Gap fills, bool noted)
        {
            used.Add(f); foreach (var g in Each(fills)) m.Warnings.Add($"{Said(g)}: joined with {name}");
            gap = Lacks(m, false);
        }
        // a copy that was put together before: the same pieces again
        foreach (var f in DownloadFiles.Noted(file)) if (gap != Gap.None && Try(f) is { } known && Fit(m, known, gap, named) is { Fills: not Gap.None and var fills }) Took(f, Path.GetFileName(f), fills, true);
        if (gap == Gap.None || download == null) return;

        var no = new List<(Look Look, string Why)>(); var waiting = new List<(Look Look, string File, SourceModel Model)>(); var done = new HashSet<DownloadFiles.Entry>(); int left = 0; count = 0;
        while (gap != Gap.None)
        {
            var looks = Sorted(file, gap, download, used).Where(l => !done.Contains(l.Entry)).ToList(); if (looks.Count == 0) break;
            // the time a file takes goes by its size; one that wouldn't be read in time isn't begun
            var next = looks.Find(l => clock.Elapsed.TotalSeconds + Math.Max(pace, 4e-8) * l.Entry.Size < MostTime.TotalSeconds); left = looks.Count;
            if (next == null || count >= MostFiles) { late = true; break; }
            done.Add(next.Entry); double began = clock.Elapsed.TotalSeconds; if (download.File(next.Entry) is not { } f) continue;
            var piece = Try(f); pace = Math.Max(pace, (clock.Elapsed.TotalSeconds - began) / Math.Max(next.Entry.Size, 1 << 20)); if (piece == null) { no.Add((next, "it can't be read")); continue; }
            waiting.Add((next, f, piece));
            // one that found no hold may find it on the piece just joined (a glove on the arm)
            for (bool more = true; more && gap != Gap.None;)
            {
                more = false;
                foreach (var w in waiting.ToList())
                {
                    var (fills, why) = Fit(m, w.Model, gap, named, w.Look.For != Gap.None); no.RemoveAll(x => x.Look == w.Look); if (fills == Gap.None) { no.Add((w.Look, why!)); continue; }
                    waiting.Remove(w); more = true; DownloadFiles.Keep(file, w.File, w.Model); string name = Path.GetFileName(w.File); Took(w.File, name, fills, false);
                    if (w.Look.For != Gap.None && looks.Find(l => l != w.Look && !done.Contains(l.Entry) && l.What == w.Look.What && l.Own == w.Look.Own && l.Apart == w.Look.Apart && l.Low == w.Look.Low) is { } twin)
                        m.Warnings.Add($"{Path.GetFileName(twin.Entry.Name)} may fit too; {name} is joined. For the other one, take the joined one out of the unpacked download and import that folder.");
                    if (gap == Gap.None) break;
                }
            }
        }
        foreach (var (l, why) in no.Where(x => x.Look.For != Gap.None).Take(3)) m.Warnings.Add($"{Path.GetFileName(l.Entry.Name)} was found but isn't joined: {why}. If it belongs to the model, join the two in a 3D program first.");
        // (a look into the head can be wrong: asked, and not of a figure whose helmet or mask has a picture)
        // nor of what a joined file has by its name (a face with holes for the eyes is one)
        var asked = gap & (Gap.Face | Gap.Hair) & ~used.SelectMany(f => Words(Path.GetFileNameWithoutExtension(f))).Aggregate(Gap.None, (all, w) => all | For(Bare(w)));
        if (asked != Gap.None && (gap & (Gap.Head | Gap.Most)) == 0 && !Masked(m))
            m.Warnings.Add((asked.HasFlag(Gap.Face) ? "Is the face missing?" : "Is the hair missing?") + " No file of the download has it. Look at the preview: if it is there or meant to be so, all is well. If not, unpack the download, put a file that has it beside the model, and import that folder.");
        // said only of what is surely missing
        foreach (var g in Each(gap & ~(Gap.Face | Gap.Hair)))
            m.Warnings.Add(late ? $"{Said(g)}: the search stopped after {count} files, {left} were left. Unpack the download, put the file that has it beside the model, and import that folder."
                : $"{Said(g)}, and no file of the download fits. Unpack the download, put a file that has it beside the model, and import that folder.");
    }

    /// For a list to pick from: what the download holds for what the figure lacks, each file read and tried on it. The figure isn't changed.
    /// <param name="read">reads one file; null: judged by the names alone</param>
    public static List<Offer> Offers(SourceModel figure, DownloadFiles download, Func<string, SourceModel>? read = null)
    {
        var gap = Lacks(figure); var res = new List<Offer>(); if (gap == Gap.None) return res; var clock = Stopwatch.StartNew(); int count = 0;
        foreach (var l in Sorted(figure.File, gap, download, []))
        {
            if (read == null || count >= MostFiles || clock.Elapsed > MostTime) { res.Add(new(l.Entry, l.For, null, null)); continue; }
            if (download.File(l.Entry) is not { } f) { res.Add(new(l.Entry, Gap.None, "it can't be read", null)); continue; }
            count++; SourceModel piece; try { piece = read(f); } catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException) { res.Add(new(l.Entry, Gap.None, "it can't be read", f)); continue; }
            var (fills, why) = Fit(figure.WithOwnPose(), piece, gap, true, l.For != Gap.None); res.Add(new(l.Entry, fills, why, f));
        }
        return res;
    }
}
