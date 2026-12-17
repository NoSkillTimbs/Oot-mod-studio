using System.Buffers.Binary;
using System.Text.RegularExpressions;
using OotModStudio.Text;

namespace OotModStudio.Sound.Audio;

/// Cutscenes and Languages are last, so the stored numbers of the others stay. Cutscenes: the cutscenes' own mixes (Dm_*,
/// one per cutscene, most of them 6-channel Opus; the title intro and the credits are among them), their music (BGM_Dm_*),
/// their single effects and their spoken lines. Languages: the characters' voices in the game's other languages.
public enum AudioCategory { Music, Fanfares, Effects, Voices, Instruments, Cutscenes, Languages }

/// One sound the audio editor can replace: a cue of the game's banks (Sound/Resource/*.bars.zs), held by one or more
/// banks (the same cue in several banks is one entry: a swap changes all of them).
/// <see cref="Form"/>/<see cref="Streamed"/>: how its audio is stored; <see cref="CompatKey"/>: what may replace it.
public sealed record AudioEntry(
    string Cue,
    AudioCategory Category,
    string Group,
    string Name,
    IReadOnlyList<string> Banks,
    int Channels,
    bool Loops,
    int Type,
    BankForm Form,
    double Seconds,
    int SampleRate,
    int Codec = 1)
{
    public bool Streamed => (Type & 1) != 0;
    /// What may replace it: the same channel count (the AMTA's channel layout stays the slot's) and the same looping
    /// (the bank's loop list and the game's expectation: a looping slot given a one-shot would stop, and the reverse
    /// would never end).
    public string CompatKey => KeyFor(Channels, Loops);
    public static string KeyFor(int channels, bool loops) => $"{channels}ch-{(loops ? "loop" : "once")}";
    /// "Mono, plays once" / "Stereo, loops".
    public string KindText => $"{(Channels switch { 1 => "Mono", 2 => "Stereo", _ => $"{Channels} channels" })}, {(Loops ? "loops" : "plays once")}";
    /// How the game stores it: "DSP-ADPCM" (codec 1) or "Opus" (codec 2, the cutscene mixes). A replacement is always DSP-ADPCM.
    public string CodecName => Codec switch { 1 => "DSP-ADPCM", OpusBwav.Codec => "Opus", _ => $"codec {Codec}" };
    /// The entry's facts for a tooltip or a details line: "Opus, 6 channels, 1:01, plays once".
    public string Facts
    {
        get
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, Seconds));
            string len = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.TotalSeconds >= 60 ? t.ToString(@"m\:ss") : $"{Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s";
            string chans = Channels switch { 1 => "mono", 2 => "stereo", _ => $"{Channels} channels" };
            return $"{CodecName}, {chans}, {len}, {(Loops ? "loops" : "plays once")}";
        }
    }
    public override string ToString() => $"{Name} ({Cue})";
}

/// Every sound of the game dump the audio editor offers: read once per dump from the 1,153
/// banks (seconds, off the UI thread) and kept on disk per dump (<see cref="For"/>), so later sessions load it at once.
///
/// Every cue of every bank is offered. Left out, with the reason (<see cref="Skipped"/> counts them), is only what makes no
/// sound that can be replaced: placeholders (DummyBlank, BaseNoiseSource), cues without audio, sounds that are neither
/// DSP-ADPCM nor Opus, and streamed cues whose stream file is missing (the game has none of the last two).
public sealed class AudioCatalog
{
    const string Res = "Sound/Resource/";
    public IReadOnlyList<AudioEntry> Entries { get; }
    public IReadOnlyDictionary<string, AudioEntry> ByCue { get; }
    public IReadOnlyDictionary<string, int> Skipped { get; }

    AudioCatalog(List<AudioEntry> entries, Dictionary<string, int> skipped)
    {
        entries.Sort((a, b) => a.Category != b.Category ? a.Category.CompareTo(b.Category)
            : string.Compare(a.Group, b.Group, StringComparison.OrdinalIgnoreCase) is var g && g != 0 ? g
            : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var n && n != 0 ? n
            : string.CompareOrdinal(a.Cue, b.Cue));
        Entries = entries;
        ByCue = entries.ToDictionary(e => e.Cue, StringComparer.Ordinal);
        Skipped = skipped;
    }

    public IEnumerable<AudioEntry> In(AudioCategory c) => Entries.Where(e => e.Category == c);

    /// The sounds that may replace <paramref name="target"/>: the same <see cref="AudioEntry.CompatKey"/>, the
    /// target's own category first, then its group's, then the rest (each by name); the target itself left out.
    public List<AudioEntry> OptionsFor(AudioEntry target)
    {
        if (!_byKey.TryGetValue(target.CompatKey, out var all)) return [];
        return all.Where(e => e.Cue != target.Cue && VoiceLanguages.Shows(e))
                  .OrderBy(e => e.Category == target.Category ? 0 : 1)
                  .ThenBy(e => e.Group == target.Group ? 0 : 1)
                  .ThenBy(e => e.Category).ThenBy(e => e.Group, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                  .ToList();
    }

    Dictionary<string, List<AudioEntry>>? _byKeyValue;
    Dictionary<string, List<AudioEntry>> _byKey => _byKeyValue ??= Entries.GroupBy(e => e.CompatKey).ToDictionary(g => g.Key, g => g.ToList());

    public bool Compatible(AudioEntry target, AudioEntry source) => target.CompatKey == source.CompatKey;

    // ------------------------------------------------------------------ reading the dump, and the disk cache

    /// Bumped whenever what is kept per sound (or how it is named) changes: older cache files are then read again.
    public const int SchemaVersion = 5;   // 5: every cue (cutscene effects and lines, event banks, the other languages)   // 4: Cutscenes (the Dm_ mixes and BGM_Dm_ music), the codec per sound   // 3: the house naming rules (Text/NameRules): Title Case, "Young X", takes numbered as the Voices list does
    static readonly object CacheGate = new();
    static (string Key, AudioCatalog Catalog)? _current;   // the dump in use only: another dump replaces it

    /// The dump's catalog: in memory when it was read this session; else from the disk cache (the work of reading the
    /// 1,153 banks done once per dump, not every session: 1.3 to 16 s); else read from the banks and kept on disk.
    /// Call it off the UI thread. <paramref name="cacheDir"/>: where the cache files are (default: AppPaths.Local,
    /// or <see cref="FolderForTests"/> in a test run).
    public static AudioCatalog For(Studio studio, string? cacheDir = null)
    {
        string key = CacheKey(studio);
        lock (CacheGate) if (_current is { } cur && cur.Key == key) return cur.Catalog;
        string file = CachePath(key, cacheDir);
        var cat = TryLoad(file, key);
        if (cat == null)
        {
            cat = Read(studio);
            try { Save(cat, file, key); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // used this once
        }
        lock (CacheGate) _current = (key, cat);
        return cat;
    }

    /// What the cache is keyed on, as the game catalog's is: the dump file's path, size and time (an extracted romfs:
    /// its files), the schema and the app's version (names may change between versions).
    public static string CacheKey(Studio studio)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        string dump;
        if (Workspace.GameFiles.Of(studio.Config) is { Romfs: null } nup)
        {
            var fi = new FileInfo(nup.Path);
            dump = $"nup|{fi.FullName.ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }
        else dump = "romfs|" + van.Key.ToLowerInvariant();
        return $"{dump}|audio v{SchemaVersion}|app {typeof(AudioCatalog).Assembly.GetName().Version}";
    }

    /// A test run's own folder for the cache files (the tests' ProfileStoresRun sets it), instead of the profile's.
    internal static string? FolderForTests;

    public static string CachePath(string key, string? cacheDir = null) =>
        Path.Combine(cacheDir ?? FolderForTests ?? Workspace.AppPaths.Local,
                     $"audio_catalog_{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..16].ToLowerInvariant()}.json");

    // the cache file: the key, the left-out counts and one array per sound (compact: 19,517 of them)
    sealed record CacheFile(string Key, Dictionary<string, int> Skipped, List<object[]> Sounds);

    internal static void Save(AudioCatalog cat, string file, string key)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var rows = cat.Entries.Select(e => new object[] { e.Cue, (int)e.Category, e.Group, e.Name, e.Banks.ToArray(), e.Channels, e.Loops, e.Type, (int)e.Form, e.Seconds, e.SampleRate, e.Codec }).ToList();
        string tmp = file + ".writing";
        using (var fs = File.Create(tmp)) System.Text.Json.JsonSerializer.Serialize(fs, new CacheFile(key, new(cat.Skipped), rows));
        File.Move(tmp, file, overwrite: true);
        // the cache of another dump (or an older app) is of no use any more
        foreach (var old in Directory.EnumerateFiles(Path.GetDirectoryName(file)!, "audio_catalog_*.json"))
            if (!string.Equals(Path.GetFullPath(old), Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))
                try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// The cached catalog for <paramref name="key"/>; null when there is none, it is for another key, or it doesn't read.
    internal static AudioCatalog? TryLoad(string file, string key)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var fs = File.OpenRead(file);
            using var doc = System.Text.Json.JsonDocument.Parse(fs);
            var root = doc.RootElement;
            if (root.GetProperty("Key").GetString() != key) return null;
            var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var p in root.GetProperty("Skipped").EnumerateObject()) skipped[p.Name] = p.Value.GetInt32();
            var list = new List<AudioEntry>();
            foreach (var r in root.GetProperty("Sounds").EnumerateArray())
            {
                var banks = r[4].EnumerateArray().Select(b => b.GetString()!).ToArray();
                list.Add(new AudioEntry(r[0].GetString()!, (AudioCategory)r[1].GetInt32(), r[2].GetString()!, r[3].GetString()!, banks,
                                        r[5].GetInt32(), r[6].GetBoolean(), r[7].GetInt32(), (BankForm)r[8].GetInt32(), r[9].GetDouble(), r[10].GetInt32(),
                                        r.GetArrayLength() > 11 ? r[11].GetInt32() : 1));
            }
            return list.Count == 0 ? null : new AudioCatalog(list, skipped);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException
                                       or KeyNotFoundException or IndexOutOfRangeException or FormatException or ArgumentException) { return null; }
    }

    /// Reads every bank of the dump (no cache): one thread reads the files (the dump is read in order, and on a hard
    /// disk more readers only make it seek), the CPU threads the shared policy allows (Throttle.Cpu) unpack and parse.
    public static AudioCatalog Read(Studio studio)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var streams = van.Paths.Where(p => p.StartsWith(Res + "Stream/", StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);
        var banks = van.Paths.Where(p => p.StartsWith(Res, StringComparison.Ordinal) && p.EndsWith(".bars.zs", StringComparison.Ordinal) && !p.Contains("/Stream/", StringComparison.Ordinal))
                             .OrderBy(p => p, StringComparer.Ordinal).ToList();
        var skipped = new Dictionary<string, int>(StringComparer.Ordinal);
        void Skip(string why) => skipped[why] = skipped.GetValueOrDefault(why) + 1;
        var found = new Dictionary<string, (BarsEntry E, List<string> Banks)>(StringComparer.Ordinal);
        var parsed = new AudioBars?[banks.Count];
        using (var raw = new System.Collections.Concurrent.BlockingCollection<(int I, byte[]? Data)>(boundedCapacity: 32))
        {
            var reader = Task.Run(() =>
            {
                try
                {
                    for (int i = 0; i < banks.Count; i++)
                    {
                        byte[]? data = null;
                        try { data = van.Read(banks[i]); } catch (IOException) { }
                        raw.Add((i, data));
                    }
                }
                finally { raw.CompleteAdding(); }
            });
            var work = System.Collections.Concurrent.Partitioner.Create(raw.GetConsumingEnumerable(), System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering);
            Parallel.ForEach(work, Workspace.Throttle.CpuOptions(), item =>
            {
                if (item.Data == null) return;
                string p = banks[item.I];
                try { parsed[item.I] = AudioBars.Parse(studio.Game.Decompress(item.Data, p)); }
                catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { }
            });
            reader.GetAwaiter().GetResult();
        }
        for (int i = 0; i < banks.Count; i++)
        {
            string p = banks[i], bank = BankName(p);
            var bars = parsed[i];
            if (bars == null) { Skip("bank that doesn't read"); continue; }
            foreach (var e in bars.Entries)
            {
                if (found.TryGetValue(e.Name, out var had)) { had.Banks.Add(p); continue; }
                if (SkipCue(e) is { } cueWhy) { Skip(cueWhy); continue; }
                if (e.Type is var t && (t & 1) != 0 && !streams.Contains($"{Res}Stream/{e.Name}.bwav")) { Skip("streamed cue without its stream file"); continue; }
                found[e.Name] = (e, [p]);
            }
        }
        var sorts = found.Select(kv => (Cue: kv.Key, Sort: Classify(kv.Key, HomeOf(kv.Value.Banks)))).ToList();
        var names = Named(sorts.Select(s => (s.Cue, s.Sort.Category, s.Sort.Group, s.Sort.Name, s.Sort.Takes)));
        var list = new List<AudioEntry>(found.Count);
        foreach (var (cue, sort) in sorts)
        {
            var (e, holders) = found[cue];
            var b = e.Bwav!;
            int ch = BwavBuilder.Channels(b);
            list.Add(new AudioEntry(cue, sort.Category, sort.Group, names[cue], holders, ch, BwavBuilder.Loops(b), (int)e.TypeField, BwavBuilder.FormOf(b), e.Seconds, e.Info?.SampleRate ?? 0, BwavBuilder.Codec(b)));
        }
        return new AudioCatalog(list, skipped);
    }

    /// The names the list shows: each sound's name, with its take number (<see cref="NameRules.Takes"/>: its place, from
    /// 1, in cue order among the sounds of the same name in its group) when it is one of several takes, so no two
    /// sounds of a group read the same. A voice clip of a bank (Link's, an NPC's) is always numbered, as the Voices
    /// list numbers it ("Angry #1"): the two lists then give a clip the same number. Another sound is numbered when
    /// its cue carries a take number or its name is shared in the group.
    public static Dictionary<string, string> Named(IEnumerable<(string Cue, AudioCategory Category, string Group, string Name, bool Takes)> sounds)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var same in sounds.GroupBy(s => (s.Category, s.Group, s.Name)))
        {
            var list = same.ToList();
            if (list.Count == 1 && !list[0].Takes) { res[list[0].Cue] = list[0].Name; continue; }
            var numbers = NameRules.Takes(list, s => s.Cue, _ => "");
            foreach (var s in list) res[s.Cue] = NameRules.Take(s.Name, numbers[s.Cue]);
        }
        return res;
    }

    public static string BankName(string path) => Path.GetFileName(path).Split('.')[0];

    /// The bank a cue is named by: the first that isn't a cutscene's (a gameplay sound a cutscene uses too is the gameplay's).
    static string HomeOf(IReadOnlyList<string> banks) => BankName(banks.FirstOrDefault(b => !IsCutsceneBank(BankName(b))) ?? banks[0]);

    static bool IsCutsceneBank(string bank) => bank.StartsWith("Event_Dm_", StringComparison.Ordinal) || bank.StartsWith("Dm_", StringComparison.Ordinal);

    /// A sound made for a cutscene: its mix, its music, or an effect or line of it.
    static bool IsCutsceneCue(string cue, string bank) =>
        IsCutsceneBank(bank) || cue.StartsWith("Dm_", StringComparison.Ordinal) || cue.Contains("_Dm_", StringComparison.Ordinal) || cue.StartsWith("SE_Demo_", StringComparison.Ordinal)
        || (cue.StartsWith("NV_", StringComparison.Ordinal) && bank.StartsWith("NV_", StringComparison.Ordinal) && VoiceSwap.IsCutsceneCategory(VoiceSwap.CategoryOf(cue, bank + "_")));

    internal static string? SkipCue(BarsEntry e)
    {
        if (e.Bwav == null) return "cue without audio";
        if (e.Name.StartsWith("DummyBlank", StringComparison.Ordinal) || e.Name.StartsWith("BaseNoise", StringComparison.Ordinal)) return "placeholder";
        if (e.Bwav.Length < 0x10 + 0x4C || BwavBuilder.Codec(e.Bwav) is not (1 or OpusBwav.Codec)) return "neither DSP-ADPCM nor Opus";
        return null;
    }

    /// The language of a per-language voice bank (NV_EUde_Custom_Darunia: "German"), null for the game's own (USen) and for
    /// a bank that has one copy for all.
    public static string? LanguageOf(string bank)
    {
        var m = Regex.Match(bank, "^NV_([A-Z]{2}[a-z]{2})_Custom_");
        if (!m.Success || m.Groups[1].Value == VoiceSwap.DefaultLanguage) return null;
        return m.Groups[1].Value switch
        {
            "EUen" => "English (UK)", "EUde" => "German", "EUes" => "Spanish (Spain)", "EUfr" => "French", "EUit" => "Italian", "EUnl" => "Dutch", "EUru" => "Russian",
            "JPja" => "Japanese", "KRko" => "Korean", "USes" => "Spanish (Latin America)", "USfr" => "French (Canada)", "USpt" => "Portuguese (Brazil)",
            "CNzh" => "Chinese (simplified)", "TWzh" => "Chinese (traditional)", var code => code,
        };
    }

    // ------------------------------------------------------------------ categories and names

    static readonly Regex Fanfare = new(@"^BGM_(ItemGet|HeartGet|MedalGet|SpiritStoneGet|GameOver|FinaleJingle|Appear|ReadRiddle|Dungeon_Chime)|^SE_(MedalGet|SpiritStone|Sys_\w*Get)", RegexOptions.Compiled);

    /// The category, group and plain name of a cue (the game's name stays in the tooltip), the name without its take
    /// number: <paramref name="Takes"/> says the cue is one of numbered takes (<see cref="Named"/> numbers them over the
    /// whole catalog). Names follow the house rules (<see cref="NameRules"/>); group names are list headings, in the
    /// app's sentence case, except a character's ("Young Link", "Dampé").
    public static (AudioCategory Category, string Group, string Name, bool Takes) Classify(string cue, string bank)
    {
        var (cat, group, name, takes) = Sort(cue, bank);
        return (cat, group, NameRules.Title(name), takes);
    }

    static (AudioCategory, string, string, bool) Sort(string cue, string bank)
    {
        if (cue.StartsWith("BGM_Dm_", StringComparison.Ordinal)) return CutsceneOf(cue[7..], true);
        if (LanguageOf(bank) is { } language)
            return (AudioCategory.Languages, $"{language}: {VoiceNames.Voice(bank)}", IsCutsceneCue(cue, bank) ? LineName(cue, bank) : VoiceNames.ClipKind(bank, VoiceSwap.CategoryOf(cue, bank + "_")), !IsCutsceneCue(cue, bank));
        if (IsCutsceneCue(cue, bank)) return CutscenePart(cue, bank);
        // instruments: the ocarina's notes and songs, the lessons, the piccolo notes
        if (cue.StartsWith("Ocarina_", StringComparison.Ordinal))
        {
            string rest = cue[8..];
            bool note = Regex.IsMatch(rest, "^(Low|High)?[A-G](sharp|flat)?$");
            return (AudioCategory.Instruments, note ? "Ocarina notes" : "Ocarina songs", note ? $"Ocarina note {NoteName(rest)}" : SongName(rest), false);
        }
        if (cue.StartsWith("Piccolo_", StringComparison.Ordinal)) return (AudioCategory.Instruments, "Piccolo notes", $"Piccolo note {NoteName(cue[8..])}", false);
        if (cue.StartsWith("ExampleMelody_", StringComparison.Ordinal)) return (AudioCategory.Instruments, "Song lessons", $"{SongName(cue[14..])} (lesson)", false);
        if (cue.StartsWith("SariaPlayingOcarina", StringComparison.Ordinal)) return (AudioCategory.Instruments, "Saria's ocarina", "Saria playing", true);
        if (Fanfare.IsMatch(cue)) { string f = Strip(cue.StartsWith("BGM_", StringComparison.Ordinal) ? cue[4..] : cue); return (AudioCategory.Fanfares, FanfareGroup(cue), Words(f), HasTake(f)); }
        if (cue.StartsWith("BGM_", StringComparison.Ordinal)) return (AudioCategory.Music, MusicGroup(cue[4..]), MusicName(cue[4..]), false);
        // a voice clip of a bank: what it is, numbered as the Voices list numbers it (VoiceLibrary.NumberOf)
        if (cue.StartsWith("Vo_PlChild_", StringComparison.Ordinal)) return (AudioCategory.Voices, VoiceNames.Voice("Player_Child"), VoiceNames.ClipKind("Player_Child", VoiceSwap.FamilyOf(cue)["Vo_PlChild_".Length..]), true);
        if (cue.StartsWith("Vo_PlAdult_", StringComparison.Ordinal)) return (AudioCategory.Voices, VoiceNames.Voice("Player_Adult"), VoiceNames.ClipKind("Player_Adult", VoiceSwap.FamilyOf(cue)["Vo_PlAdult_".Length..]), true);
        if (cue.StartsWith("NV_", StringComparison.Ordinal) && bank.StartsWith("NV_", StringComparison.Ordinal))
            return (AudioCategory.Voices, VoiceNames.Voice(bank), VoiceNames.ClipKind(bank, VoiceSwap.CategoryOf(cue, bank + "_")), true);
        if (cue.StartsWith("SE_EnemyVoice_", StringComparison.Ordinal) || cue.Contains("_Voice_", StringComparison.Ordinal) || cue.StartsWith("Vo_", StringComparison.Ordinal))
        {
            string s = Strip(cue);
            return (AudioCategory.Voices, "Enemies and others", Words(s), HasTake(s));
        }
        return EffectOf(cue);
    }

    static (AudioCategory, string, string, bool) EffectOf(string cue)
    {
        var t = cue.Split('_', StringSplitOptions.RemoveEmptyEntries);
        string first = t.Length > 1 && t[0] is "SE" or "Se" ? t[1] : t[0];
        int skip = t.Length > 1 && t[0] is "SE" or "Se" ? 2 : 1;
        string group;
        switch (first)
        {
            case "Player" or "Pl":
                if (t.Length > skip && t[skip] is "Child" or "Adult") { group = t[skip] == "Child" ? "Young Link" : "Adult Link"; skip++; }
                else group = "Link";
                if (t.Length > skip && t[skip] is "AttackWoosh" or "AttackSwing" or "Sword" or "Magic") group = "Sword and magic";
                break;
            case "Weapon": group = "Weapons and items"; break;
            case "Item" or "ArrowBundle" or "DekuStick" or "BottleCatch" or "Magicjar" or "Bomb" or "Explosion": group = "Weapons and items"; break;
            case "Enemy" or "Keese" or "Skulltula" or "ReDead" or "DeadHand" or "Twinrova" or "Skullwall" or "Ganon" or "FlareDancer" or "DungeonBossGanondrof":
                group = "Enemies"; break;
            case "Horse" or "HorseChd" or "HorseCmn": group = "Epona and horses"; break;
            case "Animal" or "EnvAnimal": group = "Animals"; break;
            case "Npc" or "NPC" or "Kaepora" or "Navi" or "GossipStone": group = "Characters"; break;
            case "Sys" or "UI" or "amiibo" or "Cmn": group = "Menus and system"; break;
            case "Env" or "Foliage" or "Land" or "Fire" or "BlueFire": group = "Environment"; break;
            case "ReactionHit" or "ReactionField" or "Reaction" or "Hit": group = "Hits and reactions"; break;
            case "Obj" or "TBox" or "MovableBox" or "MovableMilkBox" or "SliderBox" or "LiftRock" or "SolarSwitch" or "SwitchShutter" or "TrickyDoor" or "Event":
                group = "Objects"; break;
            default:
                if (first.StartsWith("Shutter", StringComparison.Ordinal)) group = "Objects";
                else if (!cue.StartsWith("SE", StringComparison.OrdinalIgnoreCase)) group = cue.StartsWith("Env", StringComparison.Ordinal) ? "Environment" : "Other";
                else group = "Places";
                break;
        }
        if (group is "Enemies" or "Characters" or "Animals" or "Places" or "Objects" && skip <= t.Length - 1 && t[0] is "SE" or "Se")
        {
            // keep the who/where word: "Moblin: club swing"
            string who = first is "Enemy" or "Npc" or "NPC" or "Animal" or "EnvAnimal" or "Obj" ? (t.Length > skip ? t[skip++] : first) : first;
            string what = string.Join("_", t.Skip(skip));
            return (AudioCategory.Effects, group, $"{Words(who)}: {Words(what)}", HasTake(what));
        }
        string rest = string.Join("_", t.Skip(Math.Min(skip, t.Length - 1)));
        return (AudioCategory.Effects, group, Words(rest), HasTake(rest));
    }

    /// The places the cutscenes are named by (the words after Dm_ / BGM_Dm_; the longest match wins).
    static readonly Dictionary<string, string> CutscenePlaces = new(StringComparer.Ordinal)
    {
        ["TimeTemple"] = "Temple of Time", ["Deku"] = "Deku Tree", ["DodongoCave"] = "Dodongo's Cavern", ["InsideJabu_Jabu"] = "Jabu-Jabu's Belly",
        ["ForestTemple"] = "Forest Temple", ["FireTemple"] = "Fire Temple", ["WaterTemple"] = "Water Temple", ["ShadowTemple"] = "Shadow Temple",
        ["SpiritTemple"] = "Spirit Temple", ["HrlCastle"] = "Hyrule Castle", ["HrlField"] = "Hyrule Field", ["LakeHrl"] = "Lake Hylia",
        ["DeathMtTrail"] = "Death Mountain Trail", ["DesertColossus"] = "Desert Colossus", ["Goron"] = "Goron City", ["Kakariko"] = "Kakariko Village",
        ["Kokiri"] = "Kokiri Forest", ["LostWood"] = "Lost Woods", ["SageRoom"] = "Chamber of the Sages", ["ZoraFountain"] = "Zora's Fountain",
        ["InsideGanonCastle"] = "Inside Ganon's Castle", ["GanonCastle"] = "Ganon's Castle", ["FinalBattle"] = "Final battle", ["LonLon"] = "Lon Lon Ranch",
        ["StaffCredit"] = "Staff credits", ["Title"] = "Title screen", ["Ending"] = "Ending",
    };

    /// A sound of a cutscene besides its music: its mix (Dm_X, in the bank Event_Dm_X), a character's spoken line, or one
    /// effect, listed with its cutscene's place when its name says it.
    static (AudioCategory, string, string, bool) CutscenePart(string cue, string bank)
    {
        if (cue.StartsWith("Dm_", StringComparison.Ordinal) && bank == "Event_" + cue) return CutsceneOf(cue[3..], false);
        if (cue.StartsWith("NV_", StringComparison.Ordinal) && bank.StartsWith("NV_", StringComparison.Ordinal)) return (AudioCategory.Cutscenes, $"{VoiceNames.Voice(bank)}: lines", LineName(cue, bank), false);
        if (Regex.Match(cue, "^Vo_Pl(Child|Adult)_") is { Success: true } link)
            return (AudioCategory.Cutscenes, $"{(link.Groups[1].Value == "Child" ? "Young Link" : "Adult Link")}: lines", PlaceAndRest(cue[link.Length..]), false);
        string rest = Regex.Replace(cue, "^((SE|SY|Vo|Dm|Demo)_)+", "");
        return (AudioCategory.Cutscenes, PlaceOf(rest)?.Place ?? "Single effects", PlaceAndRest(rest), true);
    }

    /// "Dm_Kokiri_0145_0000_Sp" of an NPC's bank: "Kokiri Forest cutscene 0145 (line 0)"; a scripted line without a cutscene: what it is.
    static string LineName(string cue, string bank)
    {
        string c = Regex.Replace(VoiceSwap.CategoryOf(cue, bank + "_"), "_Sp$", "");
        return c.Length == 0 ? "Line" : c.StartsWith("Dm_", StringComparison.Ordinal) ? PlaceAndRest(c[3..]) : PlaceAndRest(c);
    }

    /// The cutscene place a name holds ("SagerRoom" is the game's own slip), and what comes before and after it.
    static (string Place, string Key, string Before, string After)? PlaceOf(string rest)
    {
        rest = rest.Replace("SagerRoom", "SageRoom", StringComparison.Ordinal);
        foreach (var (key, place) in CutscenePlaces.OrderByDescending(k => k.Key.Length))
            if (Regex.Match(rest, $"(^|_|Dm){key}(?=_|\\d|$)") is { Success: true } m)
                return (place, key, rest[..m.Index].Trim('_'), rest[(m.Index + m.Length)..].Trim('_'));
        return null;
    }

    static string PlaceAndRest(string rest)
    {
        if (PlaceOf(rest) is not var (_, key, before, after)) return Plain(rest);
        // the cutscene's number, then what the sound is
        var n = Regex.Match(after, @"^(\d{3,4})(.*)$");
        string what = Plain(before + "_" + (n.Success ? n.Groups[2].Value : after));
        string name = CutsceneOf(n.Success ? $"{key}_{n.Groups[1].Value}" : key, false).Item3;
        return what.Length > 0 ? $"{name} ({what})" : name;
        // a line's number in the cutscene, the shots (C05) and the sound makers' shorthand in words
        static string Plain(string s)
        {
            s = Regex.Replace(s.Replace('-', '_'), "(^|_)(Dm|Demo)(?=_|$)", "$1").Trim('_');
            string line = "";
            if (Regex.Match(s, @"(^|_)(\d{4})$") is { Success: true } l) { line = $"line {int.Parse(l.Groups[2].Value)}"; s = s[..l.Index]; }
            s = Regex.Replace(s, @"(^|_)C(\d\d)(?=_|$)", m => $"{m.Groups[1].Value}Shot_{int.Parse(m.Groups[2].Value)}");
            s = s.Replace("MelodyGet", "Song_Lesson_", StringComparison.Ordinal).Replace("__", "_");
            foreach (var (from, to) in new[] { ("FS", "Footsteps"), ("MV", "Moving"), ("MS", "Master_Sword"), ("SFX", "Sound"), ("Env", "Surroundings"), ("Atacked", "Attacked"), ("FallDwon", "Fall_Down"), ("Impct", "Impact") })
                s = Regex.Replace(s, $@"(^|_){from}(?=[_\d(]|$)", "$1" + to);
            s = Words(s.Trim('_'));
            return s.Length == 0 ? line : line.Length == 0 ? s : $"{s}, {line}";
        }
    }

    /// A cutscene's mix or music by place and number, as its event flow is named (Event/EventFlow/Dm_TimeTemple_0050):
    /// "Temple of Time cutscene 0050", "Deku Tree: boss intro", "Temple of Time cutscene 0050 music (A intro)";
    /// the sages' awakenings ("Sage awakens: Fire") and the song lessons ("Sun's Song lesson (part 4)") by what they are.
    static (AudioCategory, string, string, bool) CutsceneOf(string rest, bool music)
    {
        string group, name;
        var t = rest.Split('_', StringSplitOptions.RemoveEmptyEntries);
        if (t.Length >= 2 && t[0] == "Awake") { group = "Chamber of the Sages"; name = $"Sage awakens: {Words(string.Join("_", t[1..]))}"; }
        else if (t.Length >= 2 && t[0] == "MelodyGet")
        {
            group = "Song lessons";
            name = $"{SongName(t[1] + "Song")} lesson";
            if (t.Length >= 3 && t[2].All(char.IsAsciiDigit)) name += $" (part {int.Parse(t[2])})";
        }
        else
        {
            string? key = CutscenePlaces.Keys.Where(k => rest == k || rest.StartsWith(k + "_", StringComparison.Ordinal)).OrderByDescending(k => k.Length).FirstOrDefault();
            group = key != null ? CutscenePlaces[key] : NameRules.Words(t[0]);
            var tail = (key != null ? rest[key.Length..] : rest[t[0].Length..]).Split('_', StringSplitOptions.RemoveEmptyEntries).ToList();
            name = $"{group} cutscene";
            if (tail.Count > 0 && tail[0].Length > 0 && tail[0].All(char.IsAsciiDigit)) { name += " " + tail[0]; tail.RemoveAt(0); }
            else if (tail.Count > 0 && tail[0] is "BossIn" or "BossOut") { name = $"{group}: {(tail[0] == "BossIn" ? "boss intro" : "boss defeated")}"; tail.RemoveAt(0); }
            if (!music && tail.Count > 0) { name += $" ({NameRules.Words(string.Join("_", tail))})"; tail.Clear(); }
            if (music) { name += " music"; if (tail.Count > 0) name += $" ({NameRules.Words(string.Join("_", tail))})"; }
            return (AudioCategory.Cutscenes, group, name, false);
        }
        if (music) name += " music";
        return (AudioCategory.Cutscenes, group, name, false);
    }

    static string Strip(string cue)
    {
        foreach (var p in new[] { "SE_EnemyVoice_", "SE_Enemy_", "SE_", "Vo_" })
            if (cue.StartsWith(p, StringComparison.Ordinal)) return cue[p.Length..];
        return cue;
    }

    static string MusicGroup(string rest)
    {
        string head = rest.Split('_')[0];
        return head switch
        {
            "HyruleField" or "SEQ" => "Hyrule Field",
            "Kokiri" or "KokiriForest" => "Kokiri Forest",
            "Market" => "Market",
            "KakarikoVillage" => "Kakariko Village",
            "LonLonRanch" => "Lon Lon Ranch",
            "GerudoFortress" => "Gerudo Fortress",
            "LostWood" or "SacredForestMeadow" => "Lost Woods",
            "Shop" or "Drugstore" or "MiniGameShop" or "MiniGame" or "MiniGameOutro" => "Shops and games",
            "DungeonBoss" or "MiddleBoss" or "EnemyBattle" => "Battles and bosses",
            "Dungeon" or "InsideTheDekuTree" or "InsideJabuJabuBelly" or "ForestTemple" or "FireTemple" or "WaterTemple" or "ShadowTemple" or "SpiritTemple" or "BottomOfTheWell" or "IceCavern" or "GanonTower" or "InsideGanonCastle" or "EscapeFromGanonTower"
                => "Dungeons",
            _ => "Places and themes",
        };
    }

    static string MusicName(string rest)
    {
        var seq = Regex.Match(rest, @"^SEQ_FIELD(R[A-Z])(\d+)$");
        if (seq.Success) return $"Hyrule Field sequence {seq.Groups[1].Value}{seq.Groups[2].Value}";
        // a numbered part is a part of the area's music (the game chains them), not a take
        var part = Regex.Match(rest, @"^(.*?)_?(\d{1,2})$");
        if (part.Success && part.Groups[1].Value.Length > 0)
            return $"{VoiceNames.Words(part.Groups[1].Value)} (part {int.Parse(part.Groups[2].Value)})";
        return VoiceNames.Words(rest);
    }

    static string FanfareGroup(string cue) => cue switch
    {
        _ when cue.Contains("Get", StringComparison.Ordinal) => "Item and reward fanfares",
        _ when cue.Contains("GameOver", StringComparison.Ordinal) => "Game over",
        _ => "Jingles",
    };

    static string NoteName(string n)
    {
        var m = Regex.Match(n, "^(Low|High)?([A-G])(sharp|flat)?$");
        if (!m.Success) return Words(n);
        string s = m.Groups[2].Value + (m.Groups[3].Value == "sharp" ? "♯" : m.Groups[3].Value == "flat" ? "♭" : "");
        return m.Groups[1].Success ? $"{s} ({m.Groups[1].Value.ToLowerInvariant()})" : s;
    }

    static readonly Dictionary<string, string> Songs = new(StringComparer.Ordinal)
    {
        ["ZeldaLullaby"] = "Zelda's Lullaby", ["EponaSong"] = "Epona's Song", ["SariaSong"] = "Saria's Song", ["SunSong"] = "Sun's Song",
        ["TimeSong"] = "Song of Time", ["StormSong"] = "Song of Storms", ["ForestMinuet"] = "Minuet of Forest", ["FireBolero"] = "Bolero of Fire",
        ["WaterSerenade"] = "Serenade of Water", ["SpiritRequiem"] = "Requiem of Spirit", ["ShadowNocturne"] = "Nocturne of Shadow", ["LightPrelude"] = "Prelude of Light",
        ["ScarecrowSong"] = "Scarecrow's Song",
    };

    static string SongName(string n) => Songs.TryGetValue(n, out var s) ? s : Words(n);

    /// A take number at the end of a cue: "Stone02", "HitTable_00" (one or two digits; <see cref="Named"/> numbers the takes).
    static readonly Regex TakeDigits = new(@"_?(\d{1,2})$", RegexOptions.Compiled);

    static bool HasTake(string s) => TakeDigits.Match(s) is { Success: true, Index: > 0 };

    /// A body part or a thing worn on one side, whose trailing L / R is the side: "HeelL" is the left heel.
    /// Checked on the game's own cue names (a probe over every bank of the dump, NameRulesProbe): L and R come in pairs
    /// only after these words, in Link's footsteps, climbing and equipment noise (SE_Player_Adult_Dash_HeelL_Bone00 /
    /// HeelR, Climb_FootL / FootR, Climb_HandL / HandR, EquipmentNoise_ShieldL / ShieldR, SheathL / SheathR, SwordL /
    /// SwordR) and in enemies' footsteps (SE_Enemy_Gibdo_FootStepL00 / FootStepR00, ReDead the same). Everywhere else a
    /// trailing L comes with S and M, never with R, so it is a size: NV_Biggoron_SurpriseS00 / SurpriseM00 /
    /// SurpriseL00, NV_Hylia_MA_Man_4_Fishman_ReactionS / M / L / LL, SE_Sys_SysMenu_DecideS00 / DecideL00 (the menu's
    /// small and big confirm sound). No SE_EnemyVoice_ cue ends in L in this dump. The Limb words beyond the probe's
    /// (Arm, Leg, Knee, Wing…) are there so a cue the game adds reads the same way.
    static readonly Regex Side = new(@"(?<=(?:Heel|Toe|Foot|Hand|Step|Sheath|Shield|Sword|Arm|Leg|Knee|Wing|Ear|Eye|Shoulder|Elbow|Wrist|Ankle|Hip|Side))([LR])(?=_|\d|$)", RegexOptions.Compiled);

    /// A cue's words, without its take number: "Walk_HeelL_Stone02" -> "Walk Heel Left Stone" (a side said in
    /// words, <see cref="Side"/>); "SE_Sys_SysMenu_DecideL00" -> "Sys Menu Decide (big)" (any other trailing L is a
    /// size, as in the voice categories: <see cref="VoiceNames.Words"/>).
    public static string Words(string s)
    {
        if (s.Length == 0) return s;
        var m = TakeDigits.Match(s);
        if (m.Success && m.Index > 0) s = s[..m.Index];
        s = Side.Replace(s, m2 => m2.Value == "L" ? "Left" : "Right");
        return VoiceNames.Words(s);
    }

    public static string CategoryName(AudioCategory c) => c switch
    {
        AudioCategory.Music => "Music",
        AudioCategory.Fanfares => "Fanfares and jingles",
        AudioCategory.Effects => "Sound effects",
        AudioCategory.Voices => "Voices",
        AudioCategory.Cutscenes => "Cutscenes",
        AudioCategory.Languages => "Voices by language",
        _ => "Instruments and ocarina",
    };

    /// The AMTA type bits a replacement's audio needs (bit 0 streams, bit 1 samples in the bank, bit 2 loops),
    /// on the slot's own higher flags.
    internal static uint TypeFor(uint slotType, BankForm form, bool loops)
    {
        uint bits = form switch { BankForm.Embedded => 2u, BankForm.Prefetch => 3u, _ => 1u };
        if (loops) bits |= 4;
        return (slotType & ~7u) | bits;
    }

    internal static uint ReadType(byte[] amta) => BinaryPrimitives.ReadUInt32LittleEndian(amta.AsSpan(0x2C));
}
