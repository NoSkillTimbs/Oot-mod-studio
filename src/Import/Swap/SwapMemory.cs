using System.Collections.Concurrent;
using System.IO.Hashing;
using System.Numerics;
using System.Text;

namespace OotModStudio.Import.Swap;

/// The built-swap memory (review candidate C2): the swap's built pieces kept in memory for the session, each keyed by
/// everything it depends on, so a Position-panel Save redoes only what the moved points change and a swap made again
/// as it was reuses what it made.
///  * The plan (<see cref="ModelSwap.Plan(Studio, string, string, string?, SwapOptions?)"/>): keyed by the app build,
///    the game dump, the two actors, the mod folder and the plan's choices (<see cref="SwapOptions.MemoryKey"/>), and
///    held only while every file the plan read is as it read it: each read is noted with its stamp
///    (<see cref="SwapReads.Recorder"/>) and checked again before the plan is reused (a mod file written since: made
///    again). The attach points (read from the mod's .equipment-offsets.json) and the parts left out are worked out
///    for every copy, never kept: nothing else in a plan depends on them.
///  * The new model as made from the source (<see cref="ModelBytes"/>): keyed by the hash of every input's bytes and
///    every choice (bones added and placed, renames, moves, turns, axis turns, parts left out).
///  * The equipment fit of an unplaced model (<see cref="Fit"/>): keyed by the model's hash, the equipment files'
///    stamps, the tracks left out and the points fitted.
/// In memory only: nothing is kept across sessions (a disk tier would need every key part proved to miss when its
/// input changes; not done).
public static class SwapMemory
{
    /// Off: every call makes everything again (tests compare the two; a measurement's "before").
    public static bool Enabled { get; set; } = true;

    /// Counters for tests and measurements.
    public static int PlanHits, PlanMisses, ModelHits, ModelMisses, FitHits, FitMisses;

    static readonly string AppBuild = typeof(SwapMemory).Assembly.ManifestModule.ModuleVersionId.ToString("N");

    public static void Clear()
    {
        lock (Plans) Plans.Clear();
        lock (Models) Models.Clear();
        lock (Fits) Fits.Clear();
        lock (Gears) Gears.Clear();
    }

    // ------------------------------------------------------------------ the plan

    /// A plan as made, without its attach points: the positions in its notes and warnings where those go.
    internal sealed class PlanCore
    {
        public required SwapPlan Plan;
        public required List<string> Notes, Warnings;
        public required IReadOnlyDictionary<(char Kind, string Path), string?> Reads;
        public required List<RawBone> SourceBones;
        public required HashSet<string> FinalBones;
        /// PlanAttachOffsets' notes and warnings (index, count), and the turned-point warnings after them.
        public int NotesAt, NotesN, WarnAt, WarnN, TurnWarnAt, TurnWarnN;
        public long Used;
    }

    static readonly Dictionary<string, PlanCore> Plans = new(StringComparer.Ordinal);
    const int KeepPlans = 6;

    /// The key of a plan, or null when it can't be kept (no read module under it, a cutscene filter).
    internal static string? PlanKey(SwapBaseline B, string target, string source, string? modRoot, SwapOptions options)
    {
        if (!Enabled || B.Files is not StudioSwapFiles f || options.MemoryKey is not { } choices) return null;
        string mod = string.IsNullOrWhiteSpace(modRoot) ? "" : Path.GetFullPath(modRoot).TrimEnd('\\', '/').ToLowerInvariant();
        return $"{AppBuild}|{f.GameKey}|{target}|{source}|{mod}|{choices}";
    }

    internal static PlanCore? FindPlan(string key, SwapBaseline B)
    {
        PlanCore? core;
        lock (Plans) Plans.TryGetValue(key, out core);
        if (core == null || B.Files is not StudioSwapFiles f) { Interlocked.Increment(ref PlanMisses); return null; }
        foreach (var ((kind, path), stamp) in core.Reads)
        {
            bool same = kind == 'g' ? stamp == f.GameKey : f.ModStamp(path) == stamp;
            if (same) continue;
            lock (Plans) Plans.Remove(key);
            Interlocked.Increment(ref PlanMisses);
            return null;
        }
        core.Used = Environment.TickCount64;
        Interlocked.Increment(ref PlanHits);
        return core;
    }

    internal static void KeepPlan(string key, PlanCore core)
    {
        core.Used = Environment.TickCount64;
        lock (Plans)
        {
            Plans[key] = core;
            while (Plans.Count > KeepPlans) Plans.Remove(Plans.MinBy(kv => kv.Value.Used).Key);
        }
    }

    /// A caller's own copy of a kept plan for <paramref name="options"/>: its lists copied, and the attach points
    /// worked out again from <paramref name="options"/> and the mod (with their notes and warnings in the places a
    /// plan made from scratch has them).
    internal static SwapPlan PlanCopy(PlanCore core, SwapOptions options, string? modRoot)
    {
        var p = core.Plan.CopyFor(options);
        p.Notes.AddRange(core.Notes.Take(core.NotesAt));
        p.Warnings.AddRange(core.Warnings.Take(core.WarnAt));
        ModelSwap.PlanAttachOffsets(p, options, modRoot, core.SourceBones, core.FinalBones);
        p.Notes.AddRange(core.Notes.Skip(core.NotesAt + core.NotesN));
        p.Warnings.AddRange(core.Warnings.Skip(core.WarnAt + core.WarnN).Take(core.TurnWarnAt - (core.WarnAt + core.WarnN)));
        ModelSwap.TurnedPointWarnings(p);
        p.Warnings.AddRange(core.Warnings.Skip(core.TurnWarnAt + core.TurnWarnN));
        return p;
    }

    /// The files a plan reads, noted with their stamps (wraps the plan's file source while it is made).
    internal sealed class RecordingFiles(StudioSwapFiles inner) : ISwapFiles
    {
        public SwapReads.Recorder Recorder { get; } = new();
        public byte[]? Game(string romfsPath) { Recorder.Saw('g', romfsPath, inner.GameKey); return inner.Game(romfsPath); }
        public byte[]? Mod(string romfsPath) { Recorder.Saw('m', romfsPath, inner.ModStamp(romfsPath)); return inner.Mod(romfsPath); }
        public bool GameHas(string romfsPath) { Recorder.Saw('g', romfsPath, inner.GameKey); return inner.GameHas(romfsPath); }
        public bool ModHas(string romfsPath) { Recorder.Saw('m', romfsPath, inner.ModStamp(romfsPath)); return inner.ModHas(romfsPath); }
        public IEnumerable<string> GamePaths => inner.GamePaths;
    }

    // ------------------------------------------------------------------ the new model's bytes

    sealed class Kept<T> { public required T Value; public long Used; }

    static readonly Dictionary<string, Kept<(byte[] Bytes, List<string> Notes)>> Models = new(StringComparer.Ordinal);
    const int KeepModels = 6;

    /// The new model made by <paramref name="make"/> (bytes and its notes), kept by <paramref name="key"/>
    /// (<see cref="Key"/> of every input). The bytes handed out are a copy.
    internal static byte[] ModelBytes(string key, Func<List<string>, byte[]> make, ICollection<string> notes)
    {
        if (Enabled)
        {
            Kept<(byte[] Bytes, List<string> Notes)>? k;
            lock (Models) Models.TryGetValue(key, out k);
            if (k != null)
            {
                k.Used = Environment.TickCount64;
                Interlocked.Increment(ref ModelHits);
                foreach (var n in k.Value.Notes) notes.Add(n);
                return k.Value.Bytes.ToArray();
            }
        }
        Interlocked.Increment(ref ModelMisses);
        var own = new List<string>();
        var bytes = make(own);
        foreach (var n in own) notes.Add(n);
        if (Enabled)
            lock (Models)
            {
                Models[key] = new() { Value = (bytes.ToArray(), own), Used = Environment.TickCount64 };
                while (Models.Count > KeepModels) Models.Remove(Models.MinBy(kv => kv.Value.Used).Key);
            }
        return bytes;
    }

    // ------------------------------------------------------------------ the equipment fit

    /// Something made from files, kept while every file it read is as it read it.
    sealed class Read<T> { public required T Value; public required IReadOnlyDictionary<(char Kind, string Path), string?> Reads; public long Used; public required long Id; }

    static readonly Dictionary<string, Read<EquipmentFit.Gear?>> Gears = new(StringComparer.Ordinal);
    static readonly Dictionary<string, Kept<EquipmentFit.Result>> Fits = new(StringComparer.Ordinal);
    static long _ids;

    static bool Still(IReadOnlyDictionary<(char Kind, string Path), string?> reads, StudioSwapFiles f) =>
        reads.All(r => r.Key.Kind == 'g' ? r.Value == f.GameKey : f.ModStamp(r.Key.Path) == r.Value);

    /// The player's equipment for the fit (<see cref="EquipmentFit.Load"/>: Link's model, the equipment's packs and
    /// models, his clips), kept while every file it read is as it was, with an id that changes when it is loaded
    /// again (for the fit's key). Only read by the fit (EquipmentFit.Fit copies what it keeps).
    internal static (EquipmentFit.Gear? Gear, long Id) Gear(string player, SwapBaseline B)
    {
        if (!Enabled || B.Files is not StudioSwapFiles f) return (EquipmentFit.Load(player, B.Current, B.Game), Interlocked.Increment(ref _ids));
        string key = $"{AppBuild}|{f.GameKey}|{player}";
        Read<EquipmentFit.Gear?>? k;
        lock (Gears) Gears.TryGetValue(key, out k);
        if (k != null && Still(k.Reads, f)) { k.Used = Environment.TickCount64; Interlocked.Increment(ref FitHits); return (k.Value, k.Id); }
        var rec = new RecordingFiles(f);
        var rb = new SwapBaseline(rec);
        var gear = EquipmentFit.Load(player, rb.Current, rb.Game);
        var entry = new Read<EquipmentFit.Gear?> { Value = gear, Reads = new Dictionary<(char, string), string?>(rec.Recorder.Seen), Used = Environment.TickCount64, Id = Interlocked.Increment(ref _ids) };
        lock (Gears)
        {
            Gears[key] = entry;
            while (Gears.Count > 2) Gears.Remove(Gears.MinBy(kv => kv.Value.Used).Key);
        }
        Interlocked.Increment(ref FitMisses);
        return (gear, entry.Id);
    }

    /// The equipment fit made by <paramref name="fit"/>, kept by <paramref name="key"/> (the unplaced model's hash,
    /// the gear's id, the tracks left out and the points fitted). The result handed out is the kept one: the swap
    /// only reads it (its offsets and turns are copied into the plan). A cancelled fit throws and is not kept.
    internal static EquipmentFit.Result Fit(string key, Func<EquipmentFit.Result> fit)
    {
        if (Enabled)
        {
            Kept<EquipmentFit.Result>? k;
            lock (Fits) Fits.TryGetValue(key, out k);
            if (k != null) { k.Used = Environment.TickCount64; Interlocked.Increment(ref FitHits); return k.Value; }
        }
        Interlocked.Increment(ref FitMisses);
        var r = fit();
        if (Enabled)
            lock (Fits)
            {
                Fits[key] = new() { Value = r, Used = Environment.TickCount64 };
                while (Fits.Count > KeepModels) Fits.Remove(Fits.MinBy(kv => kv.Value.Used).Key);
            }
        return r;
    }

    // ------------------------------------------------------------------ keys

    /// A key over byte arrays and text: XxHash128 of each array (with its length), the text as it is.
    public sealed class Key
    {
        readonly StringBuilder _sb = new(AppBuild);
        public Key Add(string? text) { _sb.Append('|').Append(text ?? "\0"); return this; }
        public Key Add(byte[]? bytes)
        {
            if (bytes == null) return Add((string?)null);
            var h = XxHash128.HashToUInt128(bytes);
            _sb.Append('|').Append(bytes.Length).Append(':').Append(h.ToString("x32"));
            return this;
        }
        public Key Add(IEnumerable<string> items) => Add("[" + string.Join(",", items) + "]");
        public Key Add(IReadOnlyDictionary<string, Vector3>? v) =>
            Add(v == null ? "-" : string.Join(";", v.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={Bits(kv.Value)}")));
        public Key Add(IReadOnlyDictionary<string, string> v) => Add(string.Join(";", v.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")));
        static string Bits(Vector3 v) => $"{BitConverter.SingleToInt32Bits(v.X):x8}{BitConverter.SingleToInt32Bits(v.Y):x8}{BitConverter.SingleToInt32Bits(v.Z):x8}";
        public override string ToString() => _sb.ToString();
    }
}
