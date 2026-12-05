using System.Security.Cryptography;
using System.Text;
using OotModStudio.Dialogue;
using OotModStudio.Dialogue.TextBox;
using OotModStudio.Mods;
using OotModStudio.Platform;
using OotModStudio.Restbl;
using OotModStudio.Schedule;
using OotModStudio.Server.Services;
using OotModStudio.Sound;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Server.Endpoints;

public static class M3Endpoints
{
    public sealed record AudioReplaceReq(string Cue, string? SourceFile, string? SourceCue, string? Mod);
    public sealed record AudioRestoreReq(string Cue, string? Mod);
    public sealed record VoiceSwapPlanReq(string SourceId, string Target, string? Lang);
    public sealed record VoiceSwapApplyReq(string SourceId, string Target, string? Mod, string? Lang);
    public sealed record VoiceSwapRemoveReq(string Target, string? Mod);

    public sealed record ScheduleEditReq(string Action, int Table, int? StartMinute, int? Minutes, int? StepIndex, string Animation);
    public sealed record ScheduleSaveReq(string? Mod);

    public sealed record DialogueReplaceReq(
        string Query,
        string Replacement,
        bool? Quoted,
        bool? MatchCase,
        bool? WholeWord,
        string? Lang,
        string? Mod,
        bool? DryRun,
        string[]? Ids);

    public static void MapM3(WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        // ==================================================================
        // 1. AUDIO & VOICE SWAP
        // ==================================================================

        api.MapGet("/audio/banks", (string? mod, StudioHost host) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to read audio banks." });

            var cat = host.GetAudioCatalog();
            string? modRoot = ResolveModRootOrNull(host, mod);
            var choices = AudioChoiceSet.Load(modRoot);

            var banks = cat.Entries
                .GroupBy(e => (e.Category, e.Group))
                .Select(g =>
                {
                    string id = $"{g.Key.Category}:{g.Key.Group}";
                    int modCount = g.Count(e => choices.Sounds.TryGetValue(e.Cue, out var c) && !c.Pick.IsOriginal);
                    return new
                    {
                        id,
                        name = g.Key.Group,
                        category = g.Key.Category.ToString(),
                        group = g.Key.Group,
                        cueCount = g.Count(),
                        modifiedCount = modCount,
                    };
                })
                .OrderBy(b => b.category)
                .ThenBy(b => b.name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Results.Ok(new
            {
                categories = Enum.GetNames<AudioCategory>(),
                totalCues = cat.Entries.Count,
                banks,
            });
        });

        api.MapGet("/audio/cues", (string? bank, string? category, string? q, string? mod, int? limit, StudioHost host) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to read audio cues." });

            var cat = host.GetAudioCatalog();
            string? modRoot = ResolveModRootOrNull(host, mod);
            var choices = AudioChoiceSet.Load(modRoot);

            IEnumerable<AudioEntry> query = cat.Entries;

            if (!string.IsNullOrWhiteSpace(bank))
            {
                int colon = bank.IndexOf(':');
                if (colon > 0 && Enum.TryParse<AudioCategory>(bank[..colon], true, out var bc))
                {
                    string grp = bank[(colon + 1)..];
                    query = query.Where(e => e.Category == bc && e.Group.Equals(grp, StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    query = query.Where(e => e.Group.Equals(bank, StringComparison.OrdinalIgnoreCase)
                        || e.Banks.Any(b => b.Contains(bank, StringComparison.OrdinalIgnoreCase)));
                }
            }

            if (!string.IsNullOrWhiteSpace(category) && Enum.TryParse<AudioCategory>(category, true, out var catFilter))
                query = query.Where(e => e.Category == catFilter);

            if (!string.IsNullOrWhiteSpace(q))
            {
                string term = q.Trim();
                query = query.Where(e =>
                    e.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || e.Cue.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || e.Group.Contains(term, StringComparison.OrdinalIgnoreCase));
            }

            var matched = query.ToList();
            int cap = Math.Clamp(limit ?? 500, 1, 2000);
            var cues = matched.Take(cap).Select(e =>
            {
                var pick = choices.Sounds.TryGetValue(e.Cue, out var c) ? c.Pick : AudioPick.Original;
                string pickType = pick.IsOriginal ? "original" : pick.Cue != null ? "cue" : "file";
                string? pickValue = pick.Cue ?? pick.File;
                return new
                {
                    cue = e.Cue,
                    name = e.Name,
                    category = e.Category.ToString(),
                    group = e.Group,
                    bank = e.Banks.FirstOrDefault() ?? "",
                    banks = e.Banks,
                    duration = Math.Round(e.Seconds, 3),
                    sampleRate = e.SampleRate,
                    channels = e.Channels,
                    loops = e.Loops,
                    streamed = e.Streamed,
                    kindText = e.KindText,
                    compatKey = e.CompatKey,
                    modified = !pick.IsOriginal,
                    pickType,
                    pickValue,
                };
            }).ToList();

            return Results.Ok(new
            {
                total = matched.Count,
                cues,
            });
        });

        IResult HandleAudioPreview(HttpContext ctx, StudioHost host, string? cue, string? bank, string? mod, bool? original)
        {
            if (string.IsNullOrWhiteSpace(cue))
                return Results.BadRequest(new { error = "Query parameter 'cue' is required." });
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to decode audio." });

            string? modRoot = (original ?? false) ? null : ResolveModRootOrNull(host, mod);
            byte[]? wav = null;

            var cat = host.GetAudioCatalog();
            if (cat.ByCue.TryGetValue(cue, out var entry))
            {
                wav = (original ?? false)
                    ? AudioSounds.Original(host.Studio, entry)
                    : AudioSounds.Slot(host.Studio, entry, modRoot);
            }
            wav ??= VoicePreview.Wav(host.Studio, cue, modRoot);

            if (wav == null || wav.Length <= 44)
                return Results.NotFound(new { error = $"Audio cue '{cue}' could not be decoded." });

            string etag = "\"" + Convert.ToHexString(SHA256.HashData(wav))[..16].ToLowerInvariant() + "\"";
            if (ctx.Request.Headers.IfNoneMatch.Contains(etag))
                return Results.StatusCode(StatusCodes.Status304NotModified);

            ctx.Response.Headers.ETag = etag;
            ctx.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.Bytes(wav, "audio/wav", enableRangeProcessing: true);
        }

        api.MapGet("/audio/preview.wav", HandleAudioPreview);
        api.MapGet("/audio/preview", HandleAudioPreview);

        api.MapPost("/audio/replace", (AudioReplaceReq req, StudioHost host, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Cue))
                return Results.BadRequest(new { error = "cue is required." });
            if (string.IsNullOrWhiteSpace(req.SourceFile) && string.IsNullOrWhiteSpace(req.SourceCue))
                return Results.BadRequest(new { error = "Either sourceFile or sourceCue is required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            var cat = host.GetAudioCatalog();
            if (!cat.ByCue.TryGetValue(req.Cue, out var slot))
                return Results.NotFound(new { error = $"Unknown audio cue '{req.Cue}'." });

            var model = new AudioEditorModel(cat, modTarget.Root);
            string pickType;
            string pickValue;
            if (!string.IsNullOrWhiteSpace(req.SourceCue))
            {
                if (!cat.ByCue.TryGetValue(req.SourceCue, out var src))
                    return Results.NotFound(new { error = $"Unknown source cue '{req.SourceCue}'." });
                if (!cat.Compatible(slot, src))
                    return Results.BadRequest(new { error = $"Incompatible audio format: slot is {slot.KindText}, source is {src.KindText}." });
                model.Choose(req.Cue, AudioPick.Of(req.SourceCue));
                pickType = "cue";
                pickValue = req.SourceCue;
            }
            else
            {
                string importedRel = model.Import(req.Cue, req.SourceFile!);
                pickType = "file";
                pickValue = importedRel;
            }

            var res = AudioWriter.Apply(host.Studio, model);
            bus.Publish("mods.changed", new { reason = "audio_replaced", mod = modTarget.Name, cue = req.Cue });
            host.PublishInstallState();

            return Results.Ok(new
            {
                cue = req.Cue,
                writtenCount = res.Written.Count,
                bankSizes = res.BankSizes,
                pickType,
                pickValue,
            });
        });

        api.MapPost("/audio/restore", (AudioRestoreReq req, StudioHost host, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Cue))
                return Results.BadRequest(new { error = "cue is required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            var cat = host.GetAudioCatalog();
            var model = new AudioEditorModel(cat, modTarget.Root);
            model.Reset(req.Cue);
            var res = AudioWriter.Apply(host.Studio, model);
            bus.Publish("mods.changed", new { reason = "audio_restored", mod = modTarget.Name, cue = req.Cue });
            host.PublishInstallState();

            return Results.Ok(new
            {
                cue = req.Cue,
                restored = true,
                writtenCount = res.Written.Count,
            });
        });

        api.MapGet("/audio/voice-swap/candidates", (string? lang, StudioHost host) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to list voice banks." });

            string language = string.IsNullOrWhiteSpace(lang) ? VoiceSwap.DefaultLanguage : lang;
            var van = host.Studio.Vanilla;
            var candidates = new List<object>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var path in van.Paths.Where(p => p.StartsWith("Sound/Resource/NV_", StringComparison.OrdinalIgnoreCase)
                                                   && p.EndsWith(".bars.zs", StringComparison.OrdinalIgnoreCase))
                                          .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string bankName = Path.GetFileName(path).Split('.')[0];
                // Skip non-selected language custom banks
                if (bankName.Contains("_Custom_", StringComparison.OrdinalIgnoreCase)
                    && !bankName.StartsWith($"NV_{language}_", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!seen.Add(bankName)) continue;

                string id = bankName;
                if (id.StartsWith($"NV_{language}_", StringComparison.OrdinalIgnoreCase))
                    id = id[($"NV_{language}_").Length..];
                else if (id.StartsWith("NV_", StringComparison.OrdinalIgnoreCase))
                    id = id[3..];

                if (VoiceSwap.VoiceBankFor(host.Studio, id, language) == null)
                    continue;

                candidates.Add(new
                {
                    id,
                    name = VoiceSwap.VoiceName(bankName),
                    bankName,
                    bankPath = path,
                    how = bankName.Contains("_Custom_", StringComparison.OrdinalIgnoreCase) ? $"{language} custom voice bank" : "NPC voice bank",
                });
            }

            return Results.Ok(new
            {
                targets = new[] { "Player_Adult", "Player_Child" },
                languages = new[] { "USen", "JPja", "EUfr", "EUde", "EUes", "EUit" },
                candidates,
            });
        });

        api.MapPost("/audio/voice-swap/plan", (VoiceSwapPlanReq req, StudioHost host) =>
        {
            if (string.IsNullOrWhiteSpace(req.SourceId) || string.IsNullOrWhiteSpace(req.Target))
                return Results.BadRequest(new { error = "sourceId and target are required." });

            string lang = string.IsNullOrWhiteSpace(req.Lang) ? VoiceSwap.DefaultLanguage : req.Lang;
            var plan = VoiceSwap.Plan(host.Studio, req.SourceId, req.Target, lang);
            return Results.Ok(new
            {
                target = plan.Target,
                barsPath = plan.BarsPath,
                bankName = plan.Bank.Name,
                summary = plan.Summary(),
                replacedCount = plan.Replaced.Count(),
                totalCount = plan.Cues.Count,
                notes = plan.Notes,
                cues = plan.Cues.Select(c => new
                {
                    cue = c.Cue,
                    family = c.Family,
                    group = c.Group,
                    seconds = Math.Round(c.Seconds, 3),
                    sourceClip = c.Source?.Name,
                    sourceSeconds = c.Source != null ? Math.Round(c.Source.Seconds, 3) : (double?)null,
                    reason = c.Reason,
                }).ToList(),
            });
        });

        api.MapPost("/audio/voice-swap/apply", (VoiceSwapApplyReq req, StudioHost host, JobManager jobs, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.SourceId) || string.IsNullOrWhiteSpace(req.Target))
                return Results.BadRequest(new { error = "sourceId and target are required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            string lang = string.IsNullOrWhiteSpace(req.Lang) ? VoiceSwap.DefaultLanguage : req.Lang;

            var job = jobs.Start("voice.swap", $"Voice swap {req.SourceId} → {req.Target}", (progress, ct) => Task.Run<object?>(() =>
            {
                progress(0.2, "Planning voice cue mapping...");
                var plan = VoiceSwap.Plan(host.Studio, req.SourceId, req.Target, lang);
                ct.ThrowIfCancellationRequested();
                progress(0.55, $"Writing {plan.Replaced.Count()} voice cues...");
                string modRomfs = Path.Combine(modTarget.Root, "romfs");
                VoiceSwapResult res;
                using (var writing = ModWrites.Open(host.Studio, modTarget, "the voice swap"))
                {
                    res = VoiceSwap.Apply(host.Studio, plan, modRomfs);
                    writing.Commit();
                }
                progress(0.9, "Verifying written bank & streams...");
                var problems = VoiceSwap.Check(host.Studio, plan, modRomfs);
                bus.Publish("mods.changed", new { reason = "voice_swapped", mod = modTarget.Name });
                host.PublishInstallState();
                return new
                {
                    replaced = res.Replaced,
                    barsSize = res.BarsSize,
                    writtenCount = res.Written.Count,
                    removedCount = res.Removed.Count,
                    problems,
                    summary = plan.Summary(),
                };
            }, ct));

            return Results.Accepted($"/api/v1/jobs/{job.JobId}", new { jobId = job.JobId });
        });

        api.MapPost("/audio/voice-swap/remove", (VoiceSwapRemoveReq req, StudioHost host, EventBus bus) =>
        {
            if (string.IsNullOrWhiteSpace(req.Target))
                return Results.BadRequest(new { error = "target is required." });

            var modTarget = ResolveModTarget(host, req.Mod);
            string modRomfs = Path.Combine(modTarget.Root, "romfs");
            List<string> removed;
            using (var writing = ModWrites.Open(host.Studio, modTarget, "the voice revert"))
            {
                removed = VoiceSwap.Revert(host.Studio, modRomfs, req.Target);
                writing.Commit();
            }
            bus.Publish("mods.changed", new { reason = "voice_reverted", mod = modTarget.Name });
            host.PublishInstallState();
            return Results.Ok(new { removed, target = req.Target });
        });

        // ==================================================================
        // 2. SCHEDULES
        // ==================================================================

        api.MapGet("/schedules", async (bool? all, string? mod, StudioHost host) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to read NPC schedules." });

            var session = await host.GetScheduleSessionAsync();
            await session.Places.LoadAsync();
            var placesSnap = session.Places.Get();
            bool includeAll = all ?? false;

            var items = session.All
                .Where(s => includeAll || (!s.InPack && s.HasClock))
                .Select(s =>
                {
                    var placements = placesSnap.Of(s.Character);
                    string? region = placements.Select(p => PeopleNames.Region(p.Scene)).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
                    return new
                    {
                        name = s.Name,
                        character = s.Character,
                        friendlyName = PeopleNames.Of(s),
                        region,
                        inPack = s.InPack,
                        hasClock = s.HasClock,
                        tableCount = s.Tables.Count,
                        stepCount = s.StepCount,
                        readFromMod = s.ReadFromMod,
                        dirty = session.Dirty.Any(d => d.Name.Equals(s.Name, StringComparison.Ordinal)),
                    };
                })
                .OrderBy(x => x.friendlyName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return Results.Ok(new
            {
                loaded = session.Loaded,
                modRoot = session.ModRoot,
                canUndo = session.CanUndo,
                canRedo = session.CanRedo,
                undoLabel = session.UndoLabel,
                redoLabel = session.RedoLabel,
                hasUnsaved = session.Dirty.Count > 0,
                schedules = items,
            });
        });

        api.MapGet("/schedules/{npc}", async (string npc, string? mod, StudioHost host) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to read NPC schedules." });

            var session = await host.GetScheduleSessionAsync();
            await session.Places.LoadAsync();
            var placesSnap = session.Places.Get();
            var s = session.Find(npc)
                ?? session.All.FirstOrDefault(x => x.Name.Equals(npc, StringComparison.OrdinalIgnoreCase)
                                                || x.Character.Equals(npc, StringComparison.OrdinalIgnoreCase));
            if (s == null)
                return Results.NotFound(new { error = $"No schedule found for '{npc}'." });

            var npcPlacements = placesSnap.Of(s.Character);
            var locationSlots = LocationSlots.Of(s, npcPlacements)
                .Select(sl => new
                {
                    key = sl.Key,
                    location = sl.Location,
                    title = sl.Title,
                    tables = sl.Tables,
                    everywhere = sl.Everywhere,
                })
                .ToList();

            var tables = s.Tables.Select(t =>
            {
                var segs = Timeline.Segments(t).Select(seg => new
                {
                    index = seg.Entry.Index,
                    startMinute = seg.Start,
                    endMinute = seg.End,
                    startClock = ScheduleEntry.Clock(seg.Start),
                    endClock = ScheduleEntry.Clock(seg.End),
                    action = seg.Entry.Action,
                    animation = seg.Entry.Animation,
                    arrivalAS = seg.Entry.ArrivalAS,
                    waitArrivalAS = seg.Entry.WaitArrivalAS,
                    movingAS = seg.Entry.MovingAS,
                    emotion = seg.Entry.Emotion,
                    where = s.Placements.FirstOrDefault()?.Where(seg.Entry),
                }).ToList();

                var events = t.Events.Select(ev => new
                {
                    type = ev.Type,
                    eventName = ev.EventName,
                    talkEvent = ev.TalkEvent,
                    nearEvent = ev.NearEvent,
                    isGathering = ev.IsGathering,
                }).ToList();

                return new
                {
                    index = t.Index,
                    key = t.Key,
                    label = t.Label,
                    friendlyLabel = t.FriendlyLabel,
                    condition = t.Condition,
                    reverse = t.Reverse,
                    segments = segs,
                    events,
                };
            }).ToList();

            var placements = npcPlacements.Select(p => new
            {
                scene = p.Scene,
                region = PeopleNames.Region(p.Scene),
                x = p.X,
                y = p.Y,
                z = p.Z,
                moveRadius = p.MoveRadius,
                anchors = p.Anchors.Select(a => new { name = a.Name ?? a.Actor, x = a.X, y = a.Y, z = a.Z }).ToList(),
            }).ToList();

            var sequences = new List<object>();
            try
            {
                var anims = ScheduleAnimations.For(host.Studio, s.Character, ResolveModRootOrNull(host, mod));
                foreach (var seqName in anims.SequenceNames.Take(100))
                {
                    sequences.Add(new
                    {
                        name = seqName,
                        clips = anims.SequenceClips(seqName).Select(c => c.Clip).Distinct(StringComparer.Ordinal).ToList(),
                    });
                }
            }
            catch { }

            // Character's dialogue lines from USen store (fast lookup of EventFlowMsg/<Character>.msbt)
            var lines = new List<object>();
            try
            {
                var store = DialogueStore.Load(host.Studio, DialogueStore.DefaultLanguage, ResolveModRootOrNull(host, mod));
                string file = $"EventFlowMsg/{s.Character}.msbt";
                if (store.HasFile(file))
                {
                    foreach (var l in store.Lines(file).Take(200))
                    {
                        if (TextLayerImport.IsNamePlate(l.File, l.Label)) continue;
                        lines.Add(new
                        {
                            id = l.Reference,
                            file = l.File,
                            label = l.Label,
                            situation = "Everyday",
                            detail = "Everyday",
                            markup = l.Markup,
                            plainText = l.PlainText,
                            gameMarkup = l.GameMarkup,
                            fromMod = l.Origin?.Mod,
                        });
                    }
                }
            }
            catch { }

            return Results.Ok(new
            {
                name = s.Name,
                character = s.Character,
                friendlyName = PeopleNames.Of(s),
                romfsPath = s.RomfsPath,
                inPack = s.InPack,
                readFromMod = s.ReadFromMod,
                dirty = session.Dirty.Any(d => d.Name.Equals(s.Name, StringComparison.Ordinal)),
                tables,
                placements,
                locationSlots,
                sequences,
                lines,
            });
        });

        api.MapPost("/schedules/{npc}/edit", async (string npc, ScheduleEditReq req, StudioHost host) =>
        {
            var session = await host.GetScheduleSessionAsync();
            var s = session.Find(npc)
                ?? session.All.FirstOrDefault(x => x.Name.Equals(npc, StringComparison.OrdinalIgnoreCase)
                                                || x.Character.Equals(npc, StringComparison.OrdinalIgnoreCase));
            if (s == null)
                return Results.NotFound(new { error = $"No schedule found for '{npc}'." });

            EditOutcome outcome;
            if (req.Action.Equals("insert", StringComparison.OrdinalIgnoreCase))
            {
                outcome = session.Insert(s, req.Table, req.StartMinute ?? 480, req.Minutes ?? 60, req.Animation);
            }
            else if (req.Action.Equals("replace", StringComparison.OrdinalIgnoreCase))
            {
                var table = s.Tables.FirstOrDefault(t => t.Index == req.Table);
                if (table == null) return Results.NotFound(new { error = $"Table {req.Table} not found." });
                var segs = Timeline.Segments(table);
                var seg = segs.FirstOrDefault(x => x.Entry.Index == (req.StepIndex ?? 0)) ?? segs.FirstOrDefault();
                if (seg == null) return Results.NotFound(new { error = "Step not found." });
                outcome = session.ChangeAnimation(StepKey.Of(s, seg), req.Animation);
            }
            else
            {
                return Results.BadRequest(new { error = "action must be 'insert' or 'replace'." });
            }

            return Results.Ok(new
            {
                ok = outcome.Ok,
                label = outcome.Label,
                errors = outcome.Result.Errors,
                warnings = outcome.Result.Warnings,
                canUndo = session.CanUndo,
                canRedo = session.CanRedo,
                undoLabel = session.UndoLabel,
            });
        });

        api.MapPost("/schedules/refresh", async (StudioHost host) =>
        {
            var session = await host.GetScheduleSessionAsync(forceRefresh: true);
            return Results.Ok(new { count = session.All.Count, refreshed = true });
        });

        api.MapPost("/schedules/save", async (ScheduleSaveReq? req, StudioHost host, EventBus bus) =>
        {
            var modTarget = ResolveModTarget(host, req?.Mod);
            var session = await host.GetScheduleSessionAsync();
            var report = session.Write(modTarget);
            if (!report.Nothing)
            {
                bus.Publish("mods.changed", new { reason = "schedules_saved", mod = modTarget.Name });
                host.PublishInstallState();
            }
            return Results.Ok(new
            {
                written = report.Written.ToList(),
                refused = report.Refused.Select(r => new { schedule = r.Schedule, why = r.Why }).ToList(),
                lines = report.Lines(),
            });
        });

        api.MapPost("/schedules/undo", async (StudioHost host) =>
        {
            var session = await host.GetScheduleSessionAsync();
            var ch = session.Undo();
            return Results.Ok(new
            {
                ok = ch != null,
                label = ch?.Label,
                canUndo = session.CanUndo,
                canRedo = session.CanRedo,
                undoLabel = session.UndoLabel,
                redoLabel = session.RedoLabel,
            });
        });

        api.MapPost("/schedules/redo", async (StudioHost host) =>
        {
            var session = await host.GetScheduleSessionAsync();
            var ch = session.Redo();
            return Results.Ok(new
            {
                ok = ch != null,
                label = ch?.Label,
                canUndo = session.CanUndo,
                canRedo = session.CanRedo,
                undoLabel = session.UndoLabel,
                redoLabel = session.RedoLabel,
            });
        });

        // ==================================================================
        // 3. DIALOGUE & TEXTBOX PREVIEW
        // ==================================================================

        api.MapGet("/dialogue/search", (string? q, bool? quoted, bool? matchCase, bool? wholeWord, string? lang, string? mod, int? limit, StudioHost host) =>
        {
            if (host.Studio.Vanilla == null)
                return Results.Conflict(new { error = "Game dump is required to search dialogue." });

            string language = string.IsNullOrWhiteSpace(lang) ? DialogueStore.DefaultLanguage : lang;
            var languages = DialogueStore.Languages(host.Studio);
            string? modRoot = ResolveModRootOrNull(host, mod);
            var store = DialogueStore.Load(host.Studio, language, modRoot);

            string rawQ = q ?? "";
            string term = (quoted ?? false) ? DialogueSearch.Term($"\"{rawQ.Trim('"', '“', '”')}\"") : DialogueSearch.Term(rawQ);
            if (string.IsNullOrEmpty(term))
            {
                return Results.Ok(new
                {
                    query = rawQ,
                    term,
                    language,
                    totalHits = 0,
                    languages,
                    hits = Array.Empty<object>(),
                });
            }

            var lines = new AllDialogueLines(store, null, modRoot);
            var search = new DialogueSearch(lines);
            var hits = search.Find(term, new SearchOptions(matchCase ?? false, wholeWord ?? false, SearchText.Shown));
            int cap = Math.Clamp(limit ?? 200, 1, 1000);

            return Results.Ok(new
            {
                query = rawQ,
                term,
                language,
                totalHits = hits.Count,
                languages,
                hits = hits.Take(cap).Select(h => new
                {
                    id = h.Line.Id,
                    file = h.Line.File,
                    label = h.Line.Label,
                    character = h.Line.Character,
                    characterName = string.IsNullOrWhiteSpace(h.Line.Character) ? "No speaker" : PeopleNames.Name(h.Line.Character),
                    situation = h.Line.Situation.ToString(),
                    detail = h.Line.Detail,
                    markup = h.Line.Markup,
                    plainText = MsbtMarkup.PlainText(MsbtMarkup.FromMarkup(h.Line.Markup)),
                    gameMarkup = h.Line.GameMarkup,
                    fromMod = h.Line.FromMod,
                    bySwap = h.Line.BySwap,
                    ranges = h.Ranges.Select(r => new { start = r.Start, length = r.Length }).ToList(),
                }).ToList(),
            });
        });

        api.MapPost("/dialogue/replace", async (DialogueReplaceReq req, StudioHost host, EventBus bus, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(req.Query))
                return Results.BadRequest(new { error = "query is required." });

            string language = string.IsNullOrWhiteSpace(req.Lang) ? DialogueStore.DefaultLanguage : req.Lang;
            string? modRoot = ResolveModRootOrNull(host, req.Mod);
            bool dryRun = req.DryRun ?? true;
            if (!dryRun && string.IsNullOrWhiteSpace(modRoot))
                return Results.Conflict(new { error = "Pick a working mod first before applying dialogue replacements." });

            var store = DialogueStore.Load(host.Studio, language, modRoot);
            TextFit? fit = null;
            try { fit = TextFit.For(await host.GetTextBoxAssetsAsync(ct)); } catch { }

            string term = (req.Quoted ?? false) ? DialogueSearch.Term($"\"{req.Query.Trim('"', '“', '”')}\"") : DialogueSearch.Term(req.Query);
            var lines = new AllDialogueLines(store, null, modRoot);
            var search = new DialogueSearch(lines, fit);
            var hits = search.Find(term, new SearchOptions(req.MatchCase ?? false, req.WholeWord ?? false, SearchText.Shown));
            if (req.Ids is { Length: > 0 })
            {
                var allowed = new HashSet<string>(req.Ids, StringComparer.OrdinalIgnoreCase);
                hits = hits.Where(h => allowed.Contains(h.Line.Id)).ToList();
            }

            var previews = search.Preview(hits, req.Replacement ?? "");
            int replacedCount = 0;
            string? writtenFile = null;

            if (!dryRun)
            {
                foreach (var p in previews.Where(x => x.After != null && x.Skipped == null))
                {
                    if (store.Find(p.Line.File, p.Line.Label) is { } line)
                    {
                        store.SetMarkup(line, p.After!);
                        replacedCount++;
                    }
                }
                if (replacedCount > 0 && modRoot != null)
                {
                    var written = store.Write(host.Studio, modRoot);
                    writtenFile = written?.File;
                    bus.Publish("mods.changed", new { reason = "dialogue_replaced", mod = Path.GetFileName(modRoot) });
                    host.PublishInstallState();
                }
            }

            return Results.Ok(new
            {
                dryRun,
                matchCount = previews.Count,
                replacedCount = dryRun ? previews.Count(p => p.After != null && p.Skipped == null) : replacedCount,
                overflowCount = previews.Count(p => p.Overflows),
                writtenFile,
                previews = previews.Take(200).Select(p => new
                {
                    id = p.Line.Id,
                    file = p.Line.File,
                    label = p.Line.Label,
                    character = p.Line.Character,
                    before = p.Before,
                    after = p.After,
                    overflows = p.Overflows,
                    fitProblems = p.FitProblems,
                    skipped = p.Skipped,
                }).ToList(),
            });
        });

        api.MapGet("/dialogue/font/{face}", (string face, HttpContext ctx, StudioHost host) =>
        {
            var van = host.Studio.Vanilla ?? throw new InvalidOperationException("Game dump is required for game fonts.");
            string safeFace = Path.GetFileName(face);
            if (safeFace.EndsWith(".otf", StringComparison.OrdinalIgnoreCase) || safeFace.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase))
                safeFace = safeFace[..^4];
            string otfPath = $"{TextBoxAssets.FontFolder}{safeFace}.Nin_Ounce_NVN2.bfotf.zs";
            string ttfPath = $"{TextBoxAssets.FontFolder}{safeFace}.Nin_Ounce_NVN2.bfttf.zs";
            string chosen = van.Exists(otfPath) ? otfPath : van.Exists(ttfPath) ? ttfPath
                : throw new FileNotFoundException($"Game font '{safeFace}' not found in dump.", otfPath);

            byte[] raw = van.Read(chosen)!;
            byte[] plain = GameData.IsZstd(raw) ? host.Studio.Game.Decompress(raw, chosen) : raw;
            byte[] sfnt = GameFont.Deobfuscate(plain);

            ctx.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Bytes(sfnt, "font/otf");
        });

        api.MapGet("/dialogue/textbox/assets", async (StudioHost host, CancellationToken ct) =>
        {
            var assets = await host.GetTextBoxAssetsAsync(ct);
            var box = TextBoxPainter.MessageArea(assets);
            var dialog = assets.Dialog;

            return Results.Ok(new
            {
                dialogLayout = TextBoxAssets.DialogLayout,
                canvasWidth = dialog.CanvasWidth,
                canvasHeight = dialog.CanvasHeight,
                messageBox = new
                {
                    width = box.Width,
                    height = box.Height,
                    fontSize = box.FontSize,
                    charSpace = box.CharSpace,
                    lineSpace = box.LineSpace,
                    centreX = box.CentreX,
                },
                fonts = new
                {
                    dialogue = TextBoxAssets.DialogueFace,
                    symbol = assets.Symbol != null ? TextBoxAssets.SymbolFace : null,
                    unitsPerEm = assets.Font.UnitsPerEm,
                    ascender = assets.Font.Ascender,
                    descender = assets.Font.Descender,
                },
                textures = assets.Textures.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList(),
                missingTextures = assets.MissingTextures,
                panes = dialog.Panes.Select(p => new
                {
                    name = p.Name,
                    kind = p.Kind.ToString(),
                    visible = p.Visible,
                    x = p.X,
                    y = p.Y,
                    width = p.Width,
                    height = p.Height,
                    alpha = p.Alpha,
                    originX = p.OriginX,
                    originY = p.OriginY,
                    texture = p.Material?.Textures.FirstOrDefault()?.Name,
                }).ToList(),
            });
        });

        api.MapGet("/dialogue/textbox/texture/{name}", async (string name, HttpContext ctx, StudioHost host, CancellationToken ct) =>
        {
            var assets = await host.GetTextBoxAssetsAsync(ct);
            string key = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            if (!assets.Textures.TryGetValue(key, out var tex))
                return Results.NotFound(new { error = $"Text box texture '{key}' not found." });

            byte[] png = ImageCodec.EncodePng(tex.Width, tex.Height, tex.Rgba);
            ctx.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Bytes(png, "image/png");
        });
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
