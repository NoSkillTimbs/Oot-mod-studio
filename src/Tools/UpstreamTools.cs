using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Tools;

public enum UpdateState { UpToDate, UpdateAvailable, NotInstalled, Unknown }

/// What a GitHub check found for one piece the studio builds on.
public sealed record ToolStatus(string Key, string Name, UpdateState State, string Local, string Remote, List<string> Details)
{
    public override string ToString() => $"{Name}: {State switch { UpdateState.UpToDate => "up to date", UpdateState.UpdateAvailable => "UPDATE AVAILABLE", UpdateState.NotInstalled => "not installed", _ => "unknown" }}" +
                                         $" (here: {Local}; GitHub: {Remote})";
}

/// Checks GitHub for newer versions of the two programs parts of the studio come from, and updates them in place
/// (with a backup next to each folder):
///  - Switch Toolbox (KillzXGaming/Switch-Toolbox, release "Final", asset Toolbox-Latest.zip): the editor process,
///    and the Syroot BFRES/BNTX libraries the studio compiles against (lib\syroot).
///  - RESTBL Calculator (BladesawStudios/RSTBTool, asset RestblCalculator-win-x64.zip): its Data folder (vanilla size
///    tables, checksums, zstd dictionaries; a new game version arrives here as a new &lt;ver&gt;.json.zs) and the
///    engine assemblies inside restbl.exe that the studio compiles against (lib\*.dll).
/// Library DLLs are only staged into the source lib folder: the studio has to be rebuilt to use them.
public sealed class UpstreamTools(string? toolboxExe, string? dataRoot, string? libFolder = null)
{
    public const string ToolboxRepo = "KillzXGaming/Switch-Toolbox";
    public const string ToolboxAsset = "Toolbox-Latest.zip";
    public const string RestblRepo = "BladesawStudios/RSTBTool";
    public const string RestblAsset = "RestblCalculator-win-x64.zip";
    const string RestblDataPrefix = "src/RestblCalculator.Core/Data/";
    /// The RESTBL engine's own source repositories (their commits show what changed since the copy here).
    public static readonly string[] RestblLibraries = ["BladesawStudios/RstbSharp", "BladesawStudios/ZsDicSharp", "BladesawStudios/SarcSharp", "BladesawStudios/Yaz0Sharp"];
    public static readonly string[] RestblDlls = ["RestblCalculator.Core.dll", "RstbSharp.dll", "SarcSharp.dll", "Yaz0Sharp.dll", "ZsDicSharp.dll"];
    public static readonly string[] SyrootDlls = ["Syroot.NintenTools.NSW.Bfres.dll", "Syroot.NintenTools.NSW.Bntx.dll", "Syroot.Maths.dll", "Syroot.BinaryData.dll", "tegra_swizzle_x64.dll"];
    /// Files of the user's Toolbox set-up that an update never replaces.
    static readonly string[] ToolboxKeep = ["config_paths.xml", "config.xml", "Recent.txt", "ExportSettings.json"];
    const string VersionFile = ".ootmodstudio-version.json";

    static readonly HttpClient Http = MakeClient();
    static HttpClient MakeClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("OotModStudio-Updater", "1.0"));
        h.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return h;
    }

    public string? ToolboxDir => string.IsNullOrEmpty(toolboxExe) ? null : Path.GetDirectoryName(Path.GetFullPath(toolboxExe));

    /// Where Install puts Switch Toolbox and the RESTBL Calculator when no copy is set yet (the studio's own folder
    /// under %LOCALAPPDATA%, never the mod library or an emulator folder).
    public static string DefaultToolboxDir => Path.Combine(AppPaths.Local, "Tools", "SwitchToolbox");
    public static string DefaultRestblDir => Path.Combine(AppPaths.Local, "Tools", "RestblCalculator-win-x64");
    /// The RESTBL Calculator folder (the Data folder's parent).
    public string? RestblDir => string.IsNullOrEmpty(dataRoot) ? null : Path.GetDirectoryName(Path.GetFullPath(dataRoot).TrimEnd('\\', '/'));
    public string? LibFolder { get; } = libFolder ?? FindLibFolder();

    /// The studio's source lib folder (beside OotModStudio.csproj), looked for above the running exe.
    public static string? FindLibFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; dir != null && i < 8; i++, dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "OotModStudio.csproj")) && Directory.Exists(Path.Combine(dir.FullName, "lib"))) return Path.Combine(dir.FullName, "lib");
        return null;
    }

    // ------------------------------------------------------------------ GitHub

    static async Task<JsonElement> Get(string api, CancellationToken ct)
    {
        using var r = await Http.GetAsync("https://api.github.com/" + api, ct);
        if ((int)r.StatusCode == 403 || (int)r.StatusCode == 429) throw new HttpRequestException("GitHub's limit for checks without an account was reached; try again in an hour.");
        r.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
        return doc.RootElement.Clone();
    }

    sealed record Release(string Tag, DateTimeOffset Published, string AssetUrl, DateTimeOffset AssetUpdated, long AssetSize);

    static async Task<Release> LatestRelease(string repo, string asset, CancellationToken ct)
    {
        var rel = await Get($"repos/{repo}/releases/latest", ct);
        foreach (var a in rel.GetProperty("assets").EnumerateArray())
            if (a.GetProperty("name").GetString() == asset)
                return new Release(rel.GetProperty("tag_name").GetString() ?? "?", rel.GetProperty("published_at").GetDateTimeOffset(),
                                   a.GetProperty("browser_download_url").GetString()!, a.GetProperty("updated_at").GetDateTimeOffset(), a.GetProperty("size").GetInt64());
        throw new InvalidDataException($"{repo}'s latest release has no {asset}");
    }

    /// Commit lines ("2026-11-12  message") on a repository's default branch after a time.
    static async Task<List<string>> CommitsSince(string repo, DateTimeOffset since, CancellationToken ct)
    {
        var list = new List<string>();
        var arr = await Get($"repos/{repo}/commits?per_page=30&since={since.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}", ct);
        foreach (var c in arr.EnumerateArray())
        {
            var commit = c.GetProperty("commit");
            var date = commit.GetProperty("committer").GetProperty("date").GetDateTimeOffset();
            list.Add($"{date:yyyy-MM-dd}  {commit.GetProperty("message").GetString()?.Split('\n')[0]}");
        }
        return list;
    }

    /// The SHA-1 git gives a file's contents (compared with the tree's blob ids to find changed data files).
    public static string GitBlobSha(string file)
    {
        using var sha = SHA1.Create();
        long len = new FileInfo(file).Length;
        var head = Encoding.ASCII.GetBytes($"blob {len}\0");
        sha.TransformBlock(head, 0, head.Length, null, 0);
        using var fs = File.OpenRead(file);
        var buf = new byte[1 << 16];
        int n;
        while ((n = fs.Read(buf, 0, buf.Length)) > 0) sha.TransformBlock(buf, 0, n, null, 0);
        sha.TransformFinalBlock([], 0, 0);
        return Convert.ToHexStringLower(sha.Hash!);
    }

    // ------------------------------------------------------------------ scan

    public async Task<List<ToolStatus>> ScanAsync(CancellationToken ct = default)
    {
        var all = new List<ToolStatus>();
        all.Add(await Safe("toolbox", "Switch Toolbox", () => ScanToolbox(ct)));
        all.Add(await Safe("restbl", "RESTBL Calculator", () => ScanRestbl(ct)));
        all.Add(await Safe("restbl-data", "RESTBL Calculator data (game versions, checksums)", () => ScanRestblData(ct)));
        return all;

        static async Task<ToolStatus> Safe(string key, string name, Func<Task<ToolStatus>> f)
        {
            try { return await f(); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException or IOException or JsonException or UnauthorizedAccessException)
            { return new ToolStatus(key, name, UpdateState.Unknown, "?", "?", ["Couldn't check: " + e.Message]); }
        }
    }

    /// Version.txt (written by Toolbox's own updater and by this one): "Final", the asset's upload time, "master".
    DateTimeOffset? ToolboxLocalStamp()
    {
        var f = ToolboxDir is { } d ? Path.Combine(d, "Version.txt") : null;
        if (f == null || !File.Exists(f)) return null;
        var lines = File.ReadAllLines(f);
        return lines.Length > 1 && DateTimeOffset.TryParse(lines[1], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t : null;
    }

    public async Task<ToolStatus> ScanToolbox(CancellationToken ct = default)
    {
        const string name = "Switch Toolbox";
        var rel = await LatestRelease(ToolboxRepo, ToolboxAsset, ct);
        string remote = $"{rel.Tag}, built {rel.AssetUpdated:yyyy-MM-dd HH:mm} UTC";
        if (ToolboxDir is not { } dir || !File.Exists(Path.Combine(dir, "Toolbox.exe")))
            return new ToolStatus("toolbox", name, UpdateState.NotInstalled, "not found", remote, ["Not set up here. The \"Install Switch Toolbox\" button downloads it, or pick your Toolbox.exe under Settings > Game files."]);
        var local = ToolboxLocalStamp() ?? new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(dir, "Toolbox.exe")));
        bool newer = rel.AssetUpdated > local.AddMinutes(1);
        var details = new List<string>();
        if (newer)
            foreach (var c in await CommitsSince(ToolboxRepo, local, ct)) details.Add(c);
        details.AddRange(SyrootDifferences(dir).Select(d => "studio lib: " + d));
        return new ToolStatus("toolbox", name, newer ? UpdateState.UpdateAvailable : UpdateState.UpToDate, $"built {local.UtcDateTime:yyyy-MM-dd HH:mm} UTC", remote, details);
    }

    /// The Syroot libraries the studio compiles against that differ from the ones in a Toolbox folder.
    public IEnumerable<string> SyrootDifferences(string toolboxDir)
    {
        if (LibFolder == null) yield break;
        foreach (var dll in SyrootDlls)
        {
            string a = Path.Combine(toolboxDir, dll), b = Path.Combine(LibFolder, "syroot", dll);
            if (File.Exists(a) && File.Exists(b) && !SameFile(a, b))
                yield return File.GetLastWriteTimeUtc(b) > File.GetLastWriteTimeUtc(a)
                    ? $"{dll}: the studio's copy is newer than Toolbox's (a custom build); kept"
                    : $"{dll}: Toolbox has a newer copy than the studio's";
        }
    }

    sealed class VersionInfo { public string Tag { get; set; } = ""; public DateTimeOffset AssetUpdated { get; set; } }

    VersionInfo? RestblLocalVersion()
    {
        if (RestblDir is not { } d) return null;
        var f = Path.Combine(d, VersionFile);
        if (File.Exists(f))
            try { return JsonSerializer.Deserialize<VersionInfo>(File.ReadAllText(f)); } catch (JsonException) { }
        return null;
    }

    public async Task<ToolStatus> ScanRestbl(CancellationToken ct = default)
    {
        const string name = "RESTBL Calculator";
        var rel = await LatestRelease(RestblRepo, RestblAsset, ct);
        string remote = $"{rel.Tag} ({rel.AssetUpdated:yyyy-MM-dd})";
        if (RestblDir is not { } dir || !File.Exists(Path.Combine(dir, "restbl.exe")))
            return new ToolStatus("restbl", name, UpdateState.NotInstalled, "not found", remote, ["Not set up here. The \"Install RESTBL Calculator\" button downloads it, or pick its Data folder under Settings > Game files."]);
        var details = new List<string>();
        var ver = RestblLocalVersion();
        var exeTime = new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(dir, "restbl.exe")));
        // a copy installed by hand has no version file: it counts as this release when restbl.exe is dated within a
        // day of the release (the zip keeps the build's local file times)
        bool same = ver != null ? ver.Tag == rel.Tag && ver.AssetUpdated >= rel.AssetUpdated.AddMinutes(-1)
                                : exeTime > rel.Published.AddDays(-1) && exeTime < rel.AssetUpdated.AddDays(1);
        bool newerByTime = ver == null && exeTime < rel.Published.AddDays(-1);
        string local = ver != null ? $"{ver.Tag} ({ver.AssetUpdated:yyyy-MM-dd})" : $"restbl.exe of {exeTime:yyyy-MM-dd}{(same ? $" (= {rel.Tag})" : "")}";
        var since = ver?.AssetUpdated ?? exeTime;
        foreach (var repo in RestblLibraries.Prepend(RestblRepo))
        {
            var commits = await CommitsSince(repo, since, ct);
            if (commits.Count > 0) details.Add($"{repo.Split('/')[1]}: {commits.Count} commit(s) since the copy here, latest: {commits[0]}");
        }
        if (LibFolder != null && File.Exists(Path.Combine(dir, "restbl.exe")))
            try
            {
                foreach (var dll in RestblDlls)
                    if (SingleFileBundle.Extract(Path.Combine(dir, "restbl.exe"), dll) is { } bytes && File.Exists(Path.Combine(LibFolder, dll))
                        && !bytes.AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(LibFolder, dll))))
                        details.Add($"studio lib: {dll} differs from the one in restbl.exe");
            }
            catch (InvalidDataException e) { details.Add("couldn't read restbl.exe's bundle: " + e.Message); }
        return new ToolStatus("restbl", name, same ? UpdateState.UpToDate : newerByTime || ver != null ? UpdateState.UpdateAvailable : UpdateState.Unknown, local, remote, details);
    }

    sealed record DataFile(string Rel, string Sha, long Size, string Change);

    async Task<(string Commit, List<DataFile> Changes)> RestblDataChanges(CancellationToken ct)
    {
        if (string.IsNullOrEmpty(dataRoot) || !Directory.Exists(dataRoot)) throw new IOException("the RESTBL Calculator data folder isn't set");
        var repo = await Get($"repos/{RestblRepo}", ct);
        string branch = repo.GetProperty("default_branch").GetString()!;
        var head = await Get($"repos/{RestblRepo}/commits/{branch}", ct);
        string commit = head.GetProperty("sha").GetString()!;
        var tree = await Get($"repos/{RestblRepo}/git/trees/{commit}?recursive=1", ct);
        var changes = new List<DataFile>();
        foreach (var e in tree.GetProperty("tree").EnumerateArray())
        {
            if (e.GetProperty("type").GetString() != "blob") continue;
            var path = e.GetProperty("path").GetString()!;
            if (!path.StartsWith(RestblDataPrefix, StringComparison.Ordinal)) continue;
            var rel = path[RestblDataPrefix.Length..];
            var local = Path.Combine(dataRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            string sha = e.GetProperty("sha").GetString()!;
            long size = e.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            if (!File.Exists(local)) changes.Add(new DataFile(rel, sha, size, "new"));
            else if (GitBlobSha(local) != sha) changes.Add(new DataFile(rel, sha, size, "changed"));
        }
        return (commit, changes);
    }

    public async Task<ToolStatus> ScanRestblData(CancellationToken ct = default)
    {
        const string name = "RESTBL Calculator data (game versions, checksums)";
        if (string.IsNullOrEmpty(dataRoot) || !Directory.Exists(dataRoot))
            return new ToolStatus("restbl-data", name, UpdateState.NotInstalled, "not set", "?", ["Comes with the RESTBL Calculator: install it with the \"Install RESTBL Calculator\" button, or pick its Data folder under Settings > Game files."]);
        var (commit, changes) = await RestblDataChanges(ct);
        var versions = Directory.Exists(Path.Combine(dataRoot, "oot")) ? Directory.EnumerateFiles(Path.Combine(dataRoot, "oot"), "*.json.zs").Select(f => Path.GetFileName(f).Split('.')[0]).ToList() : [];
        var details = changes.Select(c => $"{c.Change}: {c.Rel} ({c.Size / 1024:N0} KB)" +
                                          (c.Rel.StartsWith("oot/") && c.Rel.EndsWith(".json.zs") && c.Change == "new" ? "  ← a new Ocarina of Time version's RESTBL" : "")).ToList();
        return new ToolStatus("restbl-data", name, changes.Count > 0 ? UpdateState.UpdateAvailable : UpdateState.UpToDate,
                              $"OoT versions {string.Join(", ", versions)}", $"commit {commit[..8]}", details);
    }

    // ------------------------------------------------------------------ update

    static string Stamp => DateTime.Now.ToString("yyyyMMdd-HHmmss");

    static bool SameFile(string a, string b) => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    static async Task Download(string url, string to, long size, IProgress<string>? progress, CancellationToken ct)
    {
        using var r = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        r.EnsureSuccessStatusCode();
        await using var src = await r.Content.ReadAsStreamAsync(ct);
        await using var dst = File.Create(to);
        var buf = new byte[1 << 16];
        long got = 0, lastSaid = 0;
        int n;
        while ((n = await src.ReadAsync(buf, ct)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct);
            got += n;
            if (got - lastSaid > 8 << 20) { lastSaid = got; progress?.Report($"  downloaded {got / (1 << 20)} of {Math.Max(size, got) / (1 << 20)} MB"); }
        }
    }

    /// Unpacks a release zip into a temp folder; returns the folder that holds the given file (zips may have a top folder).
    static (string Root, string Folder) Unpack(string zip, string marker)
    {
        var stage = Path.Combine(Path.GetTempPath(), AppPaths.Profile + "-update-" + Guid.NewGuid().ToString("N")[..8]);
        ZipFile.ExtractToDirectory(zip, stage);
        var hit = Directory.EnumerateFiles(stage, marker, SearchOption.AllDirectories).OrderBy(f => f.Length).FirstOrDefault()
                  ?? throw new InvalidDataException($"the download has no {marker}");
        return (stage, Path.GetDirectoryName(hit)!);
    }

    static void CopyTree(string from, string to, Func<string, bool>? skip = null)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(from, f);
            if (skip?.Invoke(rel) == true) continue;
            var dest = Path.Combine(to, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest, true);
        }
    }

    static void EnsureNotRunning(string dir, string exeName)
    {
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exeName)))
        {
            string? path = null;
            try { path = p.MainModule?.FileName; } catch (System.ComponentModel.Win32Exception) { } catch (InvalidOperationException) { }
            if (path == null || path.StartsWith(dir, StringComparison.OrdinalIgnoreCase))
                throw new IOException($"{exeName} is running; close it first so its files can be replaced.");
        }
    }

    // An install folder, when given, wins over the configured one: Install is offered whenever the configured copy is
    // missing (a stale Toolbox.exe path, a Data folder copied without restbl.exe), and the caller then points the
    // settings at the install folder; writing over the old configured folder left the settings pointing at nothing.
    public string ToolboxInstallDir(string? installTo) => installTo ?? ToolboxDir ?? throw new IOException("Switch Toolbox isn't set in Settings");
    public string RestblInstallDir(string? installTo) => installTo ?? RestblDir ?? throw new IOException("The RESTBL Calculator data folder isn't set in Settings");

    /// Downloads the latest Switch Toolbox and puts it over the configured one (a full copy of the old folder is kept
    /// beside it; its settings files are kept). Given <paramref name="installTo"/> it installs there instead
    /// (it used to stop with "isn't set", the only way to get a first copy). Returns what was done.
    public async Task<List<string>> UpdateToolbox(IProgress<string>? progress = null, CancellationToken ct = default, string? installTo = null)
    {
        var said = new List<string>();
        void Say(string s) { said.Add(s); progress?.Report(s); }
        var dir = ToolboxInstallDir(installTo);
        EnsureNotRunning(dir, "Toolbox.exe");
        var rel = await LatestRelease(ToolboxRepo, ToolboxAsset, ct);
        var zip = Path.Combine(Path.GetTempPath(), $"{AppPaths.Profile}-{ToolboxAsset}");
        Say($"Downloading {ToolboxAsset} ({rel.AssetSize / (1 << 20)} MB, built {rel.AssetUpdated:yyyy-MM-dd HH:mm} UTC)…");
        await Download(rel.AssetUrl, zip, rel.AssetSize, progress, ct);
        var (stageRoot, stage) = await Task.Run(() => Unpack(zip, "Toolbox.exe"), ct);
        if (Directory.Exists(dir))
        {
            var backup = dir.TrimEnd('\\') + ".backup-" + Stamp;
            Say($"Keeping the old copy in {backup}");
            await Task.Run(() => CopyTree(dir, backup), ct);
        }
        Directory.CreateDirectory(dir);
        await Task.Run(() => CopyTree(stage, dir, rel => ToolboxKeep.Contains(rel, StringComparer.OrdinalIgnoreCase) && File.Exists(Path.Combine(dir, rel))), ct);
        File.WriteAllLines(Path.Combine(dir, "Version.txt"), [rel.Tag, rel.AssetUpdated.ToString("M/d/yyyy h:mm:ss tt zzz", System.Globalization.CultureInfo.InvariantCulture), "master"]);
        Say($"Switch Toolbox updated to the {rel.AssetUpdated:yyyy-MM-dd} build (kept: {string.Join(", ", ToolboxKeep)}).");
        var diffs = SyrootDifferences(dir).ToList();
        if (diffs.Count > 0) Say("The studio's own copies of Toolbox's libraries differ: " + string.Join("; ", diffs) + ". \"Update studio libraries\" stages them (rebuild needed).");
        TryDelete(zip); TryDeleteDir(stageRoot);
        return said;
    }

    /// Downloads the latest RESTBL Calculator release and puts it over the configured one (old copy kept beside it),
    /// or given <paramref name="installTo"/> installs it there instead.
    public async Task<List<string>> UpdateRestbl(IProgress<string>? progress = null, CancellationToken ct = default, string? installTo = null)
    {
        var said = new List<string>();
        void Say(string s) { said.Add(s); progress?.Report(s); }
        var dir = RestblInstallDir(installTo);
        EnsureNotRunning(dir, "RestblCalculator.exe"); EnsureNotRunning(dir, "restbl.exe");
        var rel = await LatestRelease(RestblRepo, RestblAsset, ct);
        var zip = Path.Combine(Path.GetTempPath(), $"{AppPaths.Profile}-{RestblAsset}");
        Say($"Downloading {RestblAsset} {rel.Tag} ({rel.AssetSize / (1 << 20)} MB)…");
        await Download(rel.AssetUrl, zip, rel.AssetSize, progress, ct);
        var (stageRoot, stage) = await Task.Run(() => Unpack(zip, "restbl.exe"), ct);
        if (Directory.Exists(dir))
        {
            var backup = dir.TrimEnd('\\') + ".backup-" + Stamp;
            Say($"Keeping the old copy in {backup}");
            await Task.Run(() => CopyTree(dir, backup), ct);
        }
        await Task.Run(() => CopyTree(stage, dir), ct);
        File.WriteAllText(Path.Combine(dir, VersionFile), JsonSerializer.Serialize(new VersionInfo { Tag = rel.Tag, AssetUpdated = rel.AssetUpdated }));
        Say($"RESTBL Calculator updated to {rel.Tag}.");
        TryDelete(zip); TryDeleteDir(stageRoot);
        return said;
    }

    /// Fetches the Data files that are new or changed on GitHub (ahead of a release: a new game version's table
    /// lands there first). Changed files are backed up beside the Data folder. Returns what was done.
    public async Task<List<string>> UpdateRestblData(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var said = new List<string>();
        void Say(string s) { said.Add(s); progress?.Report(s); }
        var (commit, changes) = await RestblDataChanges(ct);
        if (changes.Count == 0) { Say("The RESTBL data is the same as on GitHub."); return said; }
        string backup = dataRoot!.TrimEnd('\\', '/') + ".backup-" + Stamp;
        foreach (var c in changes)
        {
            var local = Path.Combine(dataRoot!, c.Rel.Replace('/', Path.DirectorySeparatorChar));
            var tmp = local + ".download";
            Say($"{c.Change}: {c.Rel}");
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            await Download($"https://raw.githubusercontent.com/{RestblRepo}/{commit}/{RestblDataPrefix}{c.Rel}", tmp, c.Size, progress, ct);
            if (GitBlobSha(tmp) != c.Sha) { TryDelete(tmp); throw new InvalidDataException($"{c.Rel} came down damaged (checksum differs); nothing more was changed"); }
            if (File.Exists(local))
            {
                var b = Path.Combine(backup, c.Rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                File.Copy(local, b, true);
            }
            File.Move(tmp, local, true);
        }
        Say($"{changes.Count} data file(s) updated to commit {commit[..8]}" + (Directory.Exists(backup) ? $"; old copies in {backup}" : "") + ".");
        return said;
    }

    /// Copies the libraries the studio compiles against from the installed tools into the source lib folder (old copies
    /// kept in lib\.backup-&lt;time&gt;). The studio must be rebuilt to use them. Returns what was done.
    public List<string> UpdateStudioLibraries()
    {
        var said = new List<string>();
        if (LibFolder == null) { said.Add("The studio's source folder (with lib\\) wasn't found next to this exe; nothing to update."); return said; }
        string backup = Path.Combine(LibFolder, ".backup-" + Stamp);
        // a library the studio holds a newer build of (its Syroot BFRES library is a custom OoT build) is never replaced
        // by an older one from a tool
        void Put(string dest, byte[] bytes, DateTime sourceTime)
        {
            if (File.Exists(dest) && File.ReadAllBytes(dest).AsSpan().SequenceEqual(bytes)) return;
            if (File.Exists(dest) && File.GetLastWriteTimeUtc(dest) > sourceTime)
            {
                said.Add($"kept {Path.GetRelativePath(LibFolder!, dest)}: the studio's copy is newer than the tool's");
                return;
            }
            if (File.Exists(dest))
            {
                var b = Path.Combine(backup, Path.GetRelativePath(LibFolder!, dest));
                Directory.CreateDirectory(Path.GetDirectoryName(b)!);
                File.Copy(dest, b, true);
            }
            File.WriteAllBytes(dest, bytes);
            said.Add("updated " + Path.GetRelativePath(LibFolder!, dest));
        }
        if (ToolboxDir is { } tb)
            foreach (var dll in SyrootDlls)
                if (File.Exists(Path.Combine(tb, dll))) Put(Path.Combine(LibFolder, "syroot", dll), File.ReadAllBytes(Path.Combine(tb, dll)), File.GetLastWriteTimeUtc(Path.Combine(tb, dll)));
        if (RestblDir is { } rd && File.Exists(Path.Combine(rd, "restbl.exe")))
            foreach (var dll in RestblDlls)
                if (SingleFileBundle.Extract(Path.Combine(rd, "restbl.exe"), dll) is { } bytes) Put(Path.Combine(LibFolder, dll), bytes, File.GetLastWriteTimeUtc(Path.Combine(rd, "restbl.exe")));
        said.Add(!said.Any(s => s.StartsWith("updated")) ? "No library was replaced: the studio's copies match the installed tools or are newer." : $"Rebuild the studio to use them (old copies in {backup}).");
        return said;
    }

    static void TryDelete(string f) { try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    static void TryDeleteDir(string d) { try { if (d.Contains(AppPaths.Profile + "-update-")) Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
}
