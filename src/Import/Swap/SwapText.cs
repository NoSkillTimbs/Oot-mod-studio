using OotModStudio.Catalog;
using OotModStudio.Dialogue;
using OotModStudio.Dialogue.TextBox;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// The player swap's text pass (<see cref="SwapOptions.Dialogue"/>): with a character as the player, the game's
/// lines about Link call the player by that character's name and pronouns (<see cref="PlayerText"/>; which words
/// are about Link is the map learned from a hand-made mod). Written into the swap's mod for each language the pass
/// covers (<see cref="PlayerText.Languages"/>, USen and EUen); other languages keep the game's words.
///
/// Each age has its own player: a line of the young era takes the character young Link shows, a line of the adult
/// era the adult one's (read from the mod, <see cref="SwapFacts.Player"/>), and a line that could be either (the
/// quest log, Navi's hints) changes only when both are the same character.
///
/// It merges with the text the mod has: a line still as the game has it, or as an earlier pass wrote it, is
/// rewritten; a line the mod changed otherwise (the user's own edit) is kept as it is. What the pass wrote is kept
/// beside the mod (<see cref="SwapTextRecord"/>, 1.5.3), so a line is the pass's only while it still reads as the
/// pass left it: a user who types the game's own words back keeps them (DLG-C3), and older swap text stays the
/// pass's to change even when the map or the game no longer explain it (DLG-C4). The same record tells the install
/// which lines are the dialogue swap's (<see cref="GameText"/>: they win over other mods' changes to those lines).
/// So swapping again (or to another character) puts the right words in, and swapping Link back puts Link's back.
public static class SwapText
{
    /// What the pass did.
    /// <param name="Rewritten">lines that now read differently from the game's, in the default language</param>
    /// <param name="Changed">lines written this time (any language)</param>
    /// <param name="Kept">lines the mod had changed itself, left as they are (default language)</param>
    /// <param name="EitherAge">lines that could be either age, left as the game has them because the young and
    /// adult players are different characters (default language)</param>
    public sealed record Result(List<ModWrite> Written, int Rewritten, int Changed, int Kept, int EitherAge, PlayerPerson Young, PlayerPerson Adult, List<string> Languages)
    {
        public List<string> Notes { get; } = [];
        /// What went wrong without stopping the pass (a language that couldn't be written, a model that couldn't be
        /// read): each a sentence (DLG-B1, DLG-B4).
        public List<string> Warnings { get; } = [];
        /// Lines of the map the game words differently, left as they are (default language; DLG-C4).
        public int Unknown { get; init; }
        /// Of those, lines an earlier pass wrote that can't be re-worded now (and the player isn't Link): left as the
        /// earlier pass wrote them.
        public int Stranded { get; init; }
        /// Lines whose new words ran off the talk window and were broken again to fit (default language; DLG-B2).
        public int Refitted { get; init; }
        /// The kept lines, the map's lines the game words differently, and the lines still wider than the window
        /// even when broken again ("EventFlowMsg/X:Talk_00"; default language): for the log (DLG-UI2).
        public List<string> KeptLines { get; init; } = [];
        public List<string> UnknownLines { get; init; } = [];
        public List<string> TooWide { get; init; } = [];
        /// The languages that couldn't be written (their warning says why); the others were.
        public List<string> Failed { get; init; } = [];
    }

    /// The character an actor is for the text, with the game's name plate for it (<paramref name="names"/>: the
    /// game's text in the language being written; null: read it). <paramref name="problems"/>: gets a sentence for
    /// what couldn't be read (a model the pronouns would come from).
    public static PlayerPerson Person(Studio studio, string actor, string language, DialogueStore? names = null, List<string>? problems = null)
    {
        if (ModelSwap.IsPlayer(actor)) return PlayerPerson.Link;
        string? plate = null, model = null;
        try { plate = (names ?? DialogueStore.Load(studio, language)).Find(SwapNames.File, actor + SwapNames.Suffix)?.PlainText; }
        catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or InvalidOperationException)
        { problems?.Add($"{actor}'s name plate couldn't be read ({e.Message}), so the text uses the name the studio knows for them."); }
        try { model = ActorIndex.Read(studio, actor, null)?.ModelPath; }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        { problems?.Add($"{actor}'s model couldn't be read ({e.Message}); unless the studio knows them by name, the text can't tell whether to say \"she\" or \"he\" and keeps the game's words."); }
        return PlayerPeople.For(actor, plate, model);
    }

    /// Who plays each age in the mod: <paramref name="player"/> shows <paramref name="sourceActor"/> (the swap being
    /// written), the other player whatever the mod's pack shows (Link when the mod leaves it alone).
    public static (string? Young, string? Adult) Players(Studio studio, string modRoot, string player, string sourceActor, List<string>? problems = null)
    {
        string other = player == "Player_Adult" ? "Player_Child" : "Player_Adult";
        string? otherSource = null;
        try { if (SwapFacts.Player(studio, modRoot, other) is { } s) otherSource = SwapFacts.SourceOf(studio, s); }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException)
        { problems?.Add($"Which character {(other == "Player_Adult" ? "adult" : "young")} Link shows in the mod couldn't be read ({e.Message}), so that age's lines are written for Link."); }
        return player == "Player_Adult" ? (otherSource, sourceActor) : (sourceActor, otherSource);
    }

    /// Rewrites the mod's text for a player swap: <paramref name="player"/> (Player_Child / Player_Adult) now shows
    /// <paramref name="sourceActor"/>. Writes each language archive that changes (backed up, through
    /// <see cref="ModWrites"/>); nothing when the text already reads so. A language that fails doesn't stop the
    /// others: the result has what was written, and a warning names the language (DLG-B1).
    /// <paramref name="progress"/>: the share done and the archive being written.
    public static Result Apply(Studio studio, ModTarget mod, string player, string sourceActor, IProgress<(double Fraction, string File)>? progress = null)
    {
        var problems = new List<string>();
        var (youngActor, adultActor) = Players(studio, mod.Root, player, sourceActor, problems);
        var written = new List<ModWrite>();
        var langs = new List<string>();
        var failed = new List<string>();
        int rewritten = 0, changed = 0, kept = 0, either = 0, unknown = 0, stranded = 0, refitted = 0;
        List<string> keptLines = [], unknownLines = [], tooWide = [];
        PlayerPerson young = PlayerPerson.Link, adult = PlayerPerson.Link;
        var archives = DialogueStore.Archives(studio);
        var record = SwapTextRecord.Read(mod.Root);
        var todo = PlayerText.Languages.Where(archives.ContainsKey).ToList();
        var fitter = new Fitter(studio);
        bool first = true;
        for (int k = 0; k < todo.Count; k++)
        {
            string lang = todo[k], rel = archives[lang];
            progress?.Report(((double)k / todo.Count, rel));
            try
            {
                // one writer of the mod's copy at a time (a write from the Schedules tab may be on another thread: DLG-B3)
                using var held = GameText.Hold(mod.Root, rel);
                var store = DialogueStore.Load(studio, lang, mod.Root);
                if (store.GameProblem is { } gp) throw new InvalidDataException($"the game's own {lang} text couldn't be read beside the mod's ({gp})");
                var names = store.FromMod ? DialogueStore.Load(studio, lang) : store;
                young = youngActor == null ? PlayerPerson.Link : Person(studio, youngActor, lang, names, first ? problems : null);
                adult = adultActor == null ? PlayerPerson.Link : Person(studio, adultActor, lang, names, first ? problems : null);
                var owned = new List<(string File, string Label, byte[]? Bytes)>();
                var lines = new PassLines();
                var count = Pass(store, young, adult, record.Existed ? record : null, owned, lines);
                var (refit, wide) = fitter.Apply(store, owned);
                if (fitter.Problem is { } fp && first) problems.Add($"Whether the new words fit the talk window couldn't be checked ({fp}).");
                if (store.Dirty)
                {
                    var plain = store.LoadedPlain ?? ModdedRomfs.Read(studio, store.RomfsPath, mod.Root)?.Plain ?? throw new FileNotFoundException(store.RomfsPath);
                    int edits = store.Edited.Count;
                    var built = store.BuildArchive(plain, out _);
                    var w = ModWrites.Write(studio, mod, store.RomfsPath, built);
                    DialogueStore.NoteWritten(w.File, built);
                    written.Add(w);
                    changed += edits;
                }
                // the record follows what the mod holds now (only once the language is written): the lines the pass
                // wrote that read differently from the game's (a line as the game has it is nobody's change)
                foreach (var (f, l, b) in owned)
                {
                    if (b == null || store.Find(f, l)?.Game is not { } g || b.AsSpan().SequenceEqual(g)) record.Remove(lang, f, l);
                    else record.Set(lang, f, l, b);
                }
                langs.Add(lang);
                if (lang == DialogueStore.DefaultLanguage || first)
                {
                    rewritten = count.Rewritten; kept = count.Kept; either = count.EitherAge; unknown = count.Unknown; stranded = count.Stranded; refitted = refit;
                    keptLines = lines.Kept; unknownLines = lines.Unknown; tooWide = wide;
                }
                first = false;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                failed.Add(lang);
                problems.Add($"The {lang} text couldn't be changed ({e.Message})" + (written.Count > 0 ? $"; {string.Join(", ", langs)} {(langs.Count == 1 ? "was" : "were")} written." : "."));
            }
        }
        progress?.Report((1, ""));
        try { if (record.Existed || !record.IsEmpty) record.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { problems.Add($"The list of lines the pass wrote ({SwapTextRecord.FileName}) couldn't be saved ({e.Message}); the next swap tells them by the older rule."); }
        var res = new Result(written, rewritten, changed, kept, either, young, adult, langs)
        {
            Unknown = unknown, Stranded = stranded, Refitted = refitted, KeptLines = keptLines, UnknownLines = unknownLines, TooWide = tooWide, Failed = failed,
        };
        res.Warnings.AddRange(problems);
        return res;
    }

    /// What <see cref="Pass"/> did to one language's lines.
    /// <param name="Stranded">lines an earlier pass wrote that the map can't re-word for this game's text, left as
    /// they are because the player isn't Link</param>
    public readonly record struct Counts(int Rewritten, int Changed, int Kept, int EitherAge, int Unknown, int Stranded = 0);

    /// The lines behind <see cref="Counts"/> ("EventFlowMsg/X:Talk_00").
    public sealed class PassLines
    {
        public List<string> Kept { get; } = [];
        public List<string> Unknown { get; } = [];
    }

    /// Stages the pass in one language's store (read from the mod): every line of the map, re-worded for the
    /// player of its era, where the store still has the game's text or an earlier pass's. Nothing is written.
    /// <paramref name="record"/>: what earlier passes wrote into the mod (null: no record, the older rule: a line
    /// that reads as the game's, or as some character's wording, is the pass's). <paramref name="owned"/>: gets each
    /// line the pass now holds (its bytes) or gave up (null bytes: the user's), for the record.
    public static Counts Pass(DialogueStore store, PlayerPerson young, PlayerPerson adult, SwapTextRecord? record = null, List<(string File, string Label, byte[]? Bytes)>? owned = null, PassLines? lines = null)
    {
        int rewritten = 0, changed = 0, kept = 0, either = 0, unknown = 0, stranded = 0;
        string lang = store.Language;
        var others = PlayerPeople.Known.ToList();
        PlayerPerson? lastMatch = null;
        foreach (var group in PlayerText.Map.GroupBy(l => l.Reference, StringComparer.Ordinal))
        {
            var first = group.First();
            if (store.Find(first.File, first.Label) is not { } line) continue;
            var game = line.Game;
            if (game == null) continue;
            var now = line.Bytes;
            uint? mine = record?.HashOf(lang, first.File, first.Label);
            uint hash = PlayerText.Hash(game);
            if (group.FirstOrDefault(l => l.Hash == hash) is not { } entry)
            {
                // the game words it differently (a game update): the map can't re-word it
                unknown++; lines?.Unknown.Add(first.Reference);
                if (mine is uint m0 && PlayerText.Hash(now) == m0 && !now.AsSpan().SequenceEqual(game))
                {
                    // the pass's own older text: Link's words (the game's) go back when the line's player is Link again
                    if (Who(first.Era).IsLink) { store.SetBytes(line, game); changed++; owned?.Add((first.File, first.Label, game)); }
                    else stranded++;
                }
                continue;
            }
            var who = Who(entry.Era);
            if (entry.Era == PlayerEra.Any && young != adult) either++;
            string gameMarkup = MsbtMarkup.ToMarkup(game);
            var pieces = PlayerText.Pieces(gameMarkup);
            var wantMarkup = PlayerText.Rewrite(gameMarkup, pieces, entry, who);
            if (wantMarkup == null) { unknown++; lines?.Unknown.Add(first.Reference); continue; }
            var want = ReferenceEquals(wantMarkup, gameMarkup) ? game : MsbtMarkup.FromMarkup(wantMarkup);
            bool differs = !want.AsSpan().SequenceEqual(game);
            if (now.AsSpan().SequenceEqual(want)) { if (differs) rewritten++; owned?.Add((first.File, first.Label, want)); continue; }
            bool isGame = now.AsSpan().SequenceEqual(game);
            // with a record: the pass's while it reads as the pass left it (or as a pass words it for someone else:
            // a backup put back); typed back to the game's words, it is the user's. Without: the game's text, or
            // what a pass wrote for any character
            bool ours = mine is uint h
                ? PlayerText.Hash(now) == h || (!isGame && Someones(gameMarkup, pieces, entry, game, now))
                : isGame || Someones(gameMarkup, pieces, entry, game, now);
            if (!ours) { kept++; lines?.Kept.Add(first.Reference); owned?.Add((first.File, first.Label, null)); continue; }
            store.SetBytes(line, want);
            changed++;
            if (differs) rewritten++;
            owned?.Add((first.File, first.Label, want));
        }
        return new Counts(rewritten, changed, kept, either, unknown, stranded);

        PlayerPerson Who(PlayerEra era) => era switch { PlayerEra.Child => young, PlayerEra.Adult => adult, _ => young == adult ? young : PlayerPerson.Link };

        // the line reads as the pass words it for some character: the one that matched last is tried first, and each
        // wording is made once (a line without the name reads the same for every "she", and for every "he"; DLG-P2)
        bool Someones(string gameMarkup, List<PlayerText.Piece> pieces, PlayerLine entry, byte[] game, byte[] now)
        {
            string nowMarkup = MsbtMarkup.ToMarkup(now);
            bool Reads(PlayerPerson p)
            {
                var r = PlayerText.Rewrite(gameMarkup, pieces, entry, p);
                return r != null && r == nowMarkup && (ReferenceEquals(r, gameMarkup) ? game : MsbtMarkup.FromMarkup(r)).AsSpan().SequenceEqual(now);
            }
            if (lastMatch != null && Reads(lastMatch)) return true;
            bool named = entry.Words.Any(w => w.IsName);
            var tried = new HashSet<(string?, bool)>();
            foreach (var p in others)
            {
                if (!tried.Add((named ? p.Name : null, p.Pronouns == Pronouns.She))) continue;
                if (Reads(p)) { lastMatch = p; return true; }
            }
            return false;
        }
    }

    /// The talk window check of the pass's new words (DLG-B2): a line it changed whose new words run off the window
    /// (a longer name than Link's: "Kaepora Gaebora") is broken again to fit, when the game's own line fits; a line
    /// still too wide is listed. The window's measure is read once per pass, and only when a line got longer.
    sealed class Fitter(Studio studio)
    {
        TextFit? _fit;
        bool _tried;
        public string? Problem { get; private set; }

        TextFit? Measure()
        {
            if (_tried) return _fit;
            _tried = true;
            try { _fit = TextFit.For(TextBoxAssets.LoadAsync(studio).GetAwaiter().GetResult()); }
            catch (Exception e) when (e is not OutOfMemoryException) { Problem = e.Message; }
            return _fit;
        }

        public (int Refitted, List<string> TooWide) Apply(DialogueStore store, List<(string File, string Label, byte[]? Bytes)> owned)
        {
            int refitted = 0;
            var wide = new List<string>();
            for (int i = 0; i < owned.Count; i++)
            {
                var (f, l, b) = owned[i];
                if (b == null || store.Find(f, l) is not { Game: { } game } line || b.AsSpan().SequenceEqual(game)) continue;
                if (DialogueSession.ElsewhereNote(line) != null) continue;                              // not a talk window line
                if (MsbtMarkup.PlainText(b).Length <= MsbtMarkup.PlainText(game).Length) continue;      // no longer than the game's
                if (Measure() is not { } fit) break;
                string markup = MsbtMarkup.ToMarkup(b);
                if (!fit.CanMeasure(markup) || fit.Fits(markup) || !fit.Fits(MsbtMarkup.ToMarkup(game))) continue;
                string fitted = fit.Fit(markup);
                if (fitted != markup && fit.Fits(fitted))
                {
                    var fb = MsbtMarkup.FromMarkup(fitted);
                    store.SetBytes(line, fb);
                    owned[i] = (f, l, fb);
                    refitted++;
                }
                else wide.Add(line.Reference);
            }
            return (refitted, wide);
        }
    }

    /// A step's own progress (0 to 1) shown as a part of the whole meter (<paramref name="from"/> to
    /// <paramref name="to"/>), and never lower than what it last showed: the swap's files fill the meter up to
    /// <see cref="TextShareFrom"/>, and the text pass fills the rest instead of starting again at 0 (TXT-B6).
    /// Null in, null out.
    public static IProgress<(double Fraction, string File)>? SubRange(IProgress<(double Fraction, string File)>? progress, double from, double to) =>
        progress == null ? null : new Part(progress, from, to);

    /// Where the text pass starts on a swap's meter: the files before it fill 0 to here, the text the rest.
    public const double TextShareFrom = 0.95;

    sealed class Part(IProgress<(double Fraction, string File)> whole, double from, double to) : IProgress<(double Fraction, string File)>
    {
        readonly double _from = from;
        double _last = from;
        public void Report((double Fraction, string File) value)
        {
            double at = _from + (to - _from) * Math.Clamp(value.Fraction, 0, 1);
            lock (this) { if (at < _last) at = _last; _last = at; }
            whole.Report((at, value.File));
        }
    }

    /// The swap's call (<see cref="ModelSwap.Write"/>): runs the pass for a player swap and puts what it wrote, and
    /// its notes, in the swap's result. A failure is a warning: the swap itself is written. Each warning is also a
    /// "Dialogue: …" note, so the swap's card shows it (DLG-B4).
    public static Result? Write(Studio studio, SwapPlan plan, ModTarget target, SwapResult res, IProgress<(double Fraction, string File)>? progress = null)
    {
        if (plan.Player is not { } player) return null;
        try
        {
            var r = Apply(studio, target, player, plan.SourceActor, progress);
            res.Written.AddRange(r.Written);
            res.Notes.AddRange(Notes(r));
            foreach (var w in r.Warnings) { res.Warnings.Add("The dialogue: " + w); res.Notes.Add("Dialogue: a problem: " + w); }
            return r;
        }
        catch (Exception e)
        {
            res.Warnings.Add("The dialogue couldn't be changed for the new player: " + e.Message);
            res.Notes.Add("Dialogue: the text couldn't be changed for the new player: " + e.Message);
            return null;
        }
    }

    /// A player swap with the dialogue switch off (DLG-C4): the text is left as it is, and when an earlier swap
    /// with it on changed the mod's text, the result says so (the lines still name that character). For
    /// <see cref="ModelSwap.Write"/> to call where the switch is read; nothing when the switch is on or the mod's text
    /// was never changed by the pass.
    public static void NoteWhenOff(SwapPlan plan, ModTarget target, SwapResult res)
    {
        if (plan.Player == null || plan.Options.Dialogue) return;
        var record = SwapTextRecord.Read(target.Root);
        int n = record.Count(DialogueStore.DefaultLanguage);
        if (n == 0) return;
        res.Notes.Add($"Dialogue: the dialogue switch was off, so the {n} line{(n == 1 ? "" : "s")} an earlier swap changed {(n == 1 ? "reads" : "read")} as that swap left {(n == 1 ? "it" : "them")} (the name and pronouns of the character it swapped in). Swap again with the switch on to change them.");
    }

    /// The swap result's note:"Dialogue: 412 lines now call Malon "she" and use her name (USen, EUen; …)". The
    /// lines behind the counts (kept, the map's unknown, still too wide) follow as indented lines: the log has
    /// them, the card doesn't (DLG-UI2).
    public static List<string> Notes(Result r)
    {
        var notes = new List<string>();
        string Who(PlayerPerson p) => p.Name ?? "the player";
        var people = new[] { r.Young, r.Adult }.Where(p => !p.IsLink).Distinct().ToList();
        string langs = string.Join(", ", r.Languages);
        if (people.Count == 0)
            notes.Add(r.Changed > 0 ? $"Dialogue: Link's lines read as the game has them again ({r.Changed} line(s) put back, {langs})." : "Dialogue: Link is the player, so the text stays as the game has it.");
        else
        {
            string what = string.Join(" and ", people.Select(p =>
                p.Pronouns == Pronouns.She && p.Name != null ? $"call {p.Name} \"she\" and use her name"
                : p.Pronouns == Pronouns.She ? "call the player \"she\" (no name of her own: \"Link\" stays)"
                : p.Name != null ? $"use {p.Name}'s name ({p.Subject}: the gendered words stay)"
                : "stay as they are (no name of their own and no pronouns known)"));
            notes.Add($"Dialogue: {r.Rewritten} lines now {what} ({langs}; the other languages keep the game's words).");
        }
        if (r.EitherAge > 0) notes.Add($"Dialogue: {r.EitherAge} lines that could be said to either age keep the game's words, because young and adult {(r.Young.IsLink || r.Adult.IsLink ? "Link aren't both swapped" : "are different characters")} (swap the other age to {Who(people.FirstOrDefault() ?? r.Young)} too to change them).");
        if (r.Kept > 0) notes.Add($"Dialogue: {r.Kept} lines the mod had already changed itself were kept as they are.");
        if (r.Refitted > 0) notes.Add($"Dialogue: {r.Refitted} line{(r.Refitted == 1 ? "" : "s")} ran off the talk window with the new words and {(r.Refitted == 1 ? "was" : "were")} broken again to fit.");
        if (r.TooWide.Count > 0) notes.Add($"Dialogue: {r.TooWide.Count} line{(r.TooWide.Count == 1 ? " is" : "s are")} still wider than the talk window with the new words; fit {(r.TooWide.Count == 1 ? "it" : "them")} on the Schedules › Lines page (Fit).");
        if (r.Unknown > 0) notes.Add($"Dialogue: {r.Unknown} line{(r.Unknown == 1 ? "" : "s")} about Link read differently in this game than the text the swap learned from, so {(r.Unknown == 1 ? "it was" : "they were")} left as {(r.Unknown == 1 ? "it is" : "they are")}" +
                                     (r.Stranded > 0 ? $" ({r.Stranded} of them still as an earlier swap wrote {(r.Stranded == 1 ? "it" : "them")})." : "."));
        // the references, for the log
        void List(string what, List<string> refs) { if (refs.Count > 0) notes.Add($"  {what}: {string.Join(", ", refs.Take(12))}{(refs.Count > 12 ? $", … ({refs.Count - 12} more)" : "")}"); }
        List("Dialogue lines kept as the mod had them", r.KeptLines);
        List("Dialogue lines the swap's map doesn't know in this game's words", r.UnknownLines);
        List("Dialogue lines still wider than the talk window", r.TooWide);
        return notes;
    }
}
