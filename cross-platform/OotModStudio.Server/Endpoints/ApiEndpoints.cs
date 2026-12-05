using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using OotModStudio.Catalog;
using OotModStudio.Import;
using OotModStudio.Mods;
using OotModStudio.Platform;
using OotModStudio.Server.Services;
using OotModStudio.Workspace;

namespace OotModStudio.Server.Endpoints;

public static class ApiEndpoints
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed record ConfigPatch(
        string? GameNup,
        string? GameRomfs,
        string? ModLibrary,
        string? ModRoot,
        string? DataRoot,
        string? BlenderExe,
        int? Version,
        string? Theme,
        bool? HyruleStyle,
        bool? DarkMode,
        bool? StudioLook,
        bool? StudioLookStyle,
        bool? Light3d,
        bool? PreviewTextured,
        bool? PreviewSkeleton,
        bool? WelcomeSeen,
        bool? AutoRestbl,
        bool? AutoRecompress,
        Dictionary<string, float>? PanelWidths,
        Dictionary<string, bool>? UiFolds);

    public sealed record TargetCreate(string Name, string Path, string? Layout, bool? Enabled);
    public sealed record TargetPatch(string? Name, string? Path, string? Layout, bool? Enabled);
    public sealed record DropIdentifyRequest(string[] Paths);
    public sealed record ModCreateRequest(string Name);
    public sealed record ModPatchRequest(bool? Enabled, string? Name);
    public sealed record ModOrderRequest(string[]? Order, string? Id, int? NewIndex);
    public sealed record ModWorkingRequest(string? ModId, string? Id);
    public sealed record ModInspectRequest(string Path);
    public sealed record ModImportRequest(string Path, string? Variant, string? Name, bool? ApplyFixes);
    public sealed record InstallRequest(bool? ForceSizeTable);

    public static void MapV1(WebApplication app, IHostApplicationLifetime lifetime)
    {
        var api = app.MapGroup("/api/v1");

        // ------------------------------------------------------------------ Health & Shutdown
        api.MapGet("/health", () => Results.Ok(new
        {
            ok = true,
            protocolVersion = 1,
            version = typeof(Studio).Assembly.GetName().Version?.ToString(3) ?? "1.5.4",
            platform = RuntimeInformation.RuntimeIdentifier,
            pid = Environment.ProcessId,
        }));

        api.MapPost("/shutdown", (StudioHost host) =>
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(50);
                lifetime.StopApplication();
            });
            return Results.Ok(new { shuttingDown = true });
        });

        // ------------------------------------------------------------------ SSE Event Stream
        api.MapGet("/events", async (HttpContext ctx, EventBus bus, StudioHost host, CancellationToken ct) =>
        {
            ctx.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-cache, no-store";
            ctx.Response.Headers.Connection = "keep-alive";
            ctx.Response.Headers["X-Accel-Buffering"] = "no";

            await ctx.Response.WriteAsync(": connected\n\n", ct);
            var cat = host.CatalogState;
            await WriteSse(ctx.Response, 0, "catalog.state", new
            {
                state = cat.State,
                done = cat.Done,
                total = cat.Total,
                item = cat.Item,
                error = cat.Error,
                entryCount = cat.EntryCount,
            }, ct);
            await ctx.Response.Body.FlushAsync(ct);

            await foreach (var ev in bus.Subscribe(ct))
            {
                await ctx.Response.WriteAsync($"id: {ev.Id}\nevent: {ev.Type}\ndata: {ev.DataJson}\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);
            }
        });

        // ------------------------------------------------------------------ Jobs
        api.MapGet("/jobs", (JobManager jobs) => Results.Ok(new { jobs = jobs.List() }));

        api.MapGet("/jobs/{id}", (string id, JobManager jobs) =>
            jobs.Get(id) is { } job ? Results.Ok(job) : Results.NotFound(new { error = $"Job '{id}' not found." }));

        api.MapDelete("/jobs/{id}", (string id, JobManager jobs) =>
            jobs.Cancel(id)
                ? Results.Ok(new { cancelled = true, jobId = id })
                : Results.NotFound(new { error = $"Job '{id}' is not running or not cancellable." }));

        // ------------------------------------------------------------------ Readiness
        api.MapGet("/readiness", (StudioHost host) =>
        {
            var rows = host.BuildReadiness();
            var required = rows.Where(r => r.State != "optional").ToList();
            int readyCount = required.Count(r => r.State == "ready");
            return Results.Ok(new
            {
                ready = readyCount == required.Count,
                readyCount,
                totalCount = required.Count,
                rows,
                capabilities = new
                {
                    hasDump = host.Studio.Vanilla != null,
                    hasGame = host.Studio.HasGame,
                    hasAssimp = AssimpResolver.IsAssimpAvailable(),
                    hasBlender = Import.Source.BlendConverter.FindBlender() != null,
                    platform = RuntimeInformation.RuntimeIdentifier,
                },
            });
        });

        // ------------------------------------------------------------------ Config
        api.MapGet("/config", (StudioHost host) => Results.Ok(SerializeConfig(host.Config)));

        api.MapPatch("/config", (ConfigPatch patch, StudioHost host) =>
        {
            var cfg = host.Config;
            bool dumpChanged = false;
            bool libChanged = false;

            if (patch.GameNup != null && !string.Equals(cfg.GameNup, patch.GameNup, StringComparison.Ordinal))
            {
                cfg.GameNup = string.IsNullOrWhiteSpace(patch.GameNup) ? null : patch.GameNup;
                dumpChanged = true;
            }
            if (patch.GameRomfs != null && !string.Equals(cfg.GameRomfs, patch.GameRomfs, StringComparison.Ordinal))
            {
                cfg.GameRomfs = string.IsNullOrWhiteSpace(patch.GameRomfs) ? null : patch.GameRomfs;
                dumpChanged = true;
            }
            if (patch.DataRoot != null && !string.Equals(cfg.DataRoot, patch.DataRoot, StringComparison.Ordinal))
            {
                cfg.DataRoot = string.IsNullOrWhiteSpace(patch.DataRoot) ? null : patch.DataRoot;
                dumpChanged = true;
            }
            if (patch.ModLibrary != null && !string.Equals(cfg.ModLibrary, patch.ModLibrary, StringComparison.Ordinal))
            {
                cfg.ModLibrary = string.IsNullOrWhiteSpace(patch.ModLibrary) ? null : patch.ModLibrary;
                libChanged = true;
            }
            if (patch.ModRoot != null)
                cfg.ModRoot = string.IsNullOrWhiteSpace(patch.ModRoot) ? null : patch.ModRoot;
            if (patch.BlenderExe != null)
                cfg.BlenderExe = string.IsNullOrWhiteSpace(patch.BlenderExe) ? null : patch.BlenderExe;
            if (patch.Version != null) cfg.Version = patch.Version;

            if (patch.Theme != null)
            {
                bool isDark = patch.Theme.Equals("dark", StringComparison.OrdinalIgnoreCase);
                cfg.DarkMode = isDark;
                cfg.HyruleStyle = !isDark;
            }
            if (patch.HyruleStyle is { } hs) { cfg.HyruleStyle = hs; cfg.DarkMode = !hs; }
            if (patch.DarkMode is { } dm) { cfg.DarkMode = dm; cfg.HyruleStyle = !dm; }
            if ((patch.StudioLook ?? patch.StudioLookStyle) is { } sl) cfg.StudioLookStyle = sl;
            if (patch.Light3d is { } l3d) cfg.Light3D = l3d;
            if (patch.PreviewTextured is { } pt) cfg.PreviewTextured = pt;
            if (patch.PreviewSkeleton is { } ps) cfg.PreviewSkeleton = ps;
            if (patch.WelcomeSeen is { } ws) cfg.WelcomeSeen = ws;
            if (patch.AutoRestbl is { } ar) cfg.AutoRestbl = ar;
            if (patch.AutoRecompress is { } ac) cfg.AutoRecompress = ac;
            if (patch.PanelWidths != null)
                foreach (var (k, v) in patch.PanelWidths) cfg.PanelWidths[k] = v;
            if (patch.UiFolds != null)
                foreach (var (k, v) in patch.UiFolds) cfg.UiFolds[k] = v;

            cfg.Save();
            host.OnConfigChanged(dumpChanged, libChanged);
            return Results.Ok(SerializeConfig(cfg));
        });

        // ------------------------------------------------------------------ Targets
        api.MapGet("/targets", (StudioHost host) => Results.Ok(new
        {
            targets = host.Config.Targets.Select((t, i) => SerializeTarget(t, i)).ToList(),
        }));

        api.MapPost("/targets/detect", (StudioHost host) =>
        {
            var detected = DeployTarget.Detect();
            int added = 0;
            foreach (var d in detected)
            {
                if (host.Config.Targets.Any(t => PathsEqual.Same(t.Path, d.Path))) continue;
                d.Enabled = host.Config.Targets.Count == 0 && added == 0;
                d.AutoAdded = true;
                host.Config.Targets.Add(d);
                added++;
            }
            if (added > 0)
            {
                host.Config.Save();
                host.OnConfigChanged(false, false);
            }
            return Results.Ok(new
            {
                added,
                targets = host.Config.Targets.Select((t, i) => SerializeTarget(t, i)).ToList(),
            });
        });

        api.MapPost("/targets", (TargetCreate req, StudioHost host) =>
        {
            var layout = Enum.TryParse<TargetLayout>(req.Layout, true, out var l) ? l : TargetLayout.Custom;
            string normalised = DeployTarget.NormaliseGameFolder(layout, req.Path);
            var target = new DeployTarget
            {
                Name = req.Name.Trim(),
                Layout = layout,
                Path = normalised,
                Enabled = req.Enabled ?? true,
                AutoAdded = false,
            };
            host.Config.Targets.Add(target);
            host.Config.Save();
            host.OnConfigChanged(false, false);
            return Results.Ok(SerializeTarget(target, host.Config.Targets.Count - 1));
        });

        api.MapPatch("/targets/{index:int}", (int index, TargetPatch patch, StudioHost host) =>
        {
            if (index < 0 || index >= host.Config.Targets.Count)
                return Results.NotFound(new { error = $"Target index {index} out of range." });
            var t = host.Config.Targets[index];
            if (patch.Name != null) t.Name = patch.Name.Trim();
            if (patch.Layout != null && Enum.TryParse<TargetLayout>(patch.Layout, true, out var l)) t.Layout = l;
            if (patch.Path != null) t.Path = DeployTarget.NormaliseGameFolder(t.Layout, patch.Path);
            if (patch.Enabled is { } on) t.SwitchByUser(on);
            host.Config.Save();
            host.OnConfigChanged(false, false);
            return Results.Ok(SerializeTarget(t, index));
        });

        api.MapDelete("/targets/{index:int}", (int index, StudioHost host) =>
        {
            if (index < 0 || index >= host.Config.Targets.Count)
                return Results.NotFound(new { error = $"Target index {index} out of range." });
            var removed = host.Config.Targets[index];
            host.Config.Targets.RemoveAt(index);
            if (!host.Config.DismissedTargets.Contains(removed.Path, StringComparer.OrdinalIgnoreCase))
                host.Config.DismissedTargets.Add(removed.Path);
            host.Config.Save();
            host.OnConfigChanged(false, false);
            return Results.Ok(new { removed = removed.Name });
        });

        // ------------------------------------------------------------------ Drag-and-Drop Identification
        api.MapPost("/drop/identify", (DropIdentifyRequest req) =>
        {
            var items = FileIdentification.IdentifyAll(req.Paths ?? [])
                .Select(id => new
                {
                    path = id.Path,
                    kind = id.Kind.ToString(),
                    reason = id.Reason,
                    companions = id.Companions,
                    innerPath = id.InnerPath,
                    inContainer = id.InContainer,
                })
                .ToList();
            return Results.Ok(new { items });
        });

        // ------------------------------------------------------------------ Mods
        api.MapGet("/mods", (StudioHost host) =>
        {
            var lib = host.Studio.Library;
            var installStatus = host.ComputeInstallStatus();
            var plan = host.Studio.PlanDeploy();
            var mods = lib.Mods.Select((m, idx) => SerializeMod(m, idx, host.Config.ModRoot, plan)).ToList();
            return Results.Ok(new
            {
                libraryRoot = lib.Root,
                workingMod = host.Config.ModRoot,
                listProblem = lib.ListProblem,
                installStatus,
                mods,
            });
        });

        api.MapPost("/mods", (ModCreateRequest req, StudioHost host, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Name))
                return Results.BadRequest(new { error = "Mod name is required." });
            var mod = host.Studio.Library.Create(req.Name.Trim());
            host.Config.ModRoot = mod.Folder;
            host.Config.Save();
            bus.Publish("mods.changed", new { reason = "created", mod = mod.Name });
            host.PublishInstallState();
            return Results.Ok(SerializeMod(mod, host.Studio.Library.Mods.IndexOf(mod), host.Config.ModRoot, null));
        });

        api.MapPost("/mods/inspect", (ModInspectRequest req, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(req.Path))
                return Results.BadRequest(new { error = "Path is required." });
            using var pkg = ModInspector.Open(req.Path);
            var variants = pkg.Variants.Select(v =>
            {
                var findings = ModInspector.Check(host.Studio, v);
                return new
                {
                    name = v.Name,
                    fileCount = v.Files.Count,
                    exefsCount = v.ExefsFiles.Count,
                    files = v.Files.Take(200).ToList(),
                    findings = findings.Select(f => new
                    {
                        level = f.LevelText,
                        text = f.Text,
                        file = f.File,
                        fix = f.Fix?.ToString(),
                    }).ToList(),
                };
            }).ToList();

            return Results.Ok(new
            {
                source = pkg.Source,
                suggestedName = pkg.SuggestedName,
                findings = pkg.Findings.Select(f => new { level = f.LevelText, text = f.Text, file = f.File, fix = f.Fix?.ToString() }).ToList(),
                variants,
            });
        });

        api.MapPost("/mods/import", (ModImportRequest req, StudioHost host, JobManager jobs, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Path))
                return Results.BadRequest(new { error = "Path is required." });

            var job = jobs.Start("mod.import", $"Import {Path.GetFileName(req.Path)}", (progress, ct) => Task.Run<object?>(() =>
            {
                progress(0.1, "Inspecting package...");
                using var pkg = ModInspector.Open(req.Path);
                ct.ThrowIfCancellationRequested();
                var variant = string.IsNullOrWhiteSpace(req.Variant)
                    ? pkg.Variants.FirstOrDefault()
                    : pkg.Variants.FirstOrDefault(v => v.Name.Equals(req.Variant, StringComparison.OrdinalIgnoreCase));
                if (variant == null) throw new InvalidDataException("No installable mod files found in that package.");

                progress(0.4, "Checking files and fixes...");
                var findings = ModInspector.Check(host.Studio, variant);
                var fixes = (req.ApplyFixes ?? true) ? findings.Where(f => f.Fix != null).ToList() : [];
                string modName = string.IsNullOrWhiteSpace(req.Name) ? pkg.SuggestedName : req.Name.Trim();

                progress(0.7, $"Importing '{modName}'...");
                var (mod, notes) = ModInspector.Import(host.Studio, pkg, variant, modName, fixes);
                bus.Publish("mods.changed", new { reason = "imported", mod = mod.Name });
                host.PublishInstallState();
                return new { mod = mod.Name, folder = mod.Folder, notes };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        api.MapPatch("/mods/{id}", (string id, ModPatchRequest patch, StudioHost host, EventBus bus) =>
        {
            var lib = host.Studio.Library;
            var mod = lib.Get(id);
            if (patch.Enabled is { } on)
                lib.SetEnabled([mod.Name], on);
            if (!string.IsNullOrWhiteSpace(patch.Name) && !patch.Name.Equals(mod.Name, StringComparison.Ordinal))
            {
                bool wasWorking = PathsEqual.Same(host.Config.ModRoot, mod.Folder);
                mod = lib.Rename(mod, patch.Name.Trim());
                if (wasWorking) { host.Config.ModRoot = mod.Folder; host.Config.Save(); }
            }
            bus.Publish("mods.changed", new { reason = "updated", mod = mod.Name });
            host.PublishInstallState();
            return Results.Ok(SerializeMod(mod, lib.Mods.IndexOf(mod), host.Config.ModRoot, null));
        });

        api.MapPut("/mods/order", (ModOrderRequest req, StudioHost host, EventBus bus) =>
        {
            var lib = host.Studio.Library;
            if (req.Order is { Length: > 0 })
            {
                for (int i = 0; i < req.Order.Length; i++)
                {
                    var m = lib.Mods.FirstOrDefault(x => x.Name.Equals(req.Order[i], StringComparison.OrdinalIgnoreCase));
                    if (m != null) lib.Move(m, i);
                }
            }
            else if (!string.IsNullOrWhiteSpace(req.Id) && req.NewIndex is { } idx)
            {
                lib.Move(lib.Get(req.Id), idx);
            }
            else
            {
                return Results.BadRequest(new { error = "Provide either { order: string[] } or { id, newIndex }." });
            }
            bus.Publish("mods.changed", new { reason = "reordered" });
            host.PublishInstallState();
            return Results.Ok(new { order = lib.Mods.Select(m => m.Name).ToList() });
        });

        api.MapPost("/mods/{id}/working", (string id, StudioHost host, EventBus bus) =>
        {
            var mod = host.Studio.Library.Get(id);
            host.Config.ModRoot = mod.Folder;
            host.Config.Save();
            bus.Publish("config.changed", new { workingMod = mod.Name });
            bus.Publish("mods.changed", new { reason = "working_changed", mod = mod.Name });
            return Results.Ok(new { workingMod = mod.Name, folder = mod.Folder });
        });

        api.MapPut("/mods/working", (ModWorkingRequest req, StudioHost host, EventBus bus) =>
        {
            string? target = req.ModId ?? req.Id;
            if (string.IsNullOrWhiteSpace(target))
            {
                host.Config.ModRoot = null;
                host.Config.Save();
                bus.Publish("config.changed", new { workingMod = (string?)null });
                return Results.Ok(new { workingMod = (string?)null });
            }
            var mod = host.Studio.Library.Get(target);
            host.Config.ModRoot = mod.Folder;
            host.Config.Save();
            bus.Publish("config.changed", new { workingMod = mod.Name });
            bus.Publish("mods.changed", new { reason = "working_changed", mod = mod.Name });
            return Results.Ok(new { workingMod = mod.Name, folder = mod.Folder });
        });

        api.MapDelete("/mods/{id}", (string id, StudioHost host, EventBus bus) =>
        {
            var lib = host.Studio.Library;
            var mod = lib.Get(id);
            var outcome = ModUndo.Stash(lib, mod, clear: false, host.Config.ModRoot);
            if (outcome.Stash == null)
                return Results.Conflict(new { error = outcome.Failure ?? "Could not remove mod." });

            if (outcome.Stash.WasWorking)
            {
                host.Config.ModRoot = null;
                host.Config.Save();
            }
            string undoToken = host.RegisterUndo(outcome.Stash);
            bus.Publish("mods.changed", new { reason = "removed", mod = mod.Name });
            bus.Publish("toast", new { tone = "info", text = $"Removed '{mod.Name}'.", undoToken });
            host.PublishInstallState();
            return Results.Ok(new { removed = mod.Name, undoToken });
        });

        api.MapPost("/mods/undo/{token}", (string token, StudioHost host, EventBus bus) =>
        {
            if (!host.TryTakeUndo(token, out var stashed) || stashed == null)
                return Results.NotFound(new { error = "Undo token expired or not found." });
            var restored = ModUndo.Restore(host.Studio.Library, stashed);
            if (stashed.WasWorking)
            {
                host.Config.ModRoot = restored.Folder;
                host.Config.Save();
            }
            bus.Publish("mods.changed", new { reason = "restored", mod = restored.Name });
            host.PublishInstallState();
            return Results.Ok(new { restored = restored.Name });
        });

        // ------------------------------------------------------------------ Install
        api.MapGet("/install/status", (StudioHost host) => Results.Ok(host.ComputeInstallStatus()));

        api.MapGet("/install/plan", (StudioHost host) =>
        {
            var plan = host.Studio.PlanDeploy();
            var decisions = plan.Decisions.All.Select(d => new
            {
                resource = d.Resource,
                what = d.What,
                kind = d.Kind.ToString(),
                outcome = d.Outcome.ToString(),
                winner = d.Winner?.Name,
                mods = d.Mods.Select(m => m.Name).ToList(),
                reason = d.Reason,
                warning = d.Warning,
                needsAttention = d.NeedsAttention,
                losses = d.Losses.Select(l => new { mod = l.Mod, what = l.What, to = l.To }).ToList(),
            }).ToList();
            return Results.Ok(new
            {
                inputKey = plan.InputKey,
                warnings = plan.Warnings,
                decisions,
            });
        });

        api.MapPost("/install", (InstallRequest? req, StudioHost host, JobManager jobs) =>
        {
            bool forceRestbl = req?.ForceSizeTable ?? true;
            var job = jobs.Start("install", "Install enabled mods", (progress, ct) => Task.Run<object?>(() =>
            {
                ct.ThrowIfCancellationRequested();
                progress(0.1, "Planning mod deploy...");
                var (plan, reports) = host.Studio.DeployAll(forceSizeTable: forceRestbl);
                progress(1.0, "Install complete.");
                return new
                {
                    warnings = plan.Warnings,
                    reports = reports.Select(r => new
                    {
                        target = r.Target.Name,
                        copied = r.Copied,
                        unchanged = r.Unchanged,
                        removed = r.Removed,
                        failed = r.Failed,
                        restblWritten = r.Restbl != null,
                    }).ToList(),
                };
            }, ct), cancellable: false);

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        // ------------------------------------------------------------------ Catalog
        api.MapGet("/catalog/status", (StudioHost host) => Results.Ok(host.CatalogState));

        api.MapPost("/catalog/load", (StudioHost host) =>
        {
            _ = host.EnsureCatalogLoadedAsync();
            return Results.Accepted("/api/v1/catalog/status", host.CatalogState);
        });

        api.MapGet("/catalog", async (string? q, string? kind, string? category, int? limit, bool? load, StudioHost host, CancellationToken ct) =>
        {
            if (host.Catalog == null && (load ?? true))
            {
                if (host.CatalogState.State == "unloaded")
                    _ = host.EnsureCatalogLoadedAsync(CancellationToken.None);
            }
            var cat = host.Catalog;
            if (cat == null)
            {
                return Results.Ok(new
                {
                    state = host.CatalogState,
                    entries = Array.Empty<object>(),
                });
            }

            CatalogKind? kindFilter = Enum.TryParse<CatalogKind>(kind, true, out var k) ? k : null;
            var scopedPool = cat.Entries.Where(e => kindFilter == null || e.Kind == kindFilter).ToList();
            var categories = scopedPool.Select(e => e.Category).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
            var slots = scopedPool.Where(e => e.Slot != EquipmentSlot.None).Select(e => e.Slot.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();

            IEnumerable<CatalogEntry> results = string.IsNullOrWhiteSpace(q)
                ? scopedPool
                : cat.Search(q, kindFilter);
            if (!string.IsNullOrWhiteSpace(category))
                results = results.Where(e => e.Category.Equals(category, StringComparison.OrdinalIgnoreCase));

            int cap = Math.Clamp(limit ?? 500, 1, 5000);
            var list = results.Take(cap).Select(e => new
            {
                id = e.Id,
                displayName = e.DisplayName,
                romfsPath = e.ModelPaths.FirstOrDefault() ?? $"Model/{e.Archive}.{e.ModelName}.bfres.zs",
                archive = e.Archive,
                modelName = e.ModelName,
                category = e.Category,
                kind = e.Kind.ToString(),
                slot = e.Slot == EquipmentSlot.None ? null : e.Slot.ToString(),
                boneCount = e.Bones,
                meshCount = e.Shapes,
                materialCount = e.Materials,
                actors = e.Actors,
            }).ToList();

            return Results.Ok(new
            {
                state = host.CatalogState,
                total = cat.Entries.Count,
                categories,
                slots,
                entries = list,
            });
        });

        // ------------------------------------------------------------------ 3D Preview & Binary Assets
        IResult HandlePreviewGlb(HttpContext ctx, StudioHost host, string? path, string? romfsPath, string? scope, string? mod, string? tunic, string? gauntlets, string? boots, int? detail, int? maxTexSize)
        {
            string? targetPath = path ?? romfsPath;
            if (string.IsNullOrWhiteSpace(targetPath))
                return Results.BadRequest(new { error = "Query parameter 'path' (or 'romfsPath') is required." });

            var (etag, built) = host.GetOrBuildPreviewGlb(
                targetPath,
                scope ?? "game",
                mod,
                tunic,
                gauntlets,
                boots,
                detail ?? 0,
                maxTexSize ?? 0);

            if (ctx.Request.Headers.IfNoneMatch.Contains(etag))
                return Results.StatusCode(StatusCodes.Status304NotModified);

            ctx.Response.Headers.ETag = etag;
            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(built.GlbBytes, "model/gltf-binary");
        }

        api.MapGet("/preview/model", HandlePreviewGlb);
        api.MapGet("/preview/model.glb", HandlePreviewGlb);

        IResult HandlePreviewMeta(StudioHost host, string? path, string? romfsPath, string? scope, string? mod, string? tunic, string? gauntlets, string? boots, int? detail)
        {
            string? targetPath = path ?? romfsPath;
            if (string.IsNullOrWhiteSpace(targetPath))
                return Results.BadRequest(new { error = "Query parameter 'path' (or 'romfsPath') is required." });

            var (model, tex, hiddenMaterials, _) = host.LoadPreviewContext(
                targetPath,
                scope ?? "game",
                mod,
                tunic,
                gauntlets,
                boots,
                detail ?? 0);
            var meta = GltfPreviewBuilder.BuildMeta(model, tex, detail ?? 0, hiddenMaterials);
            return Results.Ok(meta);
        }

        api.MapGet("/preview/model/meta", HandlePreviewMeta);
        api.MapGet("/models/info", HandlePreviewMeta);

        IResult HandlePreviewTexture(HttpContext ctx, StudioHost host, string? name, string? scope, string? mod, int? maxSize)
        {
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "Query parameter 'name' is required." });

            var (decoded, isRedMask) = host.DecodePreviewTexture(name, scope ?? "game", mod);
            var (w, h, rgba) = ImageCodec.DownscaleIfNeeded(decoded.Width, decoded.Height, decoded.Rgba, maxSize ?? 0);
            byte[] png = ImageCodec.EncodePng(w, h, rgba);
            ctx.Response.Headers["X-Oms-Srgb"] = decoded.Srgb ? "true" : "false";
            ctx.Response.Headers["X-Oms-Red-Mask"] = isRedMask ? "true" : "false";
            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(png, "image/png");
        }

        api.MapGet("/preview/texture", HandlePreviewTexture);
        api.MapGet("/preview/texture.png", HandlePreviewTexture);
    }

    static async Task WriteSse(HttpResponse res, long id, string type, object payload, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(payload, Json);
        await res.WriteAsync($"id: {id}\nevent: {type}\ndata: {json}\n\n", ct);
    }

    static object SerializeConfig(StudioConfig cfg) => new
    {
        gameNup = cfg.GameNup,
        gameRomfs = cfg.GameRomfs,
        modLibrary = cfg.ModLibrary,
        modRoot = cfg.ModRoot,
        dataRoot = cfg.DataRoot,
        blenderExe = cfg.BlenderExe,
        version = cfg.Version,
        theme = cfg.DarkMode ? "dark" : "hyrule",
        hyruleStyle = cfg.HyruleStyle,
        darkMode = cfg.DarkMode,
        studioLook = cfg.StudioLookStyle,
        studioLookStyle = cfg.StudioLookStyle,
        light3d = cfg.Light3D,
        previewTextured = cfg.PreviewTextured,
        previewSkeleton = cfg.PreviewSkeleton,
        welcomeSeen = cfg.WelcomeSeen,
        autoRestbl = cfg.AutoRestbl,
        autoRecompress = cfg.AutoRecompress,
        panelWidths = cfg.PanelWidths,
        uiFolds = cfg.UiFolds,
        loadProblem = cfg.LoadProblem,
    };

    static object SerializeTarget(DeployTarget t, int index) => new
    {
        index,
        name = t.Name,
        path = t.Path,
        layout = t.Layout.ToString(),
        enabled = t.Enabled,
        autoAdded = t.AutoAdded,
    };

    static object SerializeMod(LibraryMod m, int order, string? workingModRoot, DeployPlan? plan)
    {
        var facts = m.Facts;
        var modelChoices = ModModelChoices.For(facts.Files.Select(f => f.RomfsPath))
            .Select(c => new
            {
                romfsPath = c.RomfsPath,
                name = c.Name,
                kind = c.Kind.ToString(),
                age = c.Age,
            })
            .ToList();

        var clashes = plan == null
            ? []
            : plan.Decisions.Involving(m.Name)
                .Where(d => d.NeedsAttention || d.Losses.Count > 0)
                .Select(d => new
                {
                    resource = d.Resource,
                    what = d.What,
                    outcome = d.Outcome.ToString(),
                    winner = d.Winner?.Name,
                    reason = d.Reason,
                })
                .ToList<object>();

        return new
        {
            id = m.Name,
            name = string.IsNullOrWhiteSpace(m.Info.Name) ? m.Name : m.Info.Name,
            folder = m.Folder,
            enabled = m.Enabled,
            isImported = m.IsImported,
            order,
            isWorking = PathsEqual.Same(workingModRoot, m.Folder),
            summary = m.Info.Description ?? "",
            author = m.Info.Author,
            version = m.Info.Version,
            targetCharacter = m.Info.TargetCharacter,
            fileCount = facts.Files.Count,
            codePatchCount = facts.CodePatchCount,
            modelChoices,
            clashes,
        };
    }
}
