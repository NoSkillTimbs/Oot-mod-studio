using System.Text;
using System.Text.RegularExpressions;
using OotModStudio.Containers;

namespace OotModStudio.Dialogue;

/// What one word of a reference mod's change was.
public enum LearnedKind
{
    /// "Link" -> the reference character's name.
    Name,
    /// he/him/his… -> she/her…
    Pronoun,
    /// boy, son, brother, Mr., sir, lad… -> the female word.
    Noun,
    /// The other way round (she -> he, Malon -> Link, daughter -> son): the reference also turned its own character's
    /// NPC into Link. Not about the player: not learned.
    Reverse,
    /// Anything else (the tunics renamed dresses): not learned.
    Other,
}

/// What <see cref="PlayerText.Learn"/> found: the map lines, and every word change it saw, by kind.
public sealed class PlayerTextLearned
{
    public List<PlayerLine> Lines { get; } = [];
    /// (file, label, kind, game word, reference word) for every word the reference changed.
    public List<(string File, string Label, LearnedKind Kind, string From, string To)> Changes { get; } = [];
    /// Lines the reference reworded beyond single words (different word count): (file, label). Not learned.
    public List<(string File, string Label)> Reworded { get; } = [];
    /// Lines the reference changed (any change).
    public int Changed { get; set; }
}

public static partial class PlayerText
{
    /// Learns the map from a reference mod's text: <paramref name="lines"/> are (file, label, the game's bytes, the
    /// reference's bytes) for a language. A word change counts as a word about Link when it turns one of Link's
    /// gendered words into its female form (<see cref="Gendered"/>) or "Link" into <paramref name="referenceName"/>;
    /// each is kept by its place among that word's occurrences in the line. Lines whose word count changed (reworded
    /// item text) and changes the other way (the reference's own character turned into Link) are reported, not learned.
    /// <paramref name="era"/>: the era of a reference ("EventFlowMsg/X:Label"; see <see cref="Eras"/>).
    public static PlayerTextLearned Learn(IEnumerable<(string File, string Label, byte[] Game, byte[] Mod)> lines, string referenceName, Func<string, PlayerEra> era)
    {
        var res = new PlayerTextLearned();
        foreach (var (file, label, game, mod) in lines)
        {
            if (game.AsSpan().SequenceEqual(mod)) continue;
            res.Changed++;
            var a = Pieces(MsbtMarkup.ToMarkup(game));
            var b = Pieces(MsbtMarkup.ToMarkup(mod));
            if (a.Count != b.Count) { res.Reworded.Add((file, label)); continue; }
            var words = new List<PlayerWord>();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < a.Count; i++)
            {
                int n = -1;
                if (a[i].IsWord) { n = seen.GetValueOrDefault(a[i].Text); seen[a[i].Text] = n + 1; }
                if (a[i].Text == b[i].Text) continue;
                var kind = Classify(a[i], b[i], referenceName);
                res.Changes.Add((file, label, kind, a[i].Text, b[i].Text));
                if (kind is LearnedKind.Name) words.Add(new PlayerWord(a[i].Text, n, NameForm(a[i].Text)));
                else if (kind is LearnedKind.Pronoun or LearnedKind.Noun) words.Add(new PlayerWord(a[i].Text, n, b[i].Text));
            }
            if (words.Count > 0) res.Lines.Add(new PlayerLine(DialogueStore.FileName(file), label, Hash(game), era(DialogueStore.Reference(file, label)), words));
        }
        return res;
    }

    static readonly Regex LinkWord = new(@"^(Link|LINK)('s|'S)?$", RegexOptions.CultureInvariant);

    static string NameForm(string linkWord) => "@" + LinkWord.Match(linkWord).Groups[2].Value;

    static LearnedKind Classify(Piece from, Piece to, string referenceName)
    {
        if (!from.IsWord || !to.IsWord) return LearnedKind.Other;
        if (LinkWord.Match(from.Text) is { Success: true } m)
            return to.Text.Equals(referenceName + m.Groups[2].Value, StringComparison.OrdinalIgnoreCase) ? LearnedKind.Name : LearnedKind.Other;
        string f = from.Text.ToLowerInvariant(), t = to.Text.ToLowerInvariant();
        if (Gendered.TryGetValue(f, out var female) && female.Contains(t)) return PronounWords.Contains(f) ? LearnedKind.Pronoun : LearnedKind.Noun;
        if (Gendered.TryGetValue(t, out var back) && back.Contains(f)) return LearnedKind.Reverse;
        if (t is "master" && f is "miss" || t is "man" && f is "lady") return LearnedKind.Reverse;   // Ingo's "miss" for Malon
        if (LinkWord.IsMatch(to.Text) && from.Text.StartsWith(referenceName, StringComparison.OrdinalIgnoreCase)) return LearnedKind.Reverse;
        return LearnedKind.Other;
    }

    // ------------------------------------------------------------------ eras

    static readonly Regex PlayerAge = new(@"Player_(Child|Adult)(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    static readonly Regex NpcAge = new(@"Npc_[A-Za-z0-9_]*?_(Child|Adult)(?![A-Za-z])", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// The era each line is spoken in, from the game: a message file named for an era ("…_Child", "…_Adult") is that
    /// era's; otherwise the event flows that speak the line say it: the player they show (Player_Child /
    /// Player_Adult, "Dm_Deku_0000_Player_Child"), else the NPCs they show when all are of one era. A line no flow
    /// speaks takes what its file's flows say. Lines the flows don't settle (both eras, none) are
    /// <see cref="PlayerEra.Any"/>. The flows are read from the game's files (every version).
    public static Func<string, PlayerEra> Eras(Studio studio)
    {
        var byRef = new Dictionary<string, (bool C, bool A, bool NC, bool NA)>(StringComparer.Ordinal);
        var byFile = new Dictionary<string, (bool C, bool A, bool NC, bool NA)>(StringComparer.Ordinal);
        static (bool, bool, bool, bool) Or((bool C, bool A, bool NC, bool NA) x, (bool C, bool A, bool NC, bool NA) y) => (x.C | y.C, x.A | y.A, x.NC | y.NC, x.NA | y.NA);
        foreach (var path in DialogueIndex.FlowPaths(studio))
        {
            byte[] plain;
            try { plain = DialogueIndex.ReadFlow(studio, path); } catch (Exception e) when (e is IOException or InvalidDataException) { continue; }
            string text = Encoding.Latin1.GetString(plain);
            (bool C, bool A, bool NC, bool NA) ev = (false, false, false, false);
            foreach (Match m in PlayerAge.Matches(text)) { if (m.Groups[1].Value == "Child") ev.C = true; else ev.A = true; }
            foreach (Match m in NpcAge.Matches(text)) { if (m.Groups[1].Value == "Child") ev.NC = true; else ev.NA = true; }
            foreach (var r in EventFlowFile.ScanBytes(plain))
            {
                byRef[r] = Or(byRef.GetValueOrDefault(r), ev);
                string f = r[..r.IndexOf(':')];
                byFile[f] = Or(byFile.GetValueOrDefault(f), ev);
            }
        }
        static PlayerEra Decide((bool C, bool A, bool NC, bool NA) e, bool npcs) =>
            e.C && !e.A ? PlayerEra.Child : e.A && !e.C ? PlayerEra.Adult
            : !npcs || e.C || e.A ? PlayerEra.Any : e.NC && !e.NA ? PlayerEra.Child : e.NA && !e.NC ? PlayerEra.Adult : PlayerEra.Any;
        return reference =>
        {
            string file = reference[..reference.IndexOf(':')];
            if (FileEra(file) is { } own) return own;
            if (byRef.TryGetValue(reference, out var e)) { var d = Decide(e, true); if (d != PlayerEra.Any || e.C || e.A) return d; }
            return byFile.TryGetValue(file, out var fe) ? Decide(fe, true) : PlayerEra.Any;
        };
    }

    /// The era a message file's name says ("EventFlowMsg/Npc_Kokiri_Mido_Child" -> child), or null.
    public static PlayerEra? FileEra(string file)
    {
        string name = Path.GetFileNameWithoutExtension(file.Replace('\\', '/'));
        foreach (var part in name.Split('_'))
        {
            if (part.Equals("Child", StringComparison.OrdinalIgnoreCase)) return PlayerEra.Child;
            if (part.Equals("Adult", StringComparison.OrdinalIgnoreCase)) return PlayerEra.Adult;
        }
        return null;
    }

    /// Learns the map from a reference mod's message archives (the mod folder holding romfs/Mals/…): for each of
    /// <see cref="Languages"/> it has, its lines against the game's newest archive of that language. The lines of
    /// both are merged: one map line per game wording (the hash tells USen's and EUen's apart where they differ).
    public static (PlayerTextLearned All, Dictionary<string, PlayerTextLearned> ByLanguage) LearnFromMod(Studio studio, string referenceRoot, string referenceName)
    {
        var era = Eras(studio);
        var by = new Dictionary<string, PlayerTextLearned>(StringComparer.Ordinal);
        var merged = new PlayerTextLearned();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var lang in Languages)
        {
            var archives = DialogueStore.Archives(studio);
            if (!archives.TryGetValue(lang, out var gamePath)) continue;
            // the reference's copy: the one for the game's version, else its newest
            string dir = Path.Combine(referenceRoot, "romfs", "Mals");
            string? refFile = Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, lang + ".Product.*.sarc.zs").OrderByDescending(f => Path.GetFileName(f) == Path.GetFileName(gamePath)).ThenByDescending(f => f, StringComparer.Ordinal).FirstOrDefault()
                : null;
            if (refFile == null) continue;
            var theirs = GameSarc.Read(studio.ReadPlain(refFile, gamePath));
            var gameRaw = studio.Vanilla!.Read(gamePath)!;
            var game = GameSarc.Read(Restbl.GameData.IsZstd(gameRaw) ? studio.Game.Decompress(gameRaw, gamePath) : gameRaw);
            IEnumerable<(string, string, byte[], byte[])> Pairs()
            {
                foreach (var (name, data) in theirs.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!name.EndsWith(".msbt", StringComparison.OrdinalIgnoreCase) || !game.TryGetValue(name, out var gd)) continue;
                    var m = MsbtFile.Parse(data);
                    var g = MsbtFile.Parse(gd);
                    foreach (var e in m.Entries())
                        if (g.Get(e.Label) is { } gb) yield return (name, e.Label, gb, e.Bytes);
                }
            }
            var learned = Learn(Pairs(), referenceName, era);
            by[lang] = learned;
            foreach (var l in learned.Lines)
                if (keys.Add(l.Reference + " " + l.Hash.ToString("X8"))) merged.Lines.Add(l);
            if (merged.Changes.Count == 0) { merged.Changes.AddRange(learned.Changes); merged.Reworded.AddRange(learned.Reworded); merged.Changed = learned.Changed; }
        }
        merged.Lines.Sort((x, y) => string.CompareOrdinal(x.Reference, y.Reference) is var c && c != 0 ? c : x.Hash.CompareTo(y.Hash));
        return (merged, by);
    }

    /// The source of <see cref="PlayerTextMap"/> for the learned lines.
    public static string MapSource(IEnumerable<PlayerLine> lines, string from)
    {
        var sb = new StringBuilder();
        sb.Append("// Generated by `dialogue player-map` (PlayerText.LearnFromMod): do not edit by hand.\n");
        sb.Append("// Learned from ").Append(from).Append(".\n");
        sb.Append("namespace OotModStudio.Dialogue;\n\n");
        sb.Append("/// The words of the game's text that refer to Link (see <see cref=\"PlayerText\"/>), one line per message line:\n");
        sb.Append("/// \"&lt;file&gt;:&lt;label&gt; &lt;hash of the game text&gt; &lt;era C/A/-&gt; &lt;word&gt;#&lt;n&gt;&gt;&lt;female form, @ for the name&gt; …\".\n");
        sb.Append("static class PlayerTextMap\n{\n    public const string Data = \"\"\"\n");
        foreach (var l in PlayerText.Format(lines).Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.Append("        ").Append(l).Append('\n');
        sb.Append("        \"\"\";\n}\n");
        return sb.ToString();
    }
}
