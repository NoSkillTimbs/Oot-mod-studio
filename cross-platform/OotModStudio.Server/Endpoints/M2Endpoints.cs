using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Export.Anim;
using OotModStudio.Import;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Mesh;
using OotModStudio.Import.Rig;
using OotModStudio.Import.Source;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Platform;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Restbl;
using OotModStudio.Server.Services;

namespace OotModStudio.Server.Endpoints;

public static class M2Endpoints
{
    static readonly string[] EquipBones = ["Pod_A", "Pod_B", "Weapon_L", "Weapon_R", "Head_2"];

    public sealed record AnimExportClipReq(string SetPath, string Clip, bool? Cutscene);
    public sealed record AnimExportReq(string ActorOrModel, string? Mod, AnimExportClipReq[] Clips, string Folder, string? Format, bool? WithModel);
    public sealed record AnimImportReq(
        string Source,
        string? SourceClip,
        string? SourceModel,
        string? HkxSkeleton,
        string TargetModel,
        string TargetArchive,
        string? Mod,
        string? Replace,
        string? Name,
        bool? Loop,
        bool? InPlace,
        bool? MatchRestPose);

    public sealed record SwapReq(
        string TargetActor,
        string SourceActor,
        string? Mod,
        bool? Cutscenes,
        bool? MatchSize,
        bool? FixAxes,
        bool? TuneDresses,
        bool? FitEquipment,
        bool? HairOverEquipment,
        bool? Dialogue,
        string[]? LeftOutMeshes);

    public sealed record SwapRestoreReq(string Mod, string Target);

    public sealed record EquipPointInput(string Bone, string? State, float[]? Offset, float[]? Turn);
    public sealed record EquipUpdateReq(string? Mod, string Player, bool? AutoFit, EquipPointInput[]? Points);

    public sealed record ImportInspectReq(
        string Source,
        string? TargetRomfsPath,
        string? MadeFrom,
        bool? KeepColors,
        bool? KeepProportions,
        bool? PlayAsColours,
        string? Size);

    public sealed record ImportBuildReq(
        string Source,
        string TargetRomfsPath,
        string? Mod,
        int? Triangles,
        string? Tier,
        string? MadeFrom,
        bool? KeepHead,
        bool? GameWeights,
        bool? KeepColors,
        bool? KeepProportions,
        bool? PlayAsColours,
        string? Size,
        bool? Physics,
        bool? Cutscenes,
        string[]? LeftOut);

    public static void MapM2(WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        // ==================================================================
        // 1. ANIMATIONS
        // ==================================================================

        api.MapGet("/preview/animations", (string? path, string? romfsPath, string? scope, string? mod, StudioHost host) =>
        {
            string? targetPath = path ?? romfsPath;
            if (string.IsNullOrWhiteSpace(targetPath))
                return Results.BadRequest(new { error = "Query parameter 'path' is required." });

            if (!host.Studio.EnsureExternalStrings())
                return Results.Conflict(new { error = "Game dump is required to read animation sets." });

            var van = host.Studio.Vanilla!;
            var readRaw = host.BuildScopedReader(scope ?? "game", mod, out _);
            string modelName = Preview.Export.GltfExporter.ModelName(targetPath);

            var setPaths = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddSet(string p)
            {
                if (!string.IsNullOrWhiteSpace(p) && seen.Add(p) && (readRaw(p) != null || van.Exists(p)))
                    setPaths.Add(p);
            }

            string? actorName = null;
            var cat = host.Catalog;
            var entry = cat?.Entries.FirstOrDefault(e =>
                e.Id.Equals(modelName, StringComparison.OrdinalIgnoreCase)
                || e.ModelPaths.Any(mp => mp.Equals(targetPath, StringComparison.OrdinalIgnoreCase)));
            if (entry != null)
            {
                actorName = entry.Actors.FirstOrDefault();
                foreach (var a in entry.LinkedArchives)
                    if (cat?.Archive(a) is { } arc) AddSet(arc.Path);
            }

            foreach (var p in AnimImporter.ArchivesFor(host.Studio, targetPath))
                AddSet(p);

            var gameplaySets = setPaths
                .Where(p => !AnimExport.SetName(p).StartsWith("Dm_", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => AnimExport.SetName(p).StartsWith(modelName, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => AnimExport.SetName(p), StringComparer.OrdinalIgnoreCase)
                .ToList();
            var cutsceneSets = setPaths
                .Where(p => AnimExport.SetName(p).StartsWith("Dm_", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => AnimExport.SetName(p), StringComparer.OrdinalIgnoreCase)
                .Take(40)
                .ToList();

            var sets = new List<object>();
            foreach (var setPath in gameplaySets.Concat(cutsceneSets))
            {
                string setName = AnimExport.SetName(setPath);
                bool isCutscene = setName.StartsWith("Dm_", StringComparison.OrdinalIgnoreCase);

                // Prefer catalog clip listing when available and scope is game (fast, zero decompression!)
                if ((scope ?? "game").Equals("game", StringComparison.OrdinalIgnoreCase)
                    && cat?.Archive(setName) is { Clips.Count: > 0 } cachedArc)
                {
                    var matNames = new HashSet<string>(cachedArc.MaterialAnimNames, StringComparer.OrdinalIgnoreCase);
                    var visNames = new HashSet<string>(cachedArc.VisibilityAnimNames, StringComparer.OrdinalIgnoreCase);
                    sets.Add(new
                    {
                        setPath,
                        name = setName,
                        cutscene = isCutscene,
                        clips = cachedArc.Clips.Select(c => new
                        {
                            name = c.Name,
                            frameCount = c.Frames,
                            loop = c.Loop,
                            baked = c.Baked,
                            hasMaterialAnim = matNames.Contains(c.Name),
                            hasVisibilityAnim = visNames.Contains(c.Name),
                        }).ToList(),
                    });
                    continue;
                }

                try
                {
                    byte[]? raw = readRaw(setPath);
                    if (raw == null) continue;
                    byte[] plain = GameData.IsZstd(raw) ? host.Studio.Game.Decompress(raw, setPath) : raw;
                    var arc = AnimationArchive.Load(plain, setName);
                    var matNames = new HashSet<string>(arc.Material.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
                    var visNames = new HashSet<string>(arc.Visibility.Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
                    sets.Add(new
                    {
                        setPath,
                        name = setName,
                        cutscene = isCutscene,
                        clips = arc.Skeletal.Select(c => new
                        {
                            name = c.Name,
                            frameCount = c.FrameCount,
                            loop = c.Loop,
                            baked = false,
                            hasMaterialAnim = matNames.Contains(c.Name),
                            hasVisibilityAnim = visNames.Contains(c.Name),
                        }).ToList(),
                    });
                }
                catch
                {
                    // Skip unreadable archive
                }
            }

            return Results.Ok(new
            {
                romfsPath = targetPath,
                actor = actorName,
                sets,
            });
        });

        IResult HandlePreviewAnimation(
            HttpContext ctx,
            StudioHost host,
            string? path,
            string? romfsPath,
            string? set,
            string? clip,
            string? scope,
            string? mod,
            bool? withModel,
            CancellationToken ct)
        {
            string? targetPath = path ?? romfsPath;
            if (string.IsNullOrWhiteSpace(targetPath) || string.IsNullOrWhiteSpace(set) || string.IsNullOrWhiteSpace(clip))
                return Results.BadRequest(new { error = "Query parameters 'path', 'set', and 'clip' are required." });

            var (etag, glb) = host.GetOrBuildPreviewAnimationGlb(
                targetPath,
                set,
                clip,
                scope ?? "game",
                mod,
                withModel ?? false,
                ct);

            if (ctx.Request.Headers.IfNoneMatch.Contains(etag))
                return Results.StatusCode(StatusCodes.Status304NotModified);

            ctx.Response.Headers.ETag = etag;
            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(glb, "model/gltf-binary");
        }

        api.MapGet("/preview/animation", HandlePreviewAnimation);
        api.MapGet("/preview/animation.glb", HandlePreviewAnimation);

        api.MapPost("/animations/export", (AnimExportReq req, StudioHost host, JobManager jobs) =>
        {
            if (string.IsNullOrWhiteSpace(req.ActorOrModel) || string.IsNullOrWhiteSpace(req.Folder) || req.Clips is not { Length: > 0 })
                return Results.BadRequest(new { error = "actorOrModel, folder, and at least one clip are required." });

            var fmt = (req.Format ?? "glb").ToLowerInvariant() switch
            {
                "game" => AnimExportFormat.GameFile,
                "game-unpacked" => AnimExportFormat.GameFileUnpacked,
                _ => AnimExportFormat.Glb,
            };

            string? modRoot = ResolveModRootOrNull(host, req.Mod);
            var job = jobs.Start("anim.export", $"Export {req.Clips.Length} animation(s)", (progress, ct) => Task.Run<object?>(() =>
            {
                var (source, _) = AnimExportCli.Resolve(host.Studio, req.ActorOrModel, modRoot);
                var clips = req.Clips.Select(c => new AnimExportClip(c.SetPath, c.Clip, c.Cutscene ?? c.SetPath.Contains("Dm_", StringComparison.OrdinalIgnoreCase))).ToList();
                var res = AnimExport.Run(
                    source,
                    clips,
                    new AnimExportOptions(req.Folder, fmt, req.WithModel ?? false),
                    new SyncProgress<(double Fraction, string Step)>(p => progress(p.Fraction, p.Step)),
                    ct);
                return new { files = res.Files, notes = res.Notes, failed = res.Failed, cancelled = res.Cancelled };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        api.MapPost("/animations/import", (AnimImportReq req, StudioHost host, JobManager jobs, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Source) || string.IsNullOrWhiteSpace(req.TargetModel) || string.IsNullOrWhiteSpace(req.TargetArchive))
                return Results.BadRequest(new { error = "source, targetModel, and targetArchive are required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            var job = jobs.Start("anim.import", $"Import animation {Path.GetFileName(req.Source)}", (progress, ct) => Task.Run<object?>(() =>
            {
                var q = new AnimImportRequest
                {
                    Source = req.Source,
                    SourceClip = req.SourceClip,
                    SourceModel = req.SourceModel,
                    HkxSkeleton = req.HkxSkeleton,
                    TargetModel = req.TargetModel,
                    TargetArchive = req.TargetArchive,
                    Replace = req.Replace,
                    Name = req.Name,
                    Loop = req.Loop ?? true,
                    InPlace = req.InPlace ?? false,
                    MatchRestPose = req.MatchRestPose ?? false,
                };
                var res = AnimImporter.Build(host.Studio, q, modTarget.Root, new SyncProgress<(double, string)>(p => progress(p.Item1, p.Item2)), ct);
                ct.ThrowIfCancellationRequested();
                string written = AnimImporter.Write(host.Studio, res, req.TargetArchive, modTarget);
                host.ClearPreviewCaches();
                bus.Publish("mods.changed", new { reason = "anim_imported", mod = modTarget.Name });
                host.PublishInstallState();
                return new
                {
                    writtenTo = written,
                    backedUp = res.BackedUp,
                    clipName = res.Clip.Name,
                    stretch = res.Stretch,
                    notes = res.Notes,
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        // ==================================================================
        // 2. SWAPS & EQUIPMENT
        // ==================================================================

        api.MapGet("/swaps/candidates", (string? target, bool? onlyGood, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(target))
                return Results.BadRequest(new { error = "Query parameter 'target' is required." });

            var cat = host.Catalog;
            if (cat == null)
                return Results.Ok(new { target, isPlayer = ModelSwap.IsPlayer(target), candidates = Array.Empty<object>() });

            bool isPlayer = ModelSwap.IsPlayer(target);
            bool filterGood = onlyGood ?? true;
            var index = cat.ActorIndex;
            var candidates = new List<object>();

            foreach (var e in cat.Entries.Where(x => x.Kind == CatalogKind.Character))
            {
                if (e.Id.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
                if (isPlayer && ModelSwap.IsPlayer(e.Id)) continue;
                string? romfs = e.ModelPaths.FirstOrDefault();
                if (string.IsNullOrWhiteSpace(romfs)) continue;

                string? actor = isPlayer
                    ? index.CharacterFor(romfs, adult: target.Equals("Player_Adult", StringComparison.OrdinalIgnoreCase))
                    : (ModelSwap.IsPlayer(e.Id) ? e.Id : index.CharacterFor(romfs, adult: romfs.Contains("Adult", StringComparison.Ordinal)));

                bool hasActor = actor != null;
                bool good = hasActor && e.Bones >= 20 && e.Category is "Player" or "Npc";
                if (filterGood && !good) continue;

                candidates.Add(new
                {
                    id = e.Id,
                    actor = actor ?? e.Id,
                    displayName = e.DisplayName,
                    romfsPath = romfs,
                    category = e.Category,
                    boneCount = e.Bones,
                    isGoodFit = good,
                    reason = hasActor ? null : "No game actor pack found for this model.",
                });
            }

            return Results.Ok(new { target, isPlayer, candidates });
        });

        api.MapPost("/swaps/plan", (SwapReq req, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(req.TargetActor) || string.IsNullOrWhiteSpace(req.SourceActor))
                return Results.BadRequest(new { error = "targetActor and sourceActor are required." });

            string? modRoot = ResolveModRootOrNull(host, req.Mod);
            var opts = BuildSwapOptions(host, req);
            var plan = ModelSwap.Plan(host.Studio, req.TargetActor, req.SourceActor, modRoot, opts);

            var parts = new List<string>();
            try
            {
                if (host.Studio.Vanilla?.Read(plan.SourceModel) is { } raw)
                    parts = SwapLeaveOut.Parts(host.Studio.Game.Decompress(raw, plan.SourceModel));
            }
            catch { }

            return Results.Ok(new
            {
                targetActor = plan.TargetActor,
                sourceActor = plan.SourceActor,
                isPlayer = plan.IsPlayer,
                newModel = plan.NewModel,
                fmdb = plan.Fmdb,
                fileCount = plan.Files.Count,
                animSetCount = plan.AnimSets.Count,
                cutsceneCount = plan.Cutscenes.Count,
                tunics = plan.Tunics.Select(t => t.ToString()).ToList(),
                parts,
                leftOut = plan.LeftOut.ToList(),
                notes = plan.Notes,
                warnings = plan.Warnings,
                files = plan.Files.Select(f => new { romfsPath = f.RomfsPath, what = f.What, isNew = f.New }).ToList(),
            });
        });

        api.MapPost("/swaps/apply", (SwapReq req, StudioHost host, JobManager jobs, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.TargetActor) || string.IsNullOrWhiteSpace(req.SourceActor))
                return Results.BadRequest(new { error = "targetActor and sourceActor are required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            var opts = BuildSwapOptions(host, req);

            var job = jobs.Start("swap.apply", $"Swap {req.SourceActor} onto {req.TargetActor}", (progress, ct) => Task.Run<object?>(() =>
            {
                var before = SwapRestore.Begin(modTarget);
                var done = ModelSwap.Run(
                    host.Studio,
                    req.SourceActor,
                    [req.TargetActor],
                    modTarget,
                    opts,
                    new SyncProgress<(double Fraction, string File)>(p => progress(p.Fraction, p.File)),
                    ct);
                var first = done.FirstOrDefault();
                if (first != null && !first.Cancelled)
                {
                    SwapRestore.Record(modTarget, before, [first.Plan], first.Result.Written, FriendlyNames.For(req.SourceActor), out _);
                }
                host.ClearPreviewCaches();
                bus.Publish("mods.changed", new { reason = "swap_applied", mod = modTarget.Name });
                host.PublishInstallState();
                return new
                {
                    writtenCount = first?.Result.Written.Count ?? 0,
                    newModel = first?.Plan.NewModel,
                    cancelled = first?.Cancelled ?? false,
                    problems = first?.Problems ?? [],
                    warnings = first?.Plan.Warnings ?? [],
                    notes = first?.Plan.Notes ?? [],
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        api.MapGet("/swaps/restore/status", (string? mod, string? target, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(target))
                return Results.BadRequest(new { error = "Query parameter 'target' is required." });

            string? modRoot = ResolveModRootOrNull(host, mod);
            if (modRoot == null)
                return Results.Ok(new { canRestore = false, files = Array.Empty<string>(), reason = "No working mod selected." });

            var modTarget = ModWrites.For(host.Studio, modRoot);
            var entry = host.Catalog?.Get(target);
            var restoreTarget = SwapRestore.TargetOf(host.Catalog?.ActorIndex, target, entry?.ModelPaths ?? []);
            var change = SwapRestore.Find(host.Studio, modTarget, restoreTarget);
            if (change == null)
                return Results.Ok(new { canRestore = false, files = Array.Empty<string>(), reason = "This mod has no swap or model change for that character." });

            var plan = SwapRestore.Plan(host.Studio, change);
            string desc = change.Kind switch
            {
                SwapRestore.ChangeKind.Swap => $"Swap ({change.SourceName ?? change.SourceActor ?? "character"})",
                SwapRestore.ChangeKind.Import => $"3D Import ({Path.GetFileName(change.FromFile ?? "model")})",
                _ => "Unrecorded model change",
            };
            return Results.Ok(new
            {
                canRestore = !plan.Refused,
                description = desc,
                files = change.Files,
                reason = plan.Refused ? "This mod has no swap/import record for this character; files were not removed automatically." : null,
            });
        });

        api.MapPost("/swaps/restore", (SwapRestoreReq req, StudioHost host, EventBus bus) =>
        {
            var modTarget = ResolveModTarget(host, req.Mod);
            var entry = host.Catalog?.Get(req.Target);
            var restoreTarget = SwapRestore.TargetOf(host.Catalog?.ActorIndex, req.Target, entry?.ModelPaths ?? []);
            var change = SwapRestore.Find(host.Studio, modTarget, restoreTarget);
            if (change == null)
                return Results.NotFound(new { error = $"No swap or model change found for '{req.Target}' in '{modTarget.Name}'." });

            var plan = SwapRestore.Plan(host.Studio, change);
            if (plan.Refused)
                return Results.Conflict(new { error = "This mod keeps no record of how it changes the model, so nothing was removed automatically." });

            using var session = ModWrites.Open(host.Studio, modTarget, $"restoring {req.Target}");
            var done = SwapRestore.Restore(session, plan);
            session.Commit();

            host.ClearPreviewCaches();
            bus.Publish("mods.changed", new { reason = "swap_restored", mod = modTarget.Name });
            host.PublishInstallState();
            int removed = plan.Files.Count(f => f.Kind == SwapRestore.StepKind.TakeOut);
            int restored = plan.Files.Count(f => f.Kind is SwapRestore.StepKind.PutBack or SwapRestore.StepKind.Merge);
            return Results.Ok(new
            {
                restored = true,
                removedCount = removed,
                restoredCount = restored,
                notes = plan.Conflicts,
            });
        });

        api.MapGet("/swaps/equipment", (string? mod, string? player, StudioHost host) =>
        {
            string playerActor = string.IsNullOrWhiteSpace(player) ? "Player_Adult" : player;
            string? modRoot = ResolveModRootOrNull(host, mod);
            if (modRoot == null)
                return Results.Ok(new { hasSwap = false, points = Array.Empty<object>() });

            var swap = EquipmentOffsets.FindPlayerSwap(host.Studio, modRoot, playerActor);
            if (swap == null)
                return Results.Ok(new { hasSwap = false, points = Array.Empty<object>() });

            string? sourceActor = EquipmentOffsets.SourceOf(host.Studio, swap);
            var allPoints = EquipmentOffsets.LoadAllPoints(modRoot);
            allPoints.TryGetValue(swap.Fmdb, out var swapPoints);
            string who = sourceActor != null ? FriendlyNames.For(sourceActor) : swap.Fmdb;

            var points = EquipBones.Select(b =>
            {
                var pt = swapPoints != null && swapPoints.TryGetValue(b, out var p) ? p : default;
                return new
                {
                    bone = b,
                    label = EquipmentOffsets.PlainName(b),
                    where = EquipmentOffsets.Where(b, who),
                    turnHeld = EquipmentOffsets.TurnHeld.Contains(b),
                    state = pt.State switch
                    {
                        EquipmentOffsets.State.AutoFitted => "auto",
                        EquipmentOffsets.State.HandSet => "hand",
                        EquipmentOffsets.State.Reset => "reset",
                        _ => "default",
                    },
                    offset = new[] { pt.Offset.X, pt.Offset.Y, pt.Offset.Z },
                    turn = new[] { pt.Turn.X, pt.Turn.Y, pt.Turn.Z },
                };
            }).ToList();

            return Results.Ok(new
            {
                hasSwap = true,
                swapKey = swap.Fmdb,
                sourceActor,
                newModel = $"Model/{swap.ModelProject}.{swap.Fmdb}.bfres.zs",
                points,
            });
        });

        api.MapPut("/swaps/equipment", (EquipUpdateReq req, StudioHost host, JobManager jobs, EventBus bus) =>
        {
            string playerActor = string.IsNullOrWhiteSpace(req.Player) ? "Player_Adult" : req.Player;
            var modTarget = ResolveModTarget(host, req.Mod);

            var job = jobs.Start("swap.equipment", $"Update equipment fit ({playerActor})", (progress, ct) => Task.Run<object?>(() =>
            {
                progress(0.2, req.AutoFit == true ? "Auto-fitting equipment to character body..." : "Applying equipment offsets...");
                Dictionary<string, EquipmentOffsets.Point> points;
                var notes = new List<string>();
                if (req.AutoFit == true)
                {
                    var fit = EquipmentOffsets.AutoFit(host.Studio, modTarget, playerActor, ct);
                    points = EquipmentOffsets.FitPoints(fit);
                    notes.AddRange(fit.Notes);
                }
                else
                {
                    points = new Dictionary<string, EquipmentOffsets.Point>(StringComparer.Ordinal);
                    foreach (var p in req.Points ?? [])
                    {
                        var off = p.Offset is { Length: >= 3 } ? new Vector3(p.Offset[0], p.Offset[1], p.Offset[2]) : Vector3.Zero;
                        var turn = p.Turn is { Length: >= 3 } ? new Vector3(p.Turn[0], p.Turn[1], p.Turn[2]) : Vector3.Zero;
                        points[p.Bone] = string.Equals(p.State, "reset", StringComparison.OrdinalIgnoreCase)
                            ? EquipmentOffsets.Point.Cleared
                            : EquipmentOffsets.Point.Hand(off, turn);
                    }
                }

                progress(0.6, "Rebuilding swapped player model...");
                var res = EquipmentOffsets.Apply(host.Studio, modTarget, playerActor, points, FitPolicy.From(host.Config));
                host.ClearPreviewCaches();
                bus.Publish("mods.changed", new { reason = "equipment_updated", mod = modTarget.Name });
                host.PublishInstallState();
                return new
                {
                    updated = true,
                    writtenCount = res.Written.Count,
                    notes,
                    warnings = res.Warnings,
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        // ==================================================================
        // 3. CUSTOM 3D MODEL IMPORT & BUDGET
        // ==================================================================

        api.MapGet("/import/budget", (string? romfsPath, int? sourceTriangles, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(romfsPath))
                return Results.BadRequest(new { error = "Query parameter 'romfsPath' is required." });
            if (!host.Studio.EnsureExternalStrings() || host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to compute model budget." });

            byte[] raw = host.Studio.Vanilla.Read(romfsPath) ?? throw new FileNotFoundException($"Model not found in dump: {romfsPath}", romfsPath);
            byte[] plain = host.Studio.Game.Decompress(raw, romfsPath);
            var stats = GltfPreviewBuilder.ScanModelStats(plain, Path.GetFileName(romfsPath));
            var budget = Budget.For(stats);
            int srcTris = sourceTriangles ?? stats.Lod0Triangles;
            var tiers = Budget.Tiers(budget, srcTris).Select(t => new { name = t.Name, triangles = t.Triangles, note = t.Note }).ToList();

            return Results.Ok(new
            {
                romfsPath,
                vanillaTriangles = stats.Lod0Triangles,
                recommendedTriangles = budget.RecommendedTriangles,
                maxTriangles = budget.HardMaxTriangles,
                tiers,
            });
        });

        api.MapPost("/import/inspect", (ImportInspectReq req, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(req.Source))
                return Results.BadRequest(new { error = "source path is required." });

            bool hasAssimp = AssimpResolver.IsAssimpAvailable();
            bool hasBlender = BlendConverter.FindBlender() != null;

            string ext = Path.GetExtension(req.Source).ToLowerInvariant();
            if (ext is ".fbx" or ".obj" or ".dae" or ".glb" or ".gltf" && !hasAssimp)
                return Results.Conflict(new
                {
                    error = "Assimp native library (libassimp.dylib) is not installed. Run `brew install assimp` to import FBX/GLB/OBJ/DAE files.",
                    hasAssimp,
                    hasBlender,
                });

            var src = ModelImporter.Load(req.Source, playAsColours: req.PlayAsColours ?? false);
            string? guessedMadeFrom = null;
            if (host.Catalog != null)
            {
                var cands = host.Catalog.Entries
                    .Where(e => e.ModelPaths.Count > 0 && e.BoneNameIds.Length > 0)
                    .Select(e => (Romfs: e.ModelPaths[0], Bones: (IReadOnlyCollection<string>)host.Catalog.BoneNames(e)));
                guessedMadeFrom = ImportPipeline.GuessMadeFrom(src, cands)?.Romfs;
            }

            if (string.IsNullOrWhiteSpace(req.TargetRomfsPath))
            {
                var parts = src.Meshes
                    .GroupBy(m => src.ObjectOf(m.Name))
                    .Select(g => new { name = g.Key, triangles = g.Sum(m => m.TriangleCount), hiddenInFile = src.HiddenInFile.Contains(g.Key) })
                    .ToList();

                return Results.Ok(new
                {
                    source = req.Source,
                    hasAssimp,
                    hasBlender,
                    meshes = src.Meshes.Count,
                    triangles = src.TriangleCount,
                    bones = src.Bones.Count,
                    materials = src.Materials.Count,
                    parts,
                    bodyCoverage = 0.0,
                    fitWarnings = src.Warnings,
                    fitNotes = Array.Empty<string>(),
                    materialLines = Array.Empty<string>(),
                    budget = (object?)null,
                    guessedMadeFrom,
                    looksLikeGameEdit = false,
                });
            }

            var sizeRule = string.IsNullOrWhiteSpace(req.Size) ? (SizeRule?)null : ImportFit.Parse(req.Size);
            var plan = ImportPipeline.Prepare(
                host.Studio,
                src,
                req.Source,
                req.TargetRomfsPath,
                madeFrom: req.MadeFrom ?? guessedMadeFrom,
                keepFileColors: req.KeepColors ?? false,
                keepProportions: req.KeepProportions ?? false,
                playAsColours: req.PlayAsColours ?? false,
                size: sizeRule);

            return Results.Ok(new
            {
                source = req.Source,
                hasAssimp,
                hasBlender,
                meshes = plan.Source.Meshes.Count,
                triangles = plan.SourceTriangles,
                bones = plan.Source.Bones.Count,
                materials = plan.Source.Materials.Count,
                parts = plan.Parts.Select(p => new { name = p.Object, triangles = p.Triangles, hiddenInFile = p.HiddenInFile }).ToList(),
                bodyCoverage = plan.Mapping.BodyCoverage,
                fitWarnings = plan.Fitted.Warnings,
                fitNotes = plan.Fitted.Notes,
                materialLines = plan.Materials.Lines(plan.Fitted.Meshes).ToList(),
                budget = new
                {
                    recommendedTriangles = plan.Budget.RecommendedTriangles,
                    maxTriangles = plan.Budget.HardMaxTriangles,
                    tiers = plan.Tiers.Select(t => new { name = t.Name, triangles = t.Triangles, note = t.Note }).ToList(),
                },
                guessedMadeFrom,
                looksLikeGameEdit = ImportPipeline.LooksLikeGameEdit(plan),
            });
        });

        api.MapPost("/import/build", (ImportBuildReq req, StudioHost host, JobManager jobs, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Source) || string.IsNullOrWhiteSpace(req.TargetRomfsPath))
                return Results.BadRequest(new { error = "source and targetRomfsPath are required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            var job = jobs.Start("import.build", $"Import {Path.GetFileName(req.Source)}", (progress, ct) => Task.Run<object?>(() =>
            {
                ct.ThrowIfCancellationRequested();
                var sizeRule = string.IsNullOrWhiteSpace(req.Size) ? (SizeRule?)null : ImportFit.Parse(req.Size);
                var plan = ImportPipeline.Prepare(
                    host.Studio,
                    null,
                    req.Source,
                    req.TargetRomfsPath,
                    new SyncProgress<(double, string)>(p => progress(p.Item1 * 0.35, p.Item2)),
                    madeFrom: req.MadeFrom,
                    keepFileColors: req.KeepColors ?? false,
                    keepProportions: req.KeepProportions ?? false,
                    playAsColours: req.PlayAsColours ?? false,
                    size: sizeRule);

                foreach (var lo in req.LeftOut ?? [])
                    plan.LeftOut.Add(lo);

                int targetTris = req.Triangles ?? plan.Tiers
                    .FirstOrDefault(t => t.Name.Equals(req.Tier ?? "Game-like", StringComparison.OrdinalIgnoreCase)).Triangles;
                if (targetTris <= 0) targetTris = plan.Budget.RecommendedTriangles;

                ct.ThrowIfCancellationRequested();
                var outp = ImportPipeline.Build(
                    host.Studio,
                    plan,
                    targetTris,
                    Path.Combine(modTarget.Root, "romfs"),
                    keepGameHead: req.KeepHead ?? false,
                    progress: new SyncProgress<(double, string)>(p => progress(0.35 + p.Item1 * 0.65, p.Item2)),
                    gameWeights: req.GameWeights ?? false,
                    physics: req.Physics ?? true,
                    policy: FitPolicy.From(host.Config),
                    cutscenes: req.Cutscenes ?? true);

                host.ClearPreviewCaches();
                bus.Publish("mods.changed", new { reason = "model_imported", mod = modTarget.Name });
                host.PublishInstallState();

                return new
                {
                    modelFile = outp.ModelFile,
                    triangles = outp.Triangles,
                    lods = outp.Lods,
                    requiredRestbl = outp.RequiredRestbl,
                    textureFiles = outp.TextureFiles,
                    tunicFiles = outp.TunicFiles,
                    clothFile = outp.ClothFile,
                    animationCount = outp.AnimationFiles.Count,
                    issues = outp.Issues.Select(i => new { level = i.Severity.ToString(), text = i.Message }).ToList(),
                    warnings = outp.Warnings.Distinct().Take(30).ToList(),
                    notes = outp.Notes,
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });
    }

    static SwapOptions BuildSwapOptions(StudioHost host, SwapReq req) => new()
    {
        Cutscenes = req.Cutscenes ?? true,
        MatchSize = req.MatchSize ?? true,
        FixAxes = req.FixAxes ?? true,
        TuneDresses = req.TuneDresses ?? true,
        FitEquipment = req.FitEquipment ?? true,
        Fit = FitPolicy.From(host.Config) with { HairOverEquipment = req.HairOverEquipment ?? host.Config.HairOverEquipment },
        Dialogue = req.Dialogue ?? host.Config.SwapDialogue,
        LeftOutMeshes = req.LeftOutMeshes,
    };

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
