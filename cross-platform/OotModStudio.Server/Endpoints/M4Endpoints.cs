using OotModStudio.Catalog;
using OotModStudio.Games;
using OotModStudio.Import.Swap;
using OotModStudio.Models;
using OotModStudio.Mods;
using OotModStudio.Nup;
using OotModStudio.Restbl;
using OotModStudio.Server.Services;
using OotModStudio.Workspace;
using RestblCalculator.Core;

namespace OotModStudio.Server.Endpoints;

public static class M4Endpoints
{
    public sealed record NupExtractReq(string? Mode, int? Package, string? Subtree, int? FileIndex, string? Destination);
    public sealed record NupVerifyReq(bool? Deep);

    public sealed record ModAddReq(string[]? RomfsPaths, string? SourceFile, string? Mod, bool? Overwrite);
    public sealed record ModRecompressReq(string? Mod);
    public sealed record ModCheckReq(string? Mod, string? Path);

    public sealed record ExportPlayableReq(
        string? Mod,
        string? Actor,
        string? PlayerKind,
        string? Name,
        string? Author,
        string? ModVersion,
        string? Description,
        string? Layout,
        string? Destination,
        int? GameVersion,
        bool? IncludeCharacterSwaps,
        bool? IncludeOtherFiles,
        bool? Verify);

    public sealed record ExportZipReq(string Mod, string? Destination);
    public sealed record GameModeSetReq(string Mode);

    public static void MapM4(WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        // ==================================================================
        // 1. NUP EXPLORER
        // ==================================================================

        api.MapGet("/nup/info", (StudioHost host) =>
        {
            var r = host.GetNupReader();
            if (r == null)
            {
                return Results.Ok(new
                {
                    available = false,
                    path = host.Config.GameNup,
                    fileSize = 0UL,
                    fileSizeText = "0 B",
                    packageCount = 0,
                    totalFiles = 0,
                    packages = Array.Empty<object>(),
                });
            }

            var descs = NupService.Describe(r);
            return Results.Ok(new
            {
                available = true,
                path = r.FilePath,
                fileSize = r.Super.FileSize,
                fileSizeText = NupService.FormatBytes(r.Super.FileSize),
                packageCount = r.Packages.Count,
                totalFiles = r.Files.Count,
                packages = descs.Select(d => new
                {
                    index = d.Package.Index,
                    titleId = d.Package.TitleIdHex,
                    kind = (int)d.Package.Kind,
                    kindName = d.Package.KindName,
                    version = d.Package.VersionStr,
                    hasRomFs = d.Package.HasRomFs,
                    hasExeFs = d.Package.HasExeFs,
                    title = d.Title,
                    publisher = d.Publisher,
                    displayVersion = d.DisplayVersion,
                    buildId = d.BuildId,
                    fileCount = d.FileCount,
                    uncompressedBytes = d.UncompressedBytes,
                    storedBytes = d.StoredBytes,
                    uncompressedText = NupService.FormatBytes(d.UncompressedBytes),
                    storedText = NupService.FormatBytes(d.StoredBytes),
                }).ToList(),
            });
        });

        api.MapGet("/nup/ls", (int? package, string? dir, StudioHost host) =>
        {
            var r = host.GetNupReader()
                ?? throw new InvalidOperationException("No .nup game dump is configured in Settings.");

            int pkgIdx = package ?? 0;
            if (pkgIdx < 0 || pkgIdx >= r.Packages.Count)
                return Results.BadRequest(new { error = $"Invalid package index {pkgIdx} (0..{r.Packages.Count - 1})." });

            var pkg = r.Packages[pkgIdx];
            string cleanDir = NormalizeRel(dir);
            uint targetDir = pkg.RootDir;
            if (cleanDir.Length > 0)
            {
                var resolved = r.ResolveDir(pkg.RootDir, cleanDir);
                if (resolved == null)
                    return Results.NotFound(new { error = $"Directory '{cleanDir}' not found in package {pkgIdx}." });
                targetDir = resolved.Value;
            }

            string? parent = null;
            if (cleanDir.Length > 0)
            {
                int slash = cleanDir.LastIndexOf('/');
                parent = slash > 0 ? cleanDir[..slash] : "";
            }

            var entries = r.GetChildren(targetDir)
                .OrderByDescending(c => c.IsDir)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c =>
                {
                    string relPath = cleanDir.Length == 0 ? c.Name : $"{cleanDir}/{c.Name}";
                    if (c.IsDir)
                    {
                        return (object)new
                        {
                            name = c.Name,
                            path = relPath,
                            isDir = true,
                            index = c.Index,
                            size = (ulong?)null,
                            sizeText = (string?)null,
                            extentSize = (ulong?)null,
                            codec = (string?)null,
                        };
                    }
                    var f = r.Files[c.Index];
                    return (object)new
                    {
                        name = c.Name,
                        path = relPath,
                        isDir = false,
                        index = c.Index,
                        size = (ulong?)f.Size,
                        sizeText = NupService.FormatBytes(f.Size),
                        extentSize = (ulong?)f.ExtentSize,
                        codec = f.CodecName,
                    };
                })
                .ToList();

            return Results.Ok(new
            {
                package = pkgIdx,
                dir = cleanDir,
                parent,
                entries,
            });
        });

        api.MapGet("/nup/search", (string? q, int? limit, StudioHost host) =>
        {
            var r = host.GetNupReader()
                ?? throw new InvalidOperationException("No .nup game dump is configured in Settings.");

            string query = (q ?? "").Trim();
            int cap = Math.Clamp(limit ?? 200, 1, 1000);
            if (query.Length == 0)
            {
                return Results.Ok(new
                {
                    query,
                    total = 0,
                    truncated = false,
                    results = Array.Empty<object>(),
                });
            }

            // Ask for cap + 1 to accurately report truncation
            var hits = NupService.Search(r, query, cap + 1);
            bool truncated = hits.Count > cap;
            var take = truncated ? hits.Take(cap) : hits;

            var results = take.Select(h =>
            {
                var f = r.Files[h.FileIndex];
                return new
                {
                    fileIndex = h.FileIndex,
                    path = h.Path,
                    name = f.Name,
                    size = f.Size,
                    sizeText = NupService.FormatBytes(f.Size),
                };
            }).ToList();

            return Results.Ok(new
            {
                query,
                total = results.Count,
                truncated,
                results,
            });
        });

        api.MapPost("/nup/extract", (NupExtractReq req, StudioHost host, JobManager jobs) =>
        {
            var r = host.GetNupReader()
                ?? throw new InvalidOperationException("No .nup game dump is configured in Settings.");

            string nupPath = r.FilePath;
            string mode = string.IsNullOrWhiteSpace(req.Mode) ? "subtree" : req.Mode.Trim().ToLowerInvariant();
            if (mode is not ("subtree" or "package" or "all" or "single"))
                return Results.BadRequest(new { error = "mode must be 'single', 'subtree', 'package', or 'all'." });

            if (mode == "single" && (req.FileIndex == null || req.FileIndex < 0 || req.FileIndex >= r.Files.Count))
                return Results.BadRequest(new { error = "A valid fileIndex is required for mode='single'." });

            string dest = string.IsNullOrWhiteSpace(req.Destination)
                ? Path.Combine(Path.GetDirectoryName(nupPath) ?? host.Studio.Library.Root, Path.GetFileNameWithoutExtension(nupPath) + "_extracted")
                : Path.GetFullPath(req.Destination);

            int pkgIdx = req.Package ?? 0;
            string? subtree = req.Subtree;
            int? fileIndex = req.FileIndex;

            var job = jobs.Start("nup.extract", $"Extract .nup ({mode})", (progress, ct) => Task.Run<object?>(() =>
            {
                using var reader = new NupReader(nupPath);
                if (mode == "single")
                {
                    int idx = fileIndex!.Value;
                    var f = reader.Files[idx];
                    string outFile = Directory.Exists(dest) || !Path.HasExtension(dest)
                        ? Path.Combine(dest, f.Name)
                        : dest;
                    progress(0.2, $"Extracting {f.Name}...");
                    NupService.ExtractSingle(reader, idx, outFile);
                    progress(1.0, $"Extracted {f.Name}");
                    return new
                    {
                        destination = outFile,
                        mode,
                        extractedCount = 1,
                    };
                }

                int extractedCount = 0;
                var prog = new Progress<NupProgress>(p =>
                {
                    extractedCount = p.Done;
                    double frac = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 0;
                    progress(frac, $"Extracting {p.Done}/{p.Total}: {p.Current}");
                });

                string outDir = NupService.Extract(reader, dest, mode, pkgIdx, subtree, prog, ct);
                return new
                {
                    destination = outDir,
                    mode,
                    extractedCount,
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        api.MapPost("/nup/verify", (NupVerifyReq? req, StudioHost host, JobManager jobs) =>
        {
            var r = host.GetNupReader()
                ?? throw new InvalidOperationException("No .nup game dump is configured in Settings.");

            string nupPath = r.FilePath;
            bool deep = req?.Deep ?? false;

            var job = jobs.Start("nup.verify", deep ? "Deep SHA-256 verify .nup" : "Verify .nup TOC", (progress, ct) => Task.Run<object?>(() =>
            {
                progress(0.05, "Checking .nup superblock & TOC SHA-256...");
                using var reader = new NupReader(nupPath);
                var prog = new Progress<NupProgress>(p =>
                {
                    double frac = p.Total > 0 ? Math.Clamp((double)p.Done / p.Total, 0, 1) : 1;
                    progress(frac, $"Hashing {p.Done}/{p.Total}: {p.Current}");
                });
                var problems = NupService.Verify(reader, deep, prog, ct);
                progress(1.0, problems.Count == 0 ? "All integrity checks passed." : $"{problems.Count} problem(s) found.");
                return new
                {
                    ok = problems.Count == 0,
                    deep,
                    fileCount = reader.Files.Count,
                    problemCount = problems.Count,
                    problems = problems.Take(200).ToList(),
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        // ==================================================================
        // 2. FILES / MODELS / WORKSHOP
        // ==================================================================

        api.MapGet("/files/models", (string? q, string? group, string? kind, string? mod, int? limit, StudioHost host) =>
        {
            var entries = LoadModelEntries(host);
            if (entries.Count == 0 && host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Set a game dump (.nup or romfs) in Settings to browse models." });

            string? modRoot = ResolveModRootOrNull(host, mod);
            var modWs = modRoot != null ? new ModWorkspace(modRoot) : null;
            GameData? game = host.Studio.HasGame ? host.Studio.Game : null;
            int ver = game != null ? host.Studio.Version : 0;

            IEnumerable<ModelEntry> query = entries;

            if (!string.IsNullOrWhiteSpace(group) && !group.Equals("All", StringComparison.OrdinalIgnoreCase)
                && Enum.TryParse<ModelGroup>(group, true, out var grpFilter))
            {
                query = query.Where(e => e.Group == grpFilter);
            }

            if (!string.IsNullOrWhiteSpace(kind) && !kind.Equals("All", StringComparison.OrdinalIgnoreCase)
                && Enum.TryParse<ModelKind>(kind, true, out var kindFilter))
            {
                query = query.Where(e => e.Kind == kindFilter);
            }

            if (!string.IsNullOrWhiteSpace(q))
            {
                string term = q.Trim();
                query = query.Where(e =>
                    e.RomfsPath.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || e.Actor.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || FriendlyNames.For(e.Actor).Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            var matched = query.ToList();
            int cap = Math.Clamp(limit ?? 200, 1, 1000);

            var models = matched.Take(cap).Select(e =>
            {
                bool inMod = modWs != null && File.Exists(modWs.PathFor(e.RomfsPath));
                uint? restbl = game?.VanillaSize(e.RomfsPath, ver);
                return new
                {
                    romfsPath = e.RomfsPath,
                    fileName = e.FileName,
                    actor = e.Actor,
                    part = e.Part,
                    friendlyName = FriendlyNames.For(e.Actor),
                    group = e.Group.ToString(),
                    kind = e.Kind.ToString(),
                    codec = e.Codec,
                    storedSize = e.StoredSize,
                    storedSizeText = NupService.FormatBytes((ulong)Math.Max(0, e.StoredSize)),
                    inMod,
                    vanillaRestbl = restbl,
                };
            }).ToList();

            return Results.Ok(new
            {
                total = matched.Count,
                groups = Enum.GetNames<ModelGroup>(),
                kinds = Enum.GetNames<ModelKind>(),
                models,
            });
        });

        api.MapPost("/files/mod-add", (ModAddReq req, StudioHost host, EventBus bus) =>
        {
            var modTarget = ResolveModTarget(host, req.Mod);
            var ws = new ModWorkspace(modTarget.Root);
            var added = new List<string>();
            var notes = new List<string>();

            using (var writing = ModWrites.Open(host.Studio, modTarget, "adding files to the working mod"))
            {
                if (!string.IsNullOrWhiteSpace(req.SourceFile))
                {
                    if (!File.Exists(req.SourceFile))
                        return Results.NotFound(new { error = $"File not found: {req.SourceFile}" });
                    string dest = ws.Install(req.SourceFile, host.Studio.HasGame ? host.Studio.Game : null, host.Studio.Vanilla, notes);
                    added.Add(Path.GetRelativePath(ws.Romfs, dest).Replace('\\', '/'));
                }

                if (req.RomfsPaths is { Length: > 0 })
                {
                    var van = host.Studio.Vanilla ?? throw new InvalidOperationException("Game dump is required to copy vanilla files.");
                    bool overwrite = req.Overwrite ?? false;
                    ws.EnsureLayout();
                    foreach (var rawPath in req.RomfsPaths)
                    {
                        string rel = NormalizeRel(rawPath);
                        if (rel.Length == 0) continue;
                        byte[]? bytes = van.Read(rel);
                        if (bytes == null)
                        {
                            notes.Add($"Skipped '{rel}': not found in game dump.");
                            continue;
                        }
                        string dest = ws.PathFor(rel);
                        if (File.Exists(dest) && !overwrite)
                        {
                            notes.Add($"Already in mod: {rel}");
                            continue;
                        }
                        if (File.Exists(dest)) Backups.Save(dest);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.WriteAllBytes(dest, bytes);
                        added.Add(rel);
                    }
                }

                writing.Commit();
            }

            if (added.Count > 0)
            {
                bus.Publish("mods.changed", new { reason = "files_added", mod = modTarget.Name, count = added.Count });
                host.PublishInstallState();
            }

            return Results.Ok(new
            {
                mod = modTarget.Name,
                added,
                notes,
            });
        });

        api.MapPost("/files/mod-recompress", (ModRecompressReq? req, StudioHost host, EventBus bus) =>
        {
            if (!host.Studio.HasGame)
                return Results.Conflict(new { error = "Game dump (ZsDic) is required to recompress files with the game dictionary." });

            var modTarget = ResolveModTarget(host, req?.Mod);
            var ws = new ModWorkspace(modTarget.Root);
            List<(string File, long Before, long After)> repacked;

            using (var writing = ModWrites.Open(host.Studio, modTarget, "recompressing mod files"))
            {
                repacked = ws.RecompressWithGameDictionary(host.Studio.Game);
                writing.Commit();
            }

            if (repacked.Count > 0)
            {
                bus.Publish("mods.changed", new { reason = "mod_recompressed", mod = modTarget.Name, count = repacked.Count });
                host.PublishInstallState();
            }

            return Results.Ok(new
            {
                mod = modTarget.Name,
                count = repacked.Count,
                files = repacked.Select(r => new
                {
                    file = r.File,
                    before = r.Before,
                    after = r.After,
                    saved = r.Before - r.After,
                }).ToList(),
            });
        });

        api.MapGet("/files/mod-status", (string? mod, StudioHost host) =>
        {
            string? modRoot = ResolveModRootOrNull(host, mod);
            if (string.IsNullOrWhiteSpace(modRoot) || !Directory.Exists(modRoot))
            {
                return Results.Ok(new
                {
                    hasMod = false,
                    mod = (string?)null,
                    folder = (string?)null,
                    romfsPath = (string?)null,
                    fileCount = 0,
                    exefsCount = 0,
                    totalBytes = 0L,
                    totalBytesText = "0 B",
                    nonDictZsCount = 0,
                    restbl = (object?)null,
                    files = Array.Empty<object>(),
                });
            }

            var ws = new ModWorkspace(modRoot);
            var libMod = host.Studio.Library.Mods.FirstOrDefault(m => PathsEqual.Same(m.Folder, ws.Root));
            string modName = libMod?.Name ?? Path.GetFileName(ws.Root);

            var fileRows = new List<object>();
            long totalBytes = 0;
            int nonDictZsCount = 0;

            if (Directory.Exists(ws.Romfs))
            {
                foreach (var full in Directory.EnumerateFiles(ws.Romfs, "*", SearchOption.AllDirectories)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    string rel = Path.GetRelativePath(ws.Romfs, full).Replace('\\', '/');
                    if (rel.StartsWith(Backups.FolderName, StringComparison.OrdinalIgnoreCase)) continue;
                    var fi = new FileInfo(full);
                    totalBytes += fi.Length;
                    bool isZs = rel.EndsWith(".zs", StringComparison.OrdinalIgnoreCase);
                    uint dictId = 0;
                    bool needsRecompress = false;
                    if (isZs && fi.Length >= 8)
                    {
                        try
                        {
                            using var fs = File.OpenRead(full);
                            byte[] hdr = new byte[Math.Min(16, (int)fi.Length)];
                            fs.ReadExactly(hdr);
                            if (GameData.IsZstd(hdr))
                            {
                                dictId = GameData.FrameDictionaryId(hdr);
                                if (dictId == 0 && !GameData.StoredWithoutDictionary(rel)
                                    && !rel.StartsWith("System/Resource/", StringComparison.OrdinalIgnoreCase)
                                    && !rel.Equals("Pack/ZsDic.pack.zs", StringComparison.OrdinalIgnoreCase))
                                {
                                    needsRecompress = true;
                                    nonDictZsCount++;
                                }
                            }
                        }
                        catch { }
                    }

                    fileRows.Add(new
                    {
                        romfsPath = rel,
                        size = fi.Length,
                        sizeText = NupService.FormatBytes((ulong)Math.Max(0, fi.Length)),
                        isZs,
                        dictionaryId = dictId,
                        needsRecompress,
                        kind = Describe.Path(rel),
                    });
                }
            }

            string exefsDir = Path.Combine(ws.Root, "exefs");
            int exefsCount = Directory.Exists(exefsDir)
                ? Directory.EnumerateFiles(exefsDir, "*", SearchOption.AllDirectories).Count()
                : 0;

            object? restblSummary = null;
            if (host.Studio.HasGame && Directory.Exists(ws.Romfs))
            {
                try
                {
                    RestblResult r = ws.BuildRestbl(host.Studio.Game, host.Config.Version, write: false);
                    restblSummary = new
                    {
                        version = r.Version,
                        versionName = GameData.VersionName(r.Version),
                        files = r.Files,
                        modified = r.Modified,
                        added = r.Entries.Count(e => e.Added),
                        grown = r.Entries.Count(e => e.Grown),
                        removed = r.Entries.Count(e => e.Removed),
                        changed = r.Changed,
                        summary = Studio.Describe(r),
                    };
                }
                catch { }
            }

            return Results.Ok(new
            {
                hasMod = true,
                mod = modName,
                folder = ws.Root,
                romfsPath = ws.Romfs,
                fileCount = fileRows.Count,
                exefsCount,
                totalBytes,
                totalBytesText = NupService.FormatBytes((ulong)Math.Max(0, totalBytes)),
                nonDictZsCount,
                restbl = restblSummary,
                files = fileRows,
            });
        });

        // ==================================================================
        // 3. MOD CHECK & EXPORT
        // ==================================================================

        api.MapPost("/mods/check", (ModCheckReq? req, StudioHost host) =>
        {
            if (!string.IsNullOrWhiteSpace(req?.Path))
            {
                using var pkg = ModInspector.Open(req.Path);
                var allFindings = new List<ModFinding>(pkg.Findings);
                int files = 0, exefs = 0;
                foreach (var v in pkg.Variants)
                {
                    files += v.Files.Count;
                    exefs += v.ExefsFiles.Count;
                    allFindings.AddRange(ModInspector.Check(host.Studio, v));
                }
                return Results.Ok(FormatCheckResult(pkg.SuggestedName, pkg.Root, files, exefs, allFindings));
            }

            string? modRoot = ResolveModRootOrNull(host, req?.Mod);
            if (string.IsNullOrWhiteSpace(modRoot) || !Directory.Exists(modRoot))
                return Results.BadRequest(new { error = "Specify a mod name (or pick a working mod / path) to check." });

            var ws = new ModWorkspace(modRoot);
            var libMod = host.Studio.Library.Mods.FirstOrDefault(m => PathsEqual.Same(m.Folder, ws.Root));
            string modName = libMod?.Name ?? Path.GetFileName(ws.Root);

            var variant = new ModVariant
            {
                Name = modName,
                RomfsDir = Directory.Exists(ws.Romfs) ? ws.Romfs : "",
            };
            if (Directory.Exists(ws.Romfs))
            {
                foreach (var f in Directory.EnumerateFiles(ws.Romfs, "*", SearchOption.AllDirectories))
                {
                    string rel = Path.GetRelativePath(ws.Romfs, f).Replace('\\', '/');
                    if (rel.StartsWith(Backups.FolderName, StringComparison.OrdinalIgnoreCase)) continue;
                    variant.Files.Add(rel);
                }
            }
            string exDir = Path.Combine(ws.Root, "exefs");
            if (Directory.Exists(exDir))
            {
                variant.ExefsDir = exDir;
                foreach (var f in Directory.EnumerateFiles(exDir, "*", SearchOption.AllDirectories))
                    variant.ExefsFiles.Add(Path.GetRelativePath(exDir, f).Replace('\\', '/'));
            }

            var findings = ModInspector.Check(host.Studio, variant);
            return Results.Ok(FormatCheckResult(modName, ws.Root, variant.Files.Count, variant.ExefsFiles.Count, findings));
        });

        api.MapPost("/mods/export-playable", (ExportPlayableReq req, StudioHost host, JobManager jobs) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to export a standalone playable mod." });

            if (string.IsNullOrWhiteSpace(req.Mod) && string.IsNullOrWhiteSpace(req.Actor))
                return Results.BadRequest(new { error = "Either 'mod' (library mod name) or 'actor' (character to swap) is required." });

            var layout = (req.Layout ?? "zip").Trim().ToLowerInvariant() switch
            {
                "eden" or "lichii" or "yuzu" => ExportLayout.Eden,
                "ryujinx" => ExportLayout.Ryujinx,
                "zip" => ExportLayout.Zip,
                _ => throw new ArgumentException("layout must be 'zip', 'eden', or 'ryujinx'."),
            };

            string destination = string.IsNullOrWhiteSpace(req.Destination)
                ? Path.Combine(host.Studio.Library.Root, "_Exports")
                : Path.GetFullPath(req.Destination);
            Directory.CreateDirectory(destination);

            string? sourceModFolder = null;
            if (!string.IsNullOrWhiteSpace(req.Mod))
            {
                sourceModFolder = Directory.Exists(req.Mod)
                    ? Path.GetFullPath(req.Mod)
                    : host.Studio.Library.Get(req.Mod).Folder;
            }

            string title = sourceModFolder != null
                ? $"Export playable mod ({Path.GetFileName(sourceModFolder)})"
                : $"Export playable {req.Actor}";

            var job = jobs.Start("mods.exportPlayable", title, (progress, ct) => Task.Run<object?>(() =>
            {
                string? tempSwapDir = null;
                try
                {
                    string modRoot;
                    if (sourceModFolder != null)
                    {
                        modRoot = sourceModFolder;
                    }
                    else
                    {
                        var kind = string.Equals(req.PlayerKind, "Adult", StringComparison.OrdinalIgnoreCase)
                            ? PlayerKind.Adult
                            : PlayerKind.Child;
                        var swapOpts = new SwapOptions { Fit = FitPolicy.From(host.Config) };
                        var buildLog = new List<string>();
                        var buildProg = new Progress<(double Fraction, string File)>(p =>
                            progress(p.Fraction * 0.45, $"Building swap: {p.File}"));
                        tempSwapDir = StandaloneExport.BuildSwap(host.Studio, req.Actor!, kind, swapOpts, npcShowsLink: true, buildLog, buildProg, ct);
                        modRoot = tempSwapDir;
                    }

                    var opts = new StandaloneExportOptions
                    {
                        Name = string.IsNullOrWhiteSpace(req.Name) ? null : req.Name.Trim(),
                        Author = string.IsNullOrWhiteSpace(req.Author) ? null : req.Author.Trim(),
                        ModVersion = string.IsNullOrWhiteSpace(req.ModVersion) ? null : req.ModVersion.Trim(),
                        Description = string.IsNullOrWhiteSpace(req.Description) ? null : req.Description.Trim(),
                        Layout = layout,
                        Destination = destination,
                        GameVersion = req.GameVersion,
                        IncludeCharacterSwaps = req.IncludeCharacterSwaps ?? true,
                        IncludeOtherFiles = req.IncludeOtherFiles ?? false,
                        Verify = req.Verify ?? true,
                    };

                    double offset = tempSwapDir != null ? 0.45 : 0.0;
                    double scale = tempSwapDir != null ? 0.55 : 1.0;
                    var expProg = new Progress<(double Fraction, string Step)>(p =>
                        progress(offset + p.Fraction * scale, p.Step));

                    var res = StandaloneExport.Export(host.Studio, modRoot, opts, expProg, ct);
                    return new
                    {
                        ok = res.Ok,
                        name = res.Name,
                        layout = res.Layout.ToString().ToLowerInvariant(),
                        gameVersion = res.GameVersion,
                        modFolder = res.ModFolder,
                        zipPath = res.ZipPath,
                        fileCount = res.Files.Count,
                        bytes = res.Bytes,
                        bytesText = NupService.FormatBytes((ulong)Math.Max(0, res.Bytes)),
                        restbl = res.Restbl,
                        restblEntries = res.RestblEntries,
                        repacked = res.Repacked,
                        checks = res.Checks,
                        notes = res.Notes,
                        warnings = res.Warnings,
                        problems = res.Problems,
                        swaps = res.Swaps.Select(s => new
                        {
                            isPlayer = s.IsPlayer,
                            target = s.Target,
                            source = s.Source,
                            name = s.Name,
                            describe = s.Describe(),
                        }).ToList(),
                        summary = res.Describe(),
                    };
                }
                finally
                {
                    if (tempSwapDir != null)
                        try { Directory.Delete(tempSwapDir, true); } catch { }
                }
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        api.MapPost("/mods/export-zip", (ExportZipReq req, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(req.Mod))
                return Results.BadRequest(new { error = "mod is required." });

            var mod = host.Studio.Library.Get(req.Mod);
            string folderName = ModLibrary.ExportFolderName(mod);
            string zipPath;
            if (string.IsNullOrWhiteSpace(req.Destination))
            {
                string exportsDir = Path.Combine(host.Studio.Library.Root, "_Exports");
                Directory.CreateDirectory(exportsDir);
                zipPath = Path.Combine(exportsDir, folderName + ".zip");
            }
            else if (req.Destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                zipPath = Path.GetFullPath(req.Destination);
                Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            }
            else
            {
                string dir = Path.GetFullPath(req.Destination);
                Directory.CreateDirectory(dir);
                zipPath = Path.Combine(dir, folderName + ".zip");
            }

            string written = host.Studio.Library.Export(mod, zipPath);
            long size = new FileInfo(written).Length;

            return Results.Ok(new
            {
                mod = mod.Name,
                zipPath = written,
                folderName,
                sizeBytes = size,
                sizeText = NupService.FormatBytes((ulong)Math.Max(0, size)),
                whereItGoes = ModLibrary.WhereItGoes(folderName),
            });
        });

        // ==================================================================
        // 4. MULTI-GAME MODES
        // ==================================================================

        api.MapGet("/games/modes", (StudioHost host) =>
        {
            var cfg = host.GetModesConfig();
            string current = GameModes.Get(cfg.CurrentMode)?.Id ?? GameModes.SwitchOot.Id;

            var modes = GameModes.All.Select(m => new
            {
                id = m.Id,
                title = m.Title,
                game = m.Game.ToString(),
                platform = m.Platform.ToString(),
                description = m.Description,
                isCurrent = m.Id.Equals(current, StringComparison.OrdinalIgnoreCase),
                formats = m.Formats.Select(f => new
                {
                    extension = f.Extension,
                    description = f.Description,
                    import = f.Import,
                    export = f.Export,
                }).ToList(),
                features = m.Features.Select(f => new
                {
                    feature = f.Feature.ToString(),
                    support = f.Support.ToString(),
                    how = f.How,
                }).ToList(),
                characters = m.Characters.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    note = c.Note,
                }).ToList(),
                runtimes = GameRuntimes.For(m).Select(rt => new
                {
                    id = rt.Id,
                    name = rt.Name,
                    help = rt.Help,
                }).ToList(),
            }).ToList();

            return Results.Ok(new
            {
                currentMode = current,
                modes,
            });
        });

        api.MapPost("/games/mode", (GameModeSetReq req, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(req.Mode))
                return Results.BadRequest(new { error = "mode is required." });

            var mode = host.SetCurrentMode(req.Mode);
            return Results.Ok(new
            {
                currentMode = mode.Id,
                mode = new
                {
                    id = mode.Id,
                    title = mode.Title,
                    game = mode.Game.ToString(),
                    platform = mode.Platform.ToString(),
                    description = mode.Description,
                },
            });
        });
    }

    static IReadOnlyList<ModelEntry> LoadModelEntries(StudioHost host)
    {
        if (host.GetNupModelSource() is { } nupSrc)
            return nupSrc.Entries;
        if (!string.IsNullOrWhiteSpace(host.Config.GameRomfs) && Directory.Exists(host.Config.GameRomfs))
            return new FolderSource(host.Config.GameRomfs).Entries;
        return [];
    }

    static object FormatCheckResult(string modName, string folder, int fileCount, int exefsCount, List<ModFinding> findings)
    {
        int problems = findings.Count(f => f.Level == FindingLevel.Problem);
        int warnings = findings.Count(f => f.Level == FindingLevel.Warning);
        int infos = findings.Count(f => f.Level == FindingLevel.Info);

        return new
        {
            mod = modName,
            folder,
            ok = problems == 0,
            fileCount,
            exefsCount,
            summary = new { problems, warnings, infos },
            findings = findings.Select(f => new
            {
                level = f.LevelText,
                text = f.Text,
                file = f.File,
                fix = f.Fix?.ToString(),
            }).ToList(),
        };
    }

    static string NormalizeRel(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        return string.Join('/', path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(seg => seg != "." && seg != ".."));
    }

    static string? ResolveModRootOrNull(StudioHost host, string? modNameOrPath)
    {
        if (!string.IsNullOrWhiteSpace(modNameOrPath))
        {
            if (Directory.Exists(modNameOrPath)) return Path.GetFullPath(modNameOrPath);
            return host.Studio.Library.Get(modNameOrPath).Folder;
        }
        return string.IsNullOrWhiteSpace(host.Config.ModRoot) ? null : host.Config.ModRoot;
    }

    static ModTarget ResolveModTarget(StudioHost host, string? modNameOrPath)
    {
        string? root = ResolveModRootOrNull(host, modNameOrPath);
        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Choose a working mod first (or specify 'mod' in the request).");
        return ModWrites.For(host.Studio, root);
    }
}
