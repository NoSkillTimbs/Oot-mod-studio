namespace OotModStudio.Mods;

/// What a decision of the install plan is about: how that kind of game resource is decided between the mods that
/// are on.
public enum DecisionKind
{
    WholeFile,        // a file the game loads whole: one mod's copy is installed
    Archive,          // a pack (SARC): merged with the game's, per file inside it
    TextPerLine,      // a language's message archive: merged per message line
    RsdbPerRow,       // a game table (RSDB/*.rstbl.byml.zs): merged per row, by __RowId, against the game's
    SoundBankPerCue,  // a sound bank (*.bars.zs): merged per cue against the game's
    PlayerBody,       // who provides the player's body of one age (Resource: Player_Child, Player_Adult)
    VersionFamily,    // two versions of one mod that are on together (Resource: the family's name)
    SizeTable,        // the size table (RESTBL): always rebuilt by the studio from what is installed
    CodePatch,        // code patches (exefs IPS) of two mods that write the same bytes of the program
    EmptyMod,         // a mod that is on and has nothing to install (Resource: the mod's name)
    ClipSwapNotPlayed, // a mod's clip swaps in a set its swapped character doesn't play (Resource: the set's romfs path)
}

/// How a decision came out.
public enum DecisionOutcome
{
    Only,             // one mod changes it: nothing to decide
    Identical,        // every mod ships the same bytes: installed once
    Winner,           // one mod's is used (Winner); the others' are not (Losses say what each lost)
    Merged,           // every mod's changes are in the installed file
    MergedWithLosses, // merged, but some parts two mods changed differently went to the higher mod (Losses)
    Rebuilt,          // made by the studio from what is installed (the size table)
    Flagged,          // nothing is decided by the install: the user is told (a version family, an empty mod)
}

/// What one mod lost in a decision: <paramref name="What"/> (a row id, a file inside a pack, a message line, a cue, a
/// file, "the body") of <paramref name="Mod"/> is not in the game, because <paramref name="To"/>'s is used.
public sealed record PlanLoss(string Mod, string What, string To);

/// One decision of the install plan: for one game resource, which mod's copy the game gets or how the copies were
/// merged, and why. Warnings, the clash card and every other reader read these instead of working the conflict out
/// again from file lists.
public sealed class PlanDecision
{
    /// The romfs path of the file; for a body "Player_Child" / "Player_Adult"; for a family its name; for an empty mod its name.
    public required string Resource { get; init; }
    public required DecisionKind Kind { get; init; }
    /// The mods involved, in load order (the highest first).
    public required IReadOnlyList<LibraryMod> Mods { get; init; }
    public required DecisionOutcome Outcome { get; init; }
    /// The mod whose copy (or body) is used; null for a merge every mod is in, and for flags.
    public LibraryMod? Winner { get; init; }
    /// What each losing mod lost, by name (rows, files inside, lines, cues, the whole file).
    public IReadOnlyList<PlanLoss> Losses { get; init; } = [];
    /// Files of a mod that are left out of the install by this decision (a losing body's own files for that
    /// character): (mod, romfs path).
    public IReadOnlyList<(string Mod, string RomfsPath)> LeftOut { get; init; } = [];
    /// Files of a losing mod that still install and land on the winner (when leaving them out couldn't be proved safe).
    public IReadOnlyList<(string Mod, string RomfsPath)> StillInstalled { get; init; } = [];
    /// Why it came out so, in plain words (always set).
    public required string Reason { get; init; }
    /// What the user should be told, when the decision needs them; null when it doesn't.
    public string? Warning { get; init; }
    /// The clash this decision was made for (a file more than one mod ships); null otherwise.
    public Clash? Clash { get; init; }

    /// The resource in words ("Young Link's actor pack", "the game table EventSetting", "Young Link's body").
    public string What => Kind switch
    {
        DecisionKind.PlayerBody => $"{Describe.Actor(Resource)}'s body",
        DecisionKind.VersionFamily => $"versions of {Resource}",
        DecisionKind.SizeTable => "the size table",
        DecisionKind.CodePatch => $"code patches for {Resource}",
        DecisionKind.EmptyMod => Resource,
        DecisionKind.ClipSwapNotPlayed => $"swapped animations in {Path.GetFileName(Resource).Split('.')[0]}",
        _ => Describe.Path(Resource),
    };

    public bool NeedsAttention => Warning != null;

    public override string ToString() => $"{Describe.Kind(Kind)}: {Resource} -> {Outcome}{(Winner != null ? " (" + Winner.Name + ")" : "")}";
}

/// The decision table of an install plan: one <see cref="PlanDecision"/> per game resource the mods that are on touch.
public sealed class InstallDecisions
{
    readonly List<PlanDecision> _all = [];
    readonly Dictionary<string, PlanDecision> _byFile = new(StringComparer.OrdinalIgnoreCase);

    /// Every decision, in the order they were made (files in path order, then bodies, families and the rest).
    public IReadOnlyList<PlanDecision> All => _all;

    internal void Add(PlanDecision d)
    {
        _all.Add(d);
        if (IsFile(d.Kind)) _byFile[d.Resource] = d;
    }

    /// Puts <paramref name="d"/> in place of the decision on the same file (the text layer going on top of it).
    internal void Replace(PlanDecision d)
    {
        int i = _all.FindIndex(x => IsFile(x.Kind) && x.Resource.Equals(d.Resource, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) _all[i] = d; else _all.Add(d);
        _byFile[d.Resource] = d;
    }

    static bool IsFile(DecisionKind k) => k is DecisionKind.WholeFile or DecisionKind.Archive or DecisionKind.TextPerLine or DecisionKind.RsdbPerRow or DecisionKind.SoundBankPerCue;

    /// The decision on a file (by romfs path); null when no mod that is on touches it.
    public PlanDecision? ForFile(string romfsPath) => _byFile.GetValueOrDefault(romfsPath);

    public IEnumerable<PlanDecision> OfKind(DecisionKind kind) => _all.Where(d => d.Kind == kind);

    /// The decisions more than one mod is in (everything but <see cref="DecisionOutcome.Only"/>).
    public IEnumerable<PlanDecision> Decided => _all.Where(d => d.Outcome != DecisionOutcome.Only);

    /// The decisions a mod is in.
    public IEnumerable<PlanDecision> Involving(string modName) => _all.Where(d => d.Mods.Any(m => m.Name.Equals(modName, StringComparison.OrdinalIgnoreCase)));

    /// The decision on the player's body of an age ("Child", "Adult", or the actor "Player_Child"); null when no mod
    /// that is on changes that body.
    public PlanDecision? Body(string age)
    {
        string actor = age.StartsWith("Player_", StringComparison.Ordinal) ? age : "Player_" + age;
        return _all.FirstOrDefault(d => d.Kind == DecisionKind.PlayerBody && d.Resource == actor);
    }

    /// The mod that provides the player's body of an age; null: the game's own Link.
    public LibraryMod? BodyProvider(string age) => Body(age)?.Winner;

    /// Everything a mod lost, with the decision it lost it in.
    public IEnumerable<(PlanDecision Decision, PlanLoss Loss)> LostBy(string modName) =>
        _all.SelectMany(d => d.Losses.Where(l => l.Mod.Equals(modName, StringComparison.OrdinalIgnoreCase)).Select(l => (d, l)));

    /// The files of a mod that the plan leaves out of the install, with the decision that left them out.
    public IEnumerable<(PlanDecision Decision, string RomfsPath)> LeftOutOf(string modName) =>
        _all.SelectMany(d => d.LeftOut.Where(l => l.Mod.Equals(modName, StringComparison.OrdinalIgnoreCase)).Select(l => (d, l.RomfsPath)));

    /// The warnings of the decisions that need the user, one each.
    public IEnumerable<string> Warnings => _all.Where(d => d.Warning != null).Select(d => d.Warning!);

    /// The warnings of the decisions a mod is in (what the mod's details show).
    public IEnumerable<string> WarningsOf(string modName) => Involving(modName).Where(d => d.Warning != null).Select(d => d.Warning!);

    /// "child: X, adult: Y" for the clash card: who the player is at each age (the game's own Link when no mod changes it).
    public string Bodies =>
        $"child: {BodyProvider("Child")?.Name ?? "Link (the game's)"}, adult: {BodyProvider("Adult")?.Name ?? "Link (the game's)"}";
}
