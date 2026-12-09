using System.Text.RegularExpressions;
using OotModStudio.Catalog;

namespace OotModStudio.Sound;

/// The swap voice editor's model (VOICE-EDITOR-DECISIONS.md): whose voice plays for each of the replaced character's
/// actions. For a Link target (Player_Child / Player_Adult) the rows are Link's cue families, merged and labelled as
/// in VOICE-EDITOR-RESEARCH.md section 3, with cutscene (Dm_) families hidden; Auto is exactly what
/// <see cref="VoiceSwap.Plan"/> picks. For an NPC target the rows are the gameplay categories of its own NV_&lt;Type&gt;
/// bank; Auto is <see cref="VoiceSwap.PlanNpc"/>'s pick. Choices are kept in &lt;mod&gt;/.voice-choices.json
/// (<see cref="VoiceChoices"/>), and <see cref="Apply"/> writes the target's bank into the mod.
public sealed class VoiceEditorModel : IVoiceEditor
{
    sealed class Take(string cue, double seconds, float loudness, VoiceClip? auto)
    {
        public string Cue { get; } = cue;
        public double Seconds { get; } = seconds;
        public float Loudness { get; } = loudness;
        public VoiceClip? Auto { get; } = auto;
        public VoiceClip? Chosen { get; set; } = auto;
        public bool Locked { get; set; }
        public bool Changed => !string.Equals(Chosen?.Name, Auto?.Name, StringComparison.Ordinal);
    }

    sealed class Row(string key, string label, string group, string? category, string[][] tiers)
    {
        public string Key { get; } = key;
        public string Label { get; } = label;
        public string Group { get; } = group;
        /// Link: the row's VoiceSwap group (AttackS…, null when no rule matches); NPC: its voice category.
        public string? Category { get; } = category;
        /// Categories that fit the row, best first (ranks the options).
        public string[][] Tiers { get; } = tiers;
        public List<Take> Takes { get; } = [];
        public double Seconds => Takes.Count == 0 ? 0 : Median(Takes.Select(t => t.Seconds));
        public float Loudness => Takes.Count == 0 ? 0 : (float)Median(Takes.Select(t => (double)t.Loudness).Where(double.IsFinite).DefaultIfEmpty(0));
        public bool Locked => Takes.Count > 0 && Takes.All(t => t.Locked);
    }

    readonly Studio _studio;
    readonly string _modRoot;
    readonly string _language;
    readonly string _targetId;
    readonly VoicePlan _auto;
    readonly VoiceLibrary _lib;
    readonly List<Row> _rows;
    readonly Dictionary<string, Row> _rowByKey = new(StringComparer.Ordinal);
    readonly Dictionary<string, Take> _takeByCue = new(StringComparer.Ordinal);
    readonly List<string> _notes = [];
    readonly Dictionary<(string, bool), IReadOnlyList<VoiceClipOption>> _options = [];
    IReadOnlyList<VoiceRowState>? _rowStates;
    IReadOnlyList<string>? _sharedWith;
    VoicePlan? _applied;
    bool _dirty;

    VoiceEditorModel(Studio studio, string modRoot, string language, string targetId, VoiceTargetKind kind, VoicePlan auto)
    {
        _studio = studio; _modRoot = modRoot; _language = language; _targetId = targetId; Kind = kind; _auto = auto;
        _lib = VoiceLibrary.For(studio);
        _rows = kind == VoiceTargetKind.Link ? LinkRows(auto) : NpcRows(auto);
        foreach (var r in _rows)
        {
            _rowByKey[r.Key] = r;
            foreach (var t in r.Takes) _takeByCue[t.Cue] = t;
        }
        _notes.AddRange(auto.Notes);
        Groups = Tabs(kind).Where(g => _rows.Any(r => r.Group == g)).ToList();
    }

    /// The editor for putting <paramref name="sourceCharacterId"/>'s voice on <paramref name="targetActorOrModel"/>
    /// (Player_Child / Player_Adult, or an NPC actor such as Npc_Hylia_Malon_Child), with the choices stored in
    /// <paramref name="modRoot"/>/.voice-choices.json merged in. Null when either side has no voice bank.
    public static VoiceEditorModel? For(Studio studio, string sourceCharacterId, string targetActorOrModel, string modRoot,
                                        string language = VoiceSwap.DefaultLanguage, IEnumerable<string>? sourceActors = null)
    {
        _ = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var actors = sourceActors?.ToList();
        if (VoiceSwap.VoiceBankFor(studio, sourceCharacterId, language, actors) == null) return null;
        string targetId = VoiceSwap.ModelId(targetActorOrModel);
        VoiceEditorModel m;
        if (VoiceSwap.TargetBank(targetActorOrModel) != null)
            m = new(studio, modRoot, language, targetId, VoiceTargetKind.Link, VoiceSwap.Plan(studio, sourceCharacterId, targetActorOrModel, language, actors));
        else
        {
            if (!targetId.StartsWith("Npc_", StringComparison.Ordinal) || VoiceSwap.VoiceBankFor(studio, targetActorOrModel, language) == null) return null;
            m = new(studio, modRoot, language, targetId, VoiceTargetKind.Npc, VoiceSwap.PlanNpc(studio, sourceCharacterId, targetActorOrModel, language, actors));
        }
        m.Merge(VoiceChoices.Load(modRoot, m.TargetBank));
        return m;
    }

    void Merge(VoiceChoiceSet? stored)
    {
        if (stored == null) return;
        if (stored.Source != _auto.Bank.Name)
        {
            _notes.Add($"The voice choices kept in this mod for {TargetName} were made for {VoiceNames.Voice(stored.Source)}'s voice, not {SourceName}'s, so they start again from the automatic match.");
            return;
        }
        foreach (var (cue, c) in stored.Takes.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!_takeByCue.TryGetValue(cue, out var t)) { _notes.Add($"{cue} (a kept choice) is no longer one of {TargetName}'s takes; it was left out."); continue; }
            t.Locked = c.Locked;
            if (!c.HasClip) continue;
            if (c.Clip == null) { t.Chosen = null; continue; }
            if (Find(c.Clip) is { } clip) t.Chosen = clip;
            else _notes.Add($"{c.Clip} (kept for {cue}) is no longer in the game, so that take is back to the automatic match.");
        }
        _rowStates = null;
    }

    // ------------------------------------------------------------------ the contract

    public VoiceTargetKind Kind { get; }
    public string TargetName => VoiceNames.Voice(TargetBank);
    public string SourceName => VoiceNames.Voice(_auto.Bank.Name);
    public string TargetBank => _auto.Target;
    /// Plain notes for the user (a stored clip that no longer exists, a per-language bank).
    public IReadOnlyList<string> Notes => _notes;
    public IReadOnlyList<string> Groups { get; }
    public bool Dirty => _dirty;
    public event Action? Changed;

    public IReadOnlyList<string> SharedWith => _sharedWith ??= Kind == VoiceTargetKind.Link ? [] : FindSharedWith();

    public IReadOnlyList<VoiceRowState> Rows => _rowStates ??= _rows.Select(r => new VoiceRowState(r.Key, r.Label, r.Group,
        r.Takes.Select(t => new VoiceTakeState(t.Cue, t.Seconds, t.Auto?.Name, t.Chosen?.Name, t.Locked)).ToList())).ToList();

    public IReadOnlyList<VoiceClipOption> Options(string rowKey, bool anyCharacter)
    {
        var row = RowOf(rowKey);
        lock (_options)
            if (_options.TryGetValue((rowKey, anyCharacter), out var cached)) return cached;
        var own = Ranked(row, SourceClips());
        var list = own.Select(Option).ToList();
        if (anyCharacter)
        {
            string src = _auto.Bank.BankPath;
            list.AddRange(Ranked(row, _lib.All(_studio, _language).Where(c => c.BankPath != src)).Select(Option));
        }
        lock (_options) _options[(rowKey, anyCharacter)] = list;
        return list;
    }

    public void Choose(string rowKey, string? cue)
    {
        var row = RowOf(rowKey);
        if (cue == null) { Set(row.Takes.Select(t => (t, (VoiceClip?)null))); return; }
        var clip = Find(cue) ?? throw new ArgumentException($"No voice bank has a clip named {cue}.", nameof(cue));
        var cycle = Cycle(row, clip);
        Set(row.Takes.Select((t, i) => (t, (VoiceClip?)cycle[i % cycle.Count])));
    }

    public void ChooseTake(string takeCue, string? cue)
    {
        var take = _takeByCue.GetValueOrDefault(takeCue) ?? throw new ArgumentException($"{takeCue} isn't one of {TargetName}'s takes.", nameof(takeCue));
        VoiceClip? clip = null;
        if (cue != null) clip = Find(cue) ?? throw new ArgumentException($"No voice bank has a clip named {cue}.", nameof(cue));
        Set([(take, clip)]);
    }

    public void Reset(string rowKey) => Set(RowOf(rowKey).Takes.Select(t => (t, t.Auto)));

    public void ResetGroup(string? group) => Set(InGroup(group).SelectMany(r => r.Takes).Select(t => (t, t.Auto)));

    public void Randomize(string rowKey, int seed) => Set(RandomPicks(RowOf(rowKey), seed));

    public void RandomizeGroup(string? group, int seed) => Set(InGroup(group).SelectMany(r => RandomPicks(r, seed)).ToList());

    public void SetLocked(string rowKey, bool locked) => Lock(RowOf(rowKey).Takes, locked);

    public void LockGroup(string? group, bool locked) => Lock(InGroup(group).SelectMany(r => r.Takes).ToList(), locked);

    /// "212 of 300 takes use Dampé's voice · 3 changed by hand".
    public string Summary()
    {
        var takes = _rows.SelectMany(r => r.Takes).ToList();
        int own = takes.Count(t => t.Chosen != null && (t.Chosen.BankPath ?? _auto.Bank.BankPath) == _auto.Bank.BankPath);
        int other = takes.Count(t => t.Chosen != null) - own;
        int hand = takes.Count(t => t.Changed);
        string s = $"{own} of {takes.Count} takes use {SourceName}'s voice";
        if (other > 0) s += $" · {other} use other voices";
        if (hand > 0) s += $" · {hand} changed by hand";
        return s;
    }

    // ------------------------------------------------------------------ storing and writing

    /// Writes the choices (only what differs from the automatic match, and locks) to &lt;mod&gt;/.voice-choices.json.
    public void Save()
    {
        NeedMod();
        var takes = _rows.SelectMany(r => r.Takes).Where(t => t.Changed || t.Locked)
                         .ToDictionary(t => t.Cue, t => new VoiceTakeChoice(t.Changed, t.Changed ? t.Chosen?.Name : null, t.Locked), StringComparer.Ordinal);
        VoiceChoices.Save(_modRoot, TargetBank, new VoiceChoiceSet { Source = _auto.Bank.Name, Language = _language, Takes = takes });
        _dirty = false;
    }

    /// Writes the target's rebuilt bank (and stream files) into the mod's romfs, as the choices say, recorded in
    /// .imports.json under voice:&lt;bank&gt;. When every take plays its original sound, the mod's voice swap for the
    /// target is taken out instead (backed up). Doesn't save the choices (<see cref="Save"/> does).
    /// Holds the mod's banks for the length of the call (<see cref="ModSoundBanks"/>); the window hands the module
    /// <see cref="Change"/> instead, and asks about the Audio tab's sounds first.
    public VoiceSwapResult Apply()
    {
        NeedMod();
        using var banks = ModSoundBanks.Open(_modRoot);
        var change = Change(banks);
        var res = change.Commit();
        return res.Voice is { } v ? (res.VoiceRemoved.Count > 0 ? With(v, res.VoiceRemoved) : v) : new VoiceSwapResult();
    }

    static VoiceSwapResult With(VoiceSwapResult r, IEnumerable<string> removed) { r.Removed.AddRange(removed); return r; }

    /// The change this editor's choices make to the mod's banks, under <paramref name="banks"/>: the voice's takes,
    /// or, when every take plays its original sound, the voice swap taken out. <see cref="Check"/> then checks it.
    internal SoundBankChange Change(SoundBankLease banks, Audio.AudioCatalog? catalog = null)
    {
        NeedMod();
        var plan = BuildPlan();
        _applied = plan;
        return plan.Replaced.Any() ? banks.Voice(_studio, plan, SourceName, catalog) : banks.VoiceOff(_studio, TargetBank);
    }

    /// The mod the editor writes into.
    internal string ModRoot => _modRoot;

    /// Re-reads what Apply wrote: problems, or none.
    /// A model made with no working mod (modRoot "", as the Swap tab does before one is chosen) only shows choices:
    /// writing would land relative to the current folder.
    void NeedMod()
    {
        if (string.IsNullOrWhiteSpace(_modRoot)) throw new InvalidOperationException("Choose the mod to work on first: there is nowhere to write the voice.");
    }

    public List<string> Check()
    {
        NeedMod();
        var plan = _applied ?? BuildPlan();
        string romfs = Path.Combine(_modRoot, "romfs");
        if (!plan.Replaced.Any())
            return VoiceSwap.HasVoiceSwap(romfs, TargetBank) ? [$"the mod still holds a voice swap for {TargetBank}"] : [];
        if (!File.Exists(Path.Combine(romfs, plan.BarsPath.Replace('/', Path.DirectorySeparatorChar)))) return [$"{plan.BarsPath} isn't in the mod (Apply first)"];
        return VoiceSwap.Check(_studio, plan, romfs);
    }

    /// The automatic plan with the choices in it.
    VoicePlan BuildPlan()
    {
        var p = new VoicePlan { Target = _auto.Target, BarsPath = _auto.BarsPath, Bank = _auto.Bank, Language = _auto.Language, LinkBars = _auto.LinkBars, SourceBars = _auto.SourceBars };
        p.Notes.AddRange(_auto.Notes);
        foreach (var c in _auto.Cues)
        {
            if (_takeByCue.TryGetValue(c.Cue, out var t) && t.Changed)
                p.Cues.Add(c with
                {
                    Source = t.Chosen,
                    Reason = t.Chosen == null ? "chosen: the original sound" : $"chosen: {VoiceNames.Voice(BankName(t.Chosen.BankPath ?? _auto.Bank.BankPath))} {t.Chosen.Category}, {t.Chosen.Seconds:F2}s for {c.Seconds:F2}s",
                });
            else p.Cues.Add(c);
        }
        return p;
    }

    // ------------------------------------------------------------------ changes

    void Set(IEnumerable<(Take Take, VoiceClip? Clip)> picks)
    {
        bool any = false;
        foreach (var (t, clip) in picks)
        {
            if (string.Equals(t.Chosen?.Name, clip?.Name, StringComparison.Ordinal)) continue;
            t.Chosen = clip; any = true;
        }
        if (any) Touch();
    }

    void Lock(IEnumerable<Take> takes, bool locked)
    {
        bool any = false;
        foreach (var t in takes) if (t.Locked != locked) { t.Locked = locked; any = true; }
        if (any) Touch();
    }

    void Touch() { _rowStates = null; _dirty = true; Changed?.Invoke(); }

    IEnumerable<Row> InGroup(string? group) => _rows.Where(r => group == null || r.Group == group);

    Row RowOf(string key) => _rowByKey.GetValueOrDefault(key) ?? throw new ArgumentException($"No row {key}.", nameof(key));

    /// A row's randomize: its own (the source's) clips shuffled by the seed and the row, the takes cycling through them;
    /// a locked row or take keeps what it has.
    List<(Take, VoiceClip?)> RandomPicks(Row row, int seed)
    {
        if (row.Locked) return [];
        var opts = Options(row.Key, false);
        if (opts.Count == 0) return [];
        var rng = new Random(unchecked(seed * 1_000_003 ^ (int)Fnv(row.Key)));
        var order = Enumerable.Range(0, opts.Count).ToArray();
        for (int i = order.Length - 1; i > 0; i--) { int j = rng.Next(i + 1); (order[i], order[j]) = (order[j], order[i]); }
        var res = new List<(Take, VoiceClip?)>();
        for (int i = 0; i < row.Takes.Count; i++)
            if (!row.Takes[i].Locked) res.Add((row.Takes[i], Find(opts[order[i % order.Length]].Cue)));
        return res;
    }

    /// The clip, then the same bank's other clips of its category, best fit for the row first.
    List<VoiceClip> Cycle(Row row, VoiceClip clip)
    {
        var same = _lib.ClipsOf(_studio, clip.BankPath ?? _auto.Bank.BankPath).Where(c => c.Category == clip.Category && c.Name != clip.Name);
        return [clip, .. same.OrderBy(c => VoiceSwap.Score(c, row.Seconds, row.Loudness)).ThenBy(c => c.Name, StringComparer.Ordinal)];
    }

    // ------------------------------------------------------------------ clips

    List<VoiceClip> SourceClips() => _lib.ClipsOf(_studio, _auto.Bank.BankPath);

    VoiceClip? Find(string cue) =>
        SourceClips().FirstOrDefault(c => c.Name == cue) ?? _lib.Find(_studio, cue, _language);

    /// Best match first: the row's own category / tier, then the closest duration (VoiceSwap.Score), then the name.
    IEnumerable<VoiceClip> Ranked(Row row, IEnumerable<VoiceClip> clips)
    {
        double sec = row.Seconds; float loud = row.Loudness;
        return clips.Select(c => (c, Rank: Rank(row, c), Score: VoiceSwap.Score(c, sec, loud)))
                    .OrderBy(x => x.Rank).ThenBy(x => x.Score).ThenBy(x => x.c.Name, StringComparer.Ordinal).Select(x => x.c);
    }

    int Rank(Row row, VoiceClip c)
    {
        if (VoiceLibrary.IsLinkBank(c.BankPath))
            return Kind == VoiceTargetKind.Link && row.Category != null && VoiceSwap.GroupOf(c.Category) == row.Category ? 0 : row.Tiers.Length;
        for (int t = 0; t < row.Tiers.Length; t++)
            if (row.Tiers[t].Any(w => VoiceSwap.CategoryIs(c.Category, w))) return t;
        return row.Tiers.Length;
    }

    /// A clip for the lists, with its number among its bank's clips of the same kind (the list says "Angry #2").
    VoiceClipOption Option(VoiceClip c)
    {
        string bank = BankName(c.BankPath!);
        return new VoiceClipOption(c.Name, bank, VoiceNames.Voice(bank), c.Category, c.Seconds, c.Streamed, _lib.NumberOf(_studio, c));
    }

    static string BankName(string bankPath) => Path.GetFileName(bankPath).Split('.')[0];

    // ------------------------------------------------------------------ who shares an NPC voice

    List<string> FindSharedWith()
    {
        string type = VoiceTypeOf(TargetBank);
        string own = _targetId;
        var m = Regex.Match(own, "^(Npc_[A-Za-z]+)_[A-Z]{2}_(.+)$");          // Npc_Hylia_WC_Malon_Child -> Npc_Hylia_Malon_Child
        string norm = m.Success ? m.Groups[1].Value + "_" + m.Groups[2].Value : own;
        bool Mine(string a) => a == own || a == norm || Regex.IsMatch(a, $"^({Regex.Escape(own)}|{Regex.Escape(norm)})_\\d+$");
        string ownName = FriendlyNames.For(norm);
        return _lib.ActorVoiceTypes(_studio).Where(kv => kv.Value == type && !Mine(kv.Key))
                   .Select(kv => FriendlyNames.For(kv.Key)).Where(n => n != ownName && n != FriendlyNames.For(own))
                   .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// "NV_Malon_Child" -> "Malon_Child"; "NV_USen_Custom_Saria" -> "Custom_Saria" (the VoiceTypeInfo name).
    internal static string VoiceTypeOf(string bankName)
    {
        string n = bankName.StartsWith("NV_", StringComparison.Ordinal) ? bankName[3..] : bankName;
        return Regex.Replace(n, "^[A-Z]{2}[a-z]{2}_(?=Custom_)", "");
    }

    // ------------------------------------------------------------------ rows: Link

    static readonly string[] LinkTabs = ["Attacks", "Damage", "Falls", "Jumps", "Effort", "Magic", "Horse", "Other"];
    static readonly string[] NpcTabsOrder = ["Talk", "Feelings", "Pain", "Other"];
    static IReadOnlyList<string> Tabs(VoiceTargetKind kind) => kind == VoiceTargetKind.Link ? LinkTabs : NpcTabsOrder;

    /// VoiceSwap's groups in the order rows are listed.
    static readonly string[] LinkGroupOrder =
        ["AttackL", "AttackS", "Throw", "DamageS", "DamageL", "Death", "Guard", "Fall", "Jump", "Effort", "Breath", "MagicCharge", "MagicShoot",
         "Horse", "Happy", "Surprised", "Stretch", "Talk", "Call", "Sad", "Idle"];

    static string LinkTab(string? group) => group switch
    {
        "AttackL" or "AttackS" or "Throw" => "Attacks",
        "DamageS" or "DamageL" or "Death" or "Guard" => "Damage",
        "Fall" => "Falls",
        "Jump" => "Jumps",
        "Effort" or "Breath" => "Effort",
        "MagicCharge" or "MagicShoot" => "Magic",
        "Horse" => "Horse",
        _ => "Other",
    };

    /// The row a Link family is on: Push_03_alt with Push, every Wait / Wait_NN set in one idle row, the adult's
    /// DinsFire_01_Charge / _02_Charge in one row per spell and phase.
    internal static string LinkRowKey(string shortFamily)
    {
        if (Regex.IsMatch(shortFamily, @"^Wait(_\d+)?$")) return "Wait";
        var spell = Regex.Match(shortFamily, @"^(DinsFire|FaroresWind|NayrsLove)_\d+_(Charge|Shoot)$");
        if (spell.Success) return $"{spell.Groups[1].Value}_{spell.Groups[2].Value}";
        var alt = Regex.Match(shortFamily, @"^(.+)_\d+_alt$");
        return alt.Success ? alt.Groups[1].Value : shortFamily;
    }

    static List<Row> LinkRows(VoicePlan plan)
    {
        string pfx = plan.Target == "Player_Child" ? "Vo_PlChild_" : "Vo_PlAdult_";
        var byKey = new Dictionary<string, List<(VoiceCueChoice Cue, string Family)>>(StringComparer.Ordinal);
        foreach (var c in plan.Cues)
        {
            string fam = c.Family.StartsWith(pfx, StringComparison.Ordinal) ? c.Family[pfx.Length..] : c.Family;
            if (fam.StartsWith("Dm_", StringComparison.Ordinal)) continue;      // cutscene lines: VoiceSwap keeps them, the editor hides them
            string key = LinkRowKey(fam);
            if (!byKey.TryGetValue(key, out var l)) byKey[key] = l = [];
            l.Add((c, fam));
        }
        var rows = new List<Row>();
        foreach (var (key, cues) in byKey)
        {
            string? group = cues.Where(x => x.Family == key).Select(x => x.Cue.Group).FirstOrDefault(g => g != null)
                            ?? cues.Select(x => x.Cue.Group).FirstOrDefault(g => g != null);
            string[][] tiers = group != null && group != "Idle" && VoiceSwap.Tiers.TryGetValue(group, out var t) ? t : [];
            var row = new Row(key, LinkLabel(key), LinkTab(group), group, tiers);
            foreach (var (c, _) in cues.OrderBy(x => x.Cue.Cue, StringComparer.Ordinal))
                row.Takes.Add(new Take(c.Cue, c.Seconds, c.Loudness, c.Source));
            rows.Add(row);
        }
        return rows.OrderBy(r => Array.IndexOf(LinkTabs, r.Group))
                   .ThenBy(r => r.Category is { } g ? Array.IndexOf(LinkGroupOrder, g) : LinkGroupOrder.Length)
                   .ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// The row's name: the action in plain words (<see cref="VoiceNames.LinkAction"/>).
    static string LinkLabel(string key) => VoiceNames.LinkAction(key);

    // ------------------------------------------------------------------ rows: NPC

    static List<Row> NpcRows(VoicePlan plan)
    {
        var rows = new List<Row>();
        foreach (var g in plan.Cues.Where(c => c.Group != null).GroupBy(c => c.Group!))
        {
            var row = new Row(g.Key, NpcLabel(g.Key), NpcTab(g.Key), g.Key, [[g.Key], .. VoiceSwap.NpcTiers(g.Key)]);
            foreach (var c in g.OrderBy(c => c.Cue, StringComparer.Ordinal)) row.Takes.Add(new Take(c.Cue, c.Seconds, c.Loudness, c.Source));
            rows.Add(row);
        }
        return rows.OrderBy(r => Array.IndexOf(NpcTabsOrder, r.Group)).ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static string NpcTab(string category)
    {
        if (Regex.IsMatch(category, "^(Talk|Greeting|Question|Reply|Chatting|Call|Command|Yell|Soldier_)")) return "Talk";
        if (Regex.IsMatch(category, "^(Painful|Damage|Scream|Unconscious|FriendUnconscious|Die|Down|Collide|Falling|ThrownR)|_Damage$|Scream$")) return "Pain";
        if (Regex.IsMatch(category, "^(Happy|Sad|Angry|Laugh|Surprise|PanicSurprise|Think|Notice|Ease|Scare|Sigh|Impressed|GoMad|Humming|Satisf|Shiver|Regain)")) return "Feelings";
        return "Other";
    }

    /// The row's name: the category in plain words (<see cref="VoiceNames.Category"/>).
    internal static string NpcLabel(string category) => VoiceNames.Category(category);

    static double Median(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        return v.Count == 0 ? 0 : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    static uint Fnv(string s)
    {
        uint h = 2166136261;
        foreach (char c in s) { h ^= c; h *= 16777619; }
        return h;
    }
}

/// Every voice clip in the game, read once per game dump (shared by Studios on the same dump): each NV bank's gameplay
/// clips and Link's own (Vo_PlChild_ / Vo_PlAdult_, cutscene families and stereo cues left out), plus which voice type
/// each Npc_ actor's VoiceParam names.
internal sealed class VoiceLibrary
{
    const string Res = "Sound/Resource/";
    static readonly Dictionary<string, VoiceLibrary> Cache = new(StringComparer.Ordinal);

    readonly Dictionary<string, List<VoiceClip>> _clips = new(StringComparer.Ordinal);
    readonly Dictionary<string, List<VoiceClip>> _all = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, VoiceClip>> _allByName = new(StringComparer.Ordinal);
    Dictionary<string, string>? _actorTypes;
    List<string>? _banks;

    public static VoiceLibrary For(Studio studio)
    {
        string key = studio.DumpKey;
        lock (Cache)
        {
            if (!Cache.TryGetValue(key, out var lib))
            {
                if (Cache.Count > 2) Cache.Clear();
                Cache[key] = lib = new VoiceLibrary();
            }
            return lib;
        }
    }

    public static bool IsLinkBank(string? bankPath) => bankPath is $"{Res}Player_Child.bars.zs" or $"{Res}Player_Adult.bars.zs";

    /// Every NV bank in the game (all languages).
    List<string> Banks(Mods.VanillaStore van)
    {
        lock (this)
            return _banks ??= van.Paths.Where(p => p.StartsWith(Res + "NV_", StringComparison.Ordinal) && p.EndsWith(".bars.zs", StringComparison.Ordinal) && !p.Contains("/Stream/"))
                                 .Order(StringComparer.Ordinal).ToList();
    }

    /// A bank's clips (gameplay only), read once.
    public List<VoiceClip> ClipsOf(Studio studio, string bankPath)
    {
        lock (_clips) if (_clips.TryGetValue(bankPath, out var hit)) return hit;
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        List<VoiceClip> clips;
        var raw = van.Read(bankPath);
        if (raw == null) clips = [];
        else
        {
            var bars = Audio.AudioBars.Parse(studio.Game.Decompress(raw, bankPath));
            string name = Path.GetFileName(bankPath).Split('.')[0];
            if (IsLinkBank(bankPath))
            {
                string pfx = name == "Player_Child" ? "Vo_PlChild_" : "Vo_PlAdult_";
                clips = [];
                foreach (var e in bars.Entries)
                {
                    if (!e.Name.StartsWith(pfx, StringComparison.Ordinal) || e.Info is not { Channels: 1 } || e.Type is not (2 or 3)) continue;
                    string fam = VoiceSwap.FamilyOf(e.Name)[pfx.Length..];
                    if (fam.StartsWith("Dm_", StringComparison.Ordinal)) continue;
                    if (e.Type == 3 && !van.Exists($"{Res}Stream/{e.Name}.bwav")) continue;
                    clips.Add(new VoiceClip(e.Name, fam, e.Seconds, e.Loudness, e.Type, bankPath));
                }
            }
            else clips = VoiceSwap.GameplayClips(van, bars, name + "_", bankPath);
        }
        lock (_clips) _clips[bankPath] = clips;
        return clips;
    }

    readonly Dictionary<string, Dictionary<string, int>> _numbers = new(StringComparer.Ordinal);

    /// A clip's place, from 1, among its bank's clips of the same kind (the same name in the list: Wait_13 counts
    /// with Wait, and RollAttackDamage_B with RollAttackDamage_S, both "Rolling Into a Wall"), in name order: the house
    /// numbering (<see cref="Text.NameRules.Takes"/>), which the Audio list uses too, so a clip has one number in both.
    /// For the lists' names only. 0 when the bank isn't known.
    public int NumberOf(Studio studio, VoiceClip clip)
    {
        if (clip.BankPath is not { } path) return 0;
        Dictionary<string, int>? numbers;
        lock (_numbers) _numbers.TryGetValue(path, out numbers);
        if (numbers == null)
        {
            string bank = Path.GetFileName(path).Split('.')[0];
            numbers = Text.NameRules.Takes(ClipsOf(studio, path), c => c.Name, c => VoiceNames.ClipKind(bank, c.Category));
            lock (_numbers) _numbers[path] = numbers;
        }
        return numbers.GetValueOrDefault(clip.Name);
    }

    /// Every gameplay clip of every NV bank (one language per Custom type: <paramref name="language"/>, else USen, else
    /// any), then Link's own.
    public List<VoiceClip> All(Studio studio, string language)
    {
        lock (_all) if (_all.TryGetValue(language, out var hit)) return hit;
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var banks = Banks(van);
        var picked = new List<string>();
        var custom = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var b in banks)
        {
            string n = Path.GetFileName(b).Split('.')[0];
            var m = Regex.Match(n, "^NV_([A-Z]{2}[a-z]{2})_(Custom_.+)$");
            if (!m.Success) { picked.Add(b); continue; }
            if (!custom.TryGetValue(m.Groups[2].Value, out var l)) custom[m.Groups[2].Value] = l = [];
            l.Add(b);
        }
        foreach (var (type, list) in custom)
            picked.Add(list.FirstOrDefault(b => b.EndsWith($"/NV_{language}_{type}.bars.zs", StringComparison.Ordinal))
                       ?? list.FirstOrDefault(b => b.EndsWith($"/NV_{VoiceSwap.DefaultLanguage}_{type}.bars.zs", StringComparison.Ordinal))
                       ?? list[0]);
        picked.Sort(StringComparer.Ordinal);
        picked.Add($"{Res}Player_Child.bars.zs");
        picked.Add($"{Res}Player_Adult.bars.zs");
        var all = picked.SelectMany(b => ClipsOf(studio, b)).ToList();
        var byName = new Dictionary<string, VoiceClip>(StringComparer.Ordinal);
        foreach (var c in all) byName.TryAdd(c.Name, c);
        lock (_all) { _all[language] = all; _allByName[language] = byName; }
        return all;
    }

    /// A clip by its full cue name, in any bank (also another language's).
    public VoiceClip? Find(Studio studio, string cue, string language)
    {
        All(studio, language);
        lock (_all) if (_allByName[language].TryGetValue(cue, out var hit)) return hit;
        var van = studio.Vanilla!;
        string? bank = Banks(van).Where(b => cue.StartsWith(Path.GetFileName(b).Split('.')[0] + "_", StringComparison.Ordinal))
                                 .OrderByDescending(b => b.Length).FirstOrDefault();
        return bank == null ? null : ClipsOf(studio, bank).FirstOrDefault(c => c.Name == cue);
    }

    /// Npc_ actor -> the voice type its VoiceParam names ("Malon_Child", "Custom_Saria"), read once.
    public Dictionary<string, string> ActorVoiceTypes(Studio studio)
    {
        lock (this) if (_actorTypes != null) return _actorTypes;
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in van.Paths.Where(p => p.StartsWith("Pack/Actor/Npc_", StringComparison.Ordinal) && p.EndsWith(".pack.zs", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            string actor = p["Pack/Actor/".Length..^".pack.zs".Length];
            try
            {
                if (VoiceSwap.VoiceTypeFromPack(studio.Game.Decompress(van.Read(p)!, p), actor) is { } type) res[actor] = type;
            }
            catch (Exception) { }     // an unreadable pack names no voice (best effort, as VoiceBankFor)
        }
        lock (this) _actorTypes = res;
        return res;
    }
}
