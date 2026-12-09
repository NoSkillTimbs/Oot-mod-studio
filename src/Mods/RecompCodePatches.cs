using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace OotModStudio.Mods;

/// Code patches (exefs/&lt;build id&gt;.ips) on the PC recomps. Hookshot and Longshot translate the game's code ahead
/// of time and leave a mod's exefs out ("exefs patches are left out (the code is compiled ahead of time)"), so a code
/// patch works there only when it is in the main the build was made from. A builder update, a
/// launcher update or a plain rebuild starts again from the game's clean main and drops it without a word.
///
/// This class bakes the library's IPS patches into a clean main (<see cref="Bake"/>), says whether a build already
/// has them (<see cref="StateOf"/>), and plans the rebuild of an unpatched build into a new folder beside it
/// (<see cref="PlanFor"/>), run headless by the build's own builder (<see cref="Run"/>). Nothing here starts a
/// rebuild by itself: the app shows the plan and the user starts it.
public static class RecompCodePatches
{
    // ------------------------------------------------------------------ IPS

    /// One write of a patch: <paramref name="Address"/> is the module's memory address (the IPS offset − 0x100).
    public sealed record Record(uint Address, byte[] Data)
    {
        public uint End => Address + (uint)Data.Length;
    }

    /// An IPS / IPS32 code patch for the module whose build id its file name gives (hex, trailing zero bytes left out).
    public sealed record CodePatch(string Source, string BuildId, IReadOnlyList<Record> Records)
    {
        public string Name => Path.GetFileName(Source);
    }

    /// Reads an IPS32 ("IPS32" … "EEOF") or IPS ("PATCH" … "EOF") file, RLE records included.
    public static CodePatch ReadIps(string file) => ReadIps(File.ReadAllBytes(file), file);

    public static CodePatch ReadIps(byte[] d, string source)
    {
        bool is32 = d.AsSpan().StartsWith("IPS32"u8);
        if (!is32 && !d.AsSpan().StartsWith("PATCH"u8)) throw new InvalidDataException($"{Path.GetFileName(source)} is not an IPS patch");
        int width = is32 ? 4 : 3, p = 5;
        var eof = is32 ? "EEOF"u8 : "EOF"u8;
        var recs = new List<Record>();
        while (true)
        {
            if (p + width > d.Length) throw new InvalidDataException($"{Path.GetFileName(source)} ends without its end marker");
            if (d.AsSpan(p, width).SequenceEqual(eof)) break;
            uint off = 0;
            for (int i = 0; i < width; i++) off = off << 8 | d[p + i];
            p += width;
            int size = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)); p += 2;
            byte[] data;
            if (size == 0)
            {
                int run = BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(p)); p += 2;
                data = Enumerable.Repeat(d[p++], run).ToArray();
            }
            else { data = d.AsSpan(p, size).ToArray(); p += size; }
            if (off < 0x100) throw new InvalidDataException($"{Path.GetFileName(source)} writes the module header (offset {off:X}), which no code patch does");
            recs.Add(new Record(off - 0x100, data));
        }
        return new CodePatch(source, NormaliseBuildId(Path.GetFileNameWithoutExtension(source)), recs);
    }

    /// A build id as upper-case hex, its trailing zero bytes left out (the way IPS files are named).
    public static string NormaliseBuildId(string hex)
    {
        hex = hex.Trim().ToUpperInvariant();
        if (hex.Length == 0 || hex.Length > 64 || !hex.All(Uri.IsHexDigit)) return hex;
        while (hex.Length >= 2 && hex.EndsWith("00", StringComparison.Ordinal)) hex = hex[..^2];
        return hex;
    }

    // ------------------------------------------------------------------ NSO

    /// An uncompressed NSO's layout: the three segments (file offset, memory offset, size) and the build id.
    sealed record Nso(byte[] Bytes, (int File, uint Mem, int Size)[] Segments, string BuildId)
    {
        public (int File, uint Mem, int Size) Text => Segments[0];
        public (int File, uint Mem, int Size) Ro => Segments[1];
        public (int File, uint Mem, int Size) Data => Segments[2];
    }

    static Nso ReadNso(byte[] b, bool checkHashes = true)
    {
        if (b.Length < 0x100 || !b.AsSpan().StartsWith("NSO0"u8)) throw new InvalidDataException("not an NSO module (main)");
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(0xC));
        if ((flags & 7) != 0) throw new InvalidDataException("main is compressed; the builders keep an uncompressed copy in their .hookshot_exefs / .longshot_exefs folder");
        var seg = new (int, uint, int)[3];
        for (int i = 0; i < 3; i++)
        {
            int o = 0x10 + 0x10 * i;
            seg[i] = ((int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o)), BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o + 4)), (int)BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o + 8)));
            if (seg[i].Item1 < 0 || seg[i].Item1 + seg[i].Item3 > b.Length) throw new InvalidDataException("main's segments run past its end");
            if (checkHashes && !SHA256.HashData(b.AsSpan(seg[i].Item1, seg[i].Item3)).AsSpan().SequenceEqual(b.AsSpan(0xA0 + 0x20 * i, 0x20)))
                throw new InvalidDataException($"main's {(i == 0 ? "text" : i == 1 ? "ro" : "data")} segment doesn't match its hash: not a clean copy");
        }
        return new Nso(b, seg, NormaliseBuildId(Convert.ToHexString(b, 0x40, 0x20)));
    }

    /// The build id of an uncompressed main (upper-case hex, trailing zero bytes left out).
    public static string BuildIdOf(byte[] main) => ReadNso(main, checkHashes: false).BuildId;

    /// Bakes the patches into a copy of a clean, uncompressed main. Refused, with the reason, when a patch is for
    /// another build of the game (its file name; a game update changes it), when two patches write the same bytes, or
    /// when a record falls outside the module. A record past the end of text but inside text's last memory page (the
    /// padding the console maps but the file doesn't store, e.g. a code cave) lengthens text up to it, never
    /// into ro; ro and data move back in the file unchanged, and the sizes and SHA-256s in the header are updated.
    /// The build id is kept.
    public static byte[] Bake(byte[] cleanMain, IReadOnlyList<CodePatch> patches)
    {
        var nso = ReadNso(cleanMain);
        foreach (var p in patches)
            if (p.BuildId != nso.BuildId)
                throw new InvalidOperationException($"{p.Name} is for game build {p.BuildId}, but this main is build {nso.BuildId} (a game update?): it was not applied");
        var all = patches.SelectMany(p => p.Records.Select(r => (Patch: p, Rec: r))).Where(x => x.Rec.Data.Length > 0).OrderBy(x => x.Rec.Address).ToList();
        for (int i = 1; i < all.Count; i++)
            if (all[i].Rec.Address < all[i - 1].Rec.End)
                throw new InvalidOperationException(all[i].Patch == all[i - 1].Patch
                    ? $"{all[i].Patch.Name} writes 0x{all[i].Rec.Address:X} twice"
                    : $"{all[i - 1].Patch.Name} and {all[i].Patch.Name} both write 0x{all[i].Rec.Address:X}: they can't be used together");

        var (tf, tm, ts) = nso.Text;
        uint pageEnd = (uint)Math.Min((tm + (uint)ts + 0xFFFu) & ~0xFFFu, nso.Ro.Mem);
        uint textEnd = tm + (uint)ts;
        foreach (var (p, r) in all)
        {
            bool inText = r.Address >= tm && r.End <= pageEnd;
            bool inRo = r.Address >= nso.Ro.Mem && r.End <= nso.Ro.Mem + (uint)nso.Ro.Size;
            bool inData = r.Address >= nso.Data.Mem && r.End <= nso.Data.Mem + (uint)nso.Data.Size;
            if (!inText && !inRo && !inData) throw new InvalidOperationException($"{p.Name} writes 0x{r.Address:X}–0x{r.End:X}, outside the module's code and data");
            if (inText && r.End > textEnd) textEnd = r.End;
        }
        int newText = (int)((textEnd - tm + 3) & ~3u);
        int delta = newText - ts;

        var text = new byte[newText];
        cleanMain.AsSpan(tf, ts).CopyTo(text);
        var ro = cleanMain.AsSpan(nso.Ro.File, nso.Ro.Size).ToArray();
        var data = cleanMain.AsSpan(nso.Data.File, nso.Data.Size).ToArray();
        foreach (var (_, r) in all)
        {
            var (seg, mem) = r.Address >= nso.Data.Mem ? (data, nso.Data.Mem) : r.Address >= nso.Ro.Mem ? (ro, nso.Ro.Mem) : (text, tm);
            r.Data.CopyTo(seg, (int)(r.Address - mem));
        }

        var outBytes = new byte[cleanMain.Length + delta];
        cleanMain.AsSpan(0, tf).CopyTo(outBytes);
        text.CopyTo(outBytes, tf);
        // anything the file holds between and after the segments stays where it was relative to them
        int at = tf + newText;
        void Copy(int from, int len) { cleanMain.AsSpan(from, len).CopyTo(outBytes.AsSpan(at)); at += len; }
        Copy(tf + ts, nso.Ro.File - (tf + ts));
        int roAt = at; ro.CopyTo(outBytes, at); at += ro.Length;
        Copy(nso.Ro.File + nso.Ro.Size, nso.Data.File - (nso.Ro.File + nso.Ro.Size));
        int dataAt = at; data.CopyTo(outBytes, at); at += data.Length;
        Copy(nso.Data.File + nso.Data.Size, cleanMain.Length - (nso.Data.File + nso.Data.Size));

        var h = outBytes.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x18..], (uint)newText);
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x20..], (uint)roAt);
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x30..], (uint)dataAt);
        BinaryPrimitives.WriteUInt32LittleEndian(h[0x60..], (uint)newText);   // the file size of text (uncompressed: its size)
        SHA256.HashData(text).CopyTo(h[0xA0..]);
        SHA256.HashData(ro).CopyTo(h[0xC0..]);
        SHA256.HashData(data).CopyTo(h[0xE0..]);
        return outBytes;
    }

    // ------------------------------------------------------------------ a build's state

    public enum State { Patched, Unpatched, Unknown }

    /// The game's main a recomp build was made from, as its builder kept it (&lt;build&gt;\.hookshot_exefs\main,
    /// .longshot_exefs\main); null when the build keeps none.
    public static string? ExefsOf(string build)
    {
        foreach (var r in RecompTargets.Known)
        {
            string dir = Path.Combine(build, "." + Path.GetFileNameWithoutExtension(r.Exe) + "_exefs");
            if (File.Exists(Path.Combine(dir, "main"))) return dir;
        }
        return null;
    }

    /// Whether a build holds the patches: every record's bytes are in the main it was made from (Patched), some are
    /// missing (Unpatched), or it can't be told: the build keeps no main, it can't be read, or it is another build of
    /// the game than the patches are for (Unknown, with the reason).
    public static State StateOf(string build, IReadOnlyList<CodePatch> patches, out string why)
    {
        why = "";
        if (patches.Count == 0) { why = "no code patches"; return State.Patched; }
        // Longshot 3.2 compiles the mods' patches into the game when it builds it and lists what it applied in
        // <build>\exefs_patches.txt (nx2/exefs_patches.py write_list); the main it keeps stays the game's clean one
        if (RecompTargets.IsLongshotAtLeast(build, "v3.2.0")) return StateOfLongshotList(build, patches, out why);
        if (ExefsOf(build) is not { } exefs) { why = $"{build} keeps no copy of the game's main it was built from"; return State.Unknown; }
        byte[] main;
        try { main = File.ReadAllBytes(Path.Combine(exefs, "main")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = e.Message; return State.Unknown; }
        return StateOf(main, patches, out why);
    }

    /// Longshot 3.2+: a patch is in the build when its exefs_patches.txt lists that file (by name) with the FNV-1a of
    /// the same bytes and a kind the build applied ("code", "data"; "empty": its bytes were already the game's). The
    /// list's lines: mod, file, hash, kind, note, tab-separated; no list: the build was made without code patches.
    static State StateOfLongshotList(string build, IReadOnlyList<CodePatch> patches, out string why)
    {
        why = "";
        string list = Path.Combine(build, "exefs_patches.txt");
        string[] lines;
        try
        {
            if (!File.Exists(list)) { why = $"{build} was built without any code patch (it has no exefs_patches.txt): rebuild it in the Longshot launcher with the mods in its mods folder"; return State.Unpatched; }
            lines = File.ReadAllLines(list);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = e.Message; return State.Unknown; }
        var rows = lines.Where(l => l.Length > 0 && !l.StartsWith('#')).Select(l => l.Split('\t')).Where(p => p.Length >= 4).ToList();
        foreach (var p in patches)
        {
            uint hash;
            try { hash = Fnv1a32(File.ReadAllBytes(p.Source)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { why = e.Message; return State.Unknown; }
            var mine = rows.Where(r => r[1].Equals(p.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            var row = mine.FirstOrDefault(r => r[2].Trim().Equals(hash.ToString("x8"), StringComparison.OrdinalIgnoreCase));
            if (row == null)
            {
                why = mine.Count == 0 ? $"{p.Name} isn't in the build (its exefs_patches.txt doesn't list it)" : $"the build has another version of {p.Name}";
                return State.Unpatched;
            }
            if (row[3].Trim() is not ("code" or "data" or "empty"))
            {
                string note = row.Length > 4 && row[4].Trim().Length > 0 ? ": " + row[4].Trim() : "";
                why = $"the Longshot build left out {p.Name} ({row[3].Trim()}{note})";
                return State.Unpatched;
            }
        }
        return State.Patched;
    }

    /// FNV-1a, 32 bits (what exefs_patches.txt lists for each file).
    internal static uint Fnv1a32(ReadOnlySpan<byte> data)
    {
        uint h = 0x811C9DC5;
        foreach (var b in data) h = (h ^ b) * 0x01000193;
        return h;
    }

    public static State StateOf(byte[] main, IReadOnlyList<CodePatch> patches, out string why)
    {
        why = "";
        Nso nso;
        try { nso = ReadNso(main, checkHashes: false); }
        catch (InvalidDataException e) { why = e.Message; return State.Unknown; }
        if (patches.FirstOrDefault(p => p.BuildId != nso.BuildId) is { } other) { why = $"{other.Name} is for game build {other.BuildId}, the build is {nso.BuildId}"; return State.Unknown; }
        foreach (var p in patches)
            foreach (var r in p.Records)
            {
                var seg = nso.Segments.FirstOrDefault(s => r.Address >= s.Mem && r.End <= s.Mem + (uint)s.Size);
                if (seg.Size == 0 || !main.AsSpan(seg.File + (int)(r.Address - seg.Mem), r.Data.Length).SequenceEqual(r.Data))
                {
                    why = $"{p.Name}'s code at 0x{r.Address:X} isn't in it";
                    return State.Unpatched;
                }
            }
        return State.Patched;
    }

    // ------------------------------------------------------------------ the library's patches

    /// The code patches of the mods switched on: their exefs\*.ips. Files that are no IPS (a whole replacement main or
    /// subsdk, like the freecam's) can't be baked: they come back in <paramref name="notBakeable"/> with the reason.
    public static List<CodePatch> FromMods(IEnumerable<LibraryMod> enabled, out List<string> notBakeable)
    {
        var res = new List<CodePatch>();
        notBakeable = [];
        foreach (var m in enabled)
        {
            string exefs = Path.Combine(m.Folder, "exefs");
            if (!Directory.Exists(exefs)) continue;
            foreach (var f in Directory.EnumerateFiles(exefs, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                if (f.EndsWith(".ips", StringComparison.OrdinalIgnoreCase))
                {
                    try { res.Add(ReadIps(f)); }
                    catch (InvalidDataException e) { notBakeable.Add($"{m.Name}: {e.Message}"); }
                }
                else notBakeable.Add($"{m.Name}: exefs/{Path.GetRelativePath(exefs, f).Replace('\\', '/')} replaces a whole module, which a recomp can't take (only IPS patches can be built in)");
            }
        }
        return res;
    }

    // ------------------------------------------------------------------ the rebuild

    /// A rebuild of <paramref name="Build"/> into <paramref name="Out"/> (a new folder beside it) with the patches baked
    /// into <paramref name="Exefs"/>. <paramref name="Python"/> + <paramref name="Arguments"/> run the build's own
    /// builder (tools\nx2\make_game.py) headless; <paramref name="Environment"/> is what its launcher sets.
    public sealed record Plan(string Recomp, string Build, string Out, string Exefs, string CleanMain, IReadOnlyList<CodePatch> Patches,
                              string Python, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, string> Environment, string Log, TimeSpan? Estimate)
    {
        /// The install check's line for it.
        public string Note => $"{Recomp} at {Build} doesn't have the code of {string.Join(", ", Patches.Select(p => p.Name).Distinct())} " +
                              $"(it was built or updated from the game's own code). Rebuild it with them into {Out}" +
                              (Estimate is { } e ? $" (about {Math.Max(1, (int)Math.Round(e.TotalMinutes))} min)" : "") + "; mods are then installed there.";

        /// The command line, for the log or for running it by hand.
        public string CommandLine => string.Join(' ', new[] { Python }.Concat(Arguments).Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
    }

    /// What <see cref="PlanFor"/> says when there is nothing to plan: why not (null when the build is already patched
    /// or no switched-on mod has a code patch).
    public sealed record NoPlan(string? Reason);

    /// The rebuild a recomp target needs so the switched-on mods' code patches work there: null (with
    /// <paramref name="noPlan"/>) when the build already has them, no mod has any, or it can't be planned (the reason).
    /// The patches are baked into a clean main: the target build's own when it is unpatched, else another build's of
    /// the same game build that holds none of them; never a patched copy.
    /// Longshot 4 builds the profile's mods' ExeFS patches into the game itself (once the player accepts them in the
    /// launcher), so a rebuild with baked patches is never needed there.
    public static bool BuildsPatchesItself(DeployTarget t) => RecompTargets.IsLongshotAtLeast(t, "v4.0.0");

    public static Plan? PlanFor(DeployTarget target, IEnumerable<LibraryMod> enabled, out NoPlan noPlan, IEnumerable<string>? otherBuilds = null)
    {
        noPlan = new NoPlan(null);
        if (BuildsPatchesItself(target)) return null;
        if (RecompTargets.RecompOf(target) is not { } recomp) { noPlan = new($"{target.Name} is not a recomp"); return null; }
        string build = RecompTargets.BuildOf(target);
        var patches = FromMods(enabled, out var notBakeable);
        if (patches.Count == 0) { noPlan = new(notBakeable.Count > 0 ? string.Join("; ", notBakeable) : null); return null; }
        var state = StateOf(build, patches, out var why);
        if (state == State.Patched) return null;
        if (recomp.Name is not ("Hookshot" or "Longshot")) { noPlan = new($"{recomp.Name} can't be rebuilt by the studio ({why})"); return null; }

        // a clean main: this build's when it lacks every patch, else one of the same game build beside it
        string? clean = null;
        foreach (var b in new[] { build }.Concat(otherBuilds ?? Siblings(build)))
            if (ExefsOf(b) is { } ex && IsClean(Path.Combine(ex, "main"), patches)) { clean = Path.Combine(ex, "main"); break; }
        if (clean == null) { noPlan = new($"no clean copy of the game's main of build {patches[0].BuildId} was found beside {build} ({why})"); return null; }

        var tools = ToolsFor(recomp, build);
        if (tools == null) { noPlan = new($"{recomp.Name}'s builder for {build} wasn't found"); return null; }
        string romfs = Path.Combine(build, "romfs");
        if (!Directory.Exists(romfs)) { noPlan = new($"{build} has no romfs folder to build from"); return null; }

        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(build)) + " code patches";
        string parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(build))!;
        string outDir = Path.Combine(parent, name);
        for (int i = 2; Directory.Exists(outDir); i++) outDir = Path.Combine(parent, $"{name} ({i})");
        string exefs = Path.Combine(ExefsRoot, $"{recomp.Name} {Path.GetFileName(outDir)}");
        string log = outDir + ".build.log";
        var args = new List<string> { "-I", tools.Value.MakeGame, "--romfs", romfs, "--exefs", exefs, "--out", outDir, "--work", tools.Value.Work, "--log", log };
        return new Plan(recomp.Name, build, outDir, exefs, clean, patches, tools.Value.Python, args, tools.Value.Env, log, tools.Value.Estimate);
    }

    /// Where the baked exefs folders are made: %LOCALAPPDATA%\OotModStudio\recomp-exefs. Inside a test run a folder
    /// in temp instead (GUARD-B1: a test's Prepare used to bake into the owner's real profile folder).
    internal static string ExefsRoot => Workspace.StudioConfig.RunningUnderTests
        ? Path.Combine(Workspace.AppPaths.Temp, "tests", "recomp-exefs")
        : Path.Combine(Workspace.AppPaths.Local, "recomp-exefs");

    static bool IsClean(string main, IReadOnlyList<CodePatch> patches)
    {
        try
        {
            var b = File.ReadAllBytes(main);
            ReadNso(b);   // a whole, readable main
            // none of the patches' bytes in it (a copy baked before holds them)
            return patches.All(p => StateOf(b, [p], out _) == State.Unpatched) && patches.All(p => p.BuildId == BuildIdOf(b));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { return false; }
    }

    static IEnumerable<string> Siblings(string build)
    {
        try { return Directory.EnumerateDirectories(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(build))!).Where(d => !d.Equals(build, StringComparison.OrdinalIgnoreCase)).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// The builder that made a build: its python, make_game.py, work folder, the environment its launcher sets and
    /// how long its last build took. Hookshot: the HookshotBuilder named in hookshot_version.txt (builder=),
    /// work %LOCALAPPDATA%\HookshotBuilder. Longshot: the launcher's toolchain of the build's version
    /// (%LOCALAPPDATA%\LongshotLauncher\toolchains\&lt;version&gt;), work as the launcher's settings say.
    internal static Func<RecompTargets.Recomp, string, (string Python, string MakeGame, string Work, IReadOnlyDictionary<string, string> Env, TimeSpan? Estimate)?>? ToolsForTests;

    static (string Python, string MakeGame, string Work, IReadOnlyDictionary<string, string> Env, TimeSpan? Estimate)? ToolsFor(RecompTargets.Recomp r, string build)
    {
        if (ToolsForTests != null) return ToolsForTests(r, build);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var version = VersionLines(Path.Combine(build, r.VersionFile ?? ""));
        var env = new Dictionary<string, string> { ["PYTHONIOENCODING"] = "utf-8" };
        bool dlss = Directory.Exists(Path.Combine(build, "ngx"));
        string tools, work;
        if (r.Name == "Hookshot")
        {
            if (!version.TryGetValue("builder", out var exe)) return null;
            tools = Path.Combine(Path.GetDirectoryName(exe)!, "tools");
            work = Path.Combine(local, "HookshotBuilder");
            env["HOOKSHOT_BUILDER_EXE"] = exe;
            if (dlss && Directory.Exists(Path.Combine(work, "ngx-sdk"))) env["HOOKSHOT_NGX_SDK"] = Path.Combine(work, "ngx-sdk");
        }
        else
        {
            if (!version.TryGetValue("version", out var v)) return null;
            string home = Path.Combine(local, "LongshotLauncher");
            tools = Path.Combine(home, "toolchains", v, "LongshotBuilder", "tools");
            work = Path.Combine(home, "work");
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(home, "settings.json")));
                if (doc.RootElement.TryGetProperty("work", out var w) && w.ValueKind == JsonValueKind.String) work = w.GetString()!;
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            if (version.TryGetValue("builder", out var exe)) env["LONGSHOT_BUILDER_EXE"] = exe;
            env["LONGSHOT_OBJ_STORE"] = Path.Combine(work, "obj-store");
            env["LONGSHOT_LIFT_STORE"] = Path.Combine(work, "lift-store");
            env["LONGSHOT_OBJ_STORE_GB"] = "4";
            env["LONGSHOT_LIFT_STORE_KEEP"] = "2";
            if (dlss && Directory.Exists(Path.Combine(home, "ngx-sdk"))) env["LONGSHOT_NGX_SDK"] = Path.Combine(home, "ngx-sdk");
        }
        string python = Path.Combine(tools, "python", "python.exe"), make = Path.Combine(tools, "nx2", "make_game.py");
        if (!File.Exists(python) || !File.Exists(make)) return null;
        return (python, make, work, env, LastBuild(Path.Combine(work, "build_times.json")));
    }

    static Dictionary<string, string> VersionLines(string file)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(file))
                foreach (var line in File.ReadLines(file))
                    if (line.IndexOf('=') is > 0 and var i) d[line[..i].Trim()] = line[(i + 1)..].Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return d;
    }

    /// The builder's last full build time (build_times.json), as the estimate for the next.
    static TimeSpan? LastBuild(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("builds", out var b) || b.ValueKind != JsonValueKind.Array) return null;
            double? last = null;
            foreach (var e in b.EnumerateArray())
                if (e.TryGetProperty("kind", out var k) && k.GetString() == "build" && e.TryGetProperty("total_seconds", out var s) && s.TryGetDouble(out var sec)) last = sec;
            return last is { } x ? TimeSpan.FromSeconds(x) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return null; }
    }

    /// The writers for the folders a rebuild writes: the exefs folder the patches are baked into, and the new build
    /// folder its builder makes (with the builder's log beside it). All are asked for before anything is written
    /// (<see cref="TargetWriter"/>, GUARD-B1): inside a test run a real folder is refused here.
    static (TargetWriter Exefs, TargetWriter Build) Writers(Plan plan)
    {
        var exefs = TargetWriter.For(plan.Exefs, $"{plan.Recomp}'s code patches");
        var build = TargetWriter.For(plan.Out, $"{plan.Recomp}'s rebuild");
        TargetGuard.Check(plan.Log, $"{plan.Recomp}'s build log");
        return (exefs, build);
    }

    /// Writes the plan's exefs folder: the clean main's own folder (main.npdm, rtld, sdk, subsdk*) with the patches
    /// baked into main. Throws (with the reason) when the patches can't be baked.
    public static void Prepare(Plan plan) => Prepare(plan, Writers(plan).Exefs);

    static void Prepare(Plan plan, TargetWriter exefs)
    {
        var baked = Bake(File.ReadAllBytes(plan.CleanMain), plan.Patches);
        exefs.CreateFolder();
        foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(plan.CleanMain)!))
            if (!Path.GetFileName(f).Equals("main", StringComparison.OrdinalIgnoreCase)) exefs.Copy(f, Path.Combine(plan.Exefs, Path.GetFileName(f)));
        exefs.WriteBytes(Path.Combine(plan.Exefs, "main"), baked);
        if (StateOf(baked, plan.Patches, out var why) != State.Patched) throw new InvalidOperationException("the baked main doesn't read back: " + why);
    }

    /// Progress of a build: the builder's stage (read, lift, compile, …), how far through it, the compile's
    /// modules done of all, and its own estimate of the time left.
    public sealed record Progress(string Stage, string StageText, double Fraction, int? Done, int? Total, TimeSpan? Left)
    {
        public override string ToString() =>
            (Done is { } d && Total is { } t && t > 0 ? $"{StageText}: {d} of {t} ({100.0 * d / t:0}%)" : $"{StageText}: {Fraction * 100:0}%") +
            (Left is { } l ? $", about {Math.Max(1, (int)Math.Ceiling(l.TotalMinutes))} min left" : "");
    }

    /// Reads one line of the builder's output into the progress so far (its "@@stage", "@@progress", "@@plan" and
    /// "@@eta" lines; others leave it as it was).
    public static Progress Read(Progress p, string line)
    {
        var parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return p;
        return parts[0] switch
        {
            "@@stage" => new Progress(parts[1], parts.Length > 2 ? parts[2] : parts[1], 0, null, null, null),
            "@@progress" when double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) => p with { Fraction = Math.Clamp(f, 0, 1) },
            "@@plan" when parts.Length > 2 && int.TryParse(parts[1], out var d) && int.TryParse(parts[2], out var t) => p with { Done = d, Total = t, Fraction = t > 0 ? (double)d / t : p.Fraction },
            "@@eta" when double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s) => p with { Left = TimeSpan.FromSeconds(s) },
            _ => p,
        };
    }

    /// Prepares the exefs and runs the builder headless, reporting its progress; returns its exit code (0: the new
    /// folder is built; <see cref="RecompTargets.Current"/> then picks it as the newest build of that version).
    /// Only ever called from the user's own action.
    public static async Task<int> Run(Plan plan, IProgress<Progress>? progress = null, CancellationToken cancel = default)
    {
        var (exefs, build) = Writers(plan);   // asked before the bake and before the builder starts
        Prepare(plan, exefs);
        var psi = new ProcessStartInfo(plan.Python) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in plan.Arguments) psi.ArgumentList.Add(a);
        foreach (var (k, v) in plan.Environment) psi.Environment[k] = v;
        using var proc = build.Start(psi) ?? throw new InvalidOperationException("the builder didn't start");
        var p = new Progress("start", "Starting", 0, null, null, null);
        var gate = new object();
        void OnLine(string? line)   // stdout and stderr arrive on their own threads
        {
            if (line == null) return;
            lock (gate)
            {
                var next = Read(p, line);
                if (next != p) { p = next; progress?.Report(p); }
            }
        }
        proc.OutputDataReceived += (_, e) => OnLine(e.Data);
        proc.ErrorDataReceived += (_, e) => OnLine(e.Data);
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        try { await proc.WaitForExitAsync(cancel); }
        catch (OperationCanceledException) { try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } throw; }
        return proc.ExitCode;
    }
}
