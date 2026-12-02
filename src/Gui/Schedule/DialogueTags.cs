using System.Collections.Concurrent;
using OotModStudio.Dialogue;

namespace OotModStudio.Gui.Schedule;

/// One option that can be written inside dialogue text: its token, the kind of tag, a one-line description
/// (empty when nothing is known), how often the game's lines use it, and how often the shown character's do.
public sealed record TagOption(string Token, string Kind, string Description, int Count, int Here);

/// The tags the game's dialogue uses, read from the lines themselves (never a fixed list): every token of the
/// markup (<see cref="MsbtMarkup"/>) is counted, per message file. Scanned once per language and mod, in the
/// background; kept in memory only.
public sealed class DialogueTags
{
    /// Token -> message file -> uses.
    readonly Dictionary<string, Dictionary<string, int>> _uses;
    public string Language { get; }
    public int Lines { get; }

    DialogueTags(string language, int lines, Dictionary<string, Dictionary<string, int>> uses) { Language = language; Lines = lines; _uses = uses; }

    static readonly ConcurrentDictionary<(string Dump, string Language, string Mod), Lazy<Task<DialogueTags>>> Scans = new();

    /// The scan for a language as a mod has it (null: the game's), of the game dump now open (<see cref="Studio.DumpKey"/>):
    /// started once and shared. A scan that failed (no game dump yet, the dump being changed) is never kept: the
    /// next call starts it again. Nothing touches the game dump on the caller's thread.
    public static Task<DialogueTags> For(Studio studio, string language, string? modRoot) => Task.Run(() =>
    {
        string dump = studio.DumpKey;                       // opens the dump when it is not open: off the caller's thread
        if (dump.Length == 0) throw new InvalidOperationException("The game dump is needed (Settings: game .nup or romfs).");
        var key = (dump, language, string.IsNullOrWhiteSpace(modRoot) ? "" : Path.GetFullPath(modRoot));
        foreach (var old in Scans.Keys) if (old.Dump != dump) Scans.TryRemove(old, out _);     // another dump's: not asked for again
        Lazy<Task<DialogueTags>> Start((string Dump, string Language, string Mod) k) => new(() => Task.Run(() => Scan(studio, k.Language, k.Mod.Length > 0 ? k.Mod : null)));
        var scan = Scans.GetOrAdd(key, Start);
        if (scan.Value is { IsFaulted: true } or { IsCanceled: true })
        {
            Scans.TryRemove(new KeyValuePair<(string, string, string), Lazy<Task<DialogueTags>>>(key, scan));
            scan = Scans.GetOrAdd(key, Start);
        }
        // a scan that fails later is dropped then, so that no caller after it gets the failure
        _ = scan.Value.ContinueWith(t => Scans.TryRemove(new KeyValuePair<(string, string, string), Lazy<Task<DialogueTags>>>(key, scan)),
            CancellationToken.None, TaskContinuationOptions.NotOnRanToCompletion, TaskScheduler.Default);
        return scan.Value;
    });

    static DialogueTags Scan(Studio studio, string language, string? modRoot)
    {
        var lines = DialogueStore.Load(studio, language, modRoot).AllLines();
        return FromMarkup(language, lines.Select(l => (l.File, l.Markup)));
    }

    /// The counts of (file, markup) pairs.
    public static DialogueTags FromMarkup(string language, IEnumerable<(string File, string Markup)> lines)
    {
        var uses = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        int n = 0;
        foreach (var (file, markup) in lines)
        {
            n++;
            foreach (var token in Tokens(markup))
            {
                if (!uses.TryGetValue(token, out var byFile)) uses[token] = byFile = new(StringComparer.OrdinalIgnoreCase);
                byFile[file] = byFile.GetValueOrDefault(file) + 1;
            }
        }
        return new DialogueTags(language, n, uses);
    }

    /// The tag tokens of a line's markup ("{{" and "}}" are braces, not tags).
    public static IEnumerable<string> Tokens(string markup) =>
        MarkupTokens.Read(markup).Where(t => t.Kind == MarkupPiece.Tag && t.Head != "bytes")      // raw bytes are not an option
            .Select(t => t.Raw(markup));

    /// The kind of a token: "anim", "pause", "page", "color", "size", "tag 3.1", or "" for anything else (also for a
    /// {tag} without its group.type, which the writer refuses).
    public static string KindOf(string token)
    {
        string body = token.Trim();
        if (body.StartsWith('{')) body = body[1..];
        if (body.EndsWith('}')) body = body[..^1];
        var (head, arg) = MarkupTokens.Split(body);
        if (head is "tag" or "/tag")
        {
            string groupType = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            return groupType.Length == 0 ? "" : "tag " + groupType;
        }
        return head == "/color" ? "color" : head;
    }

    /// What each token of <see cref="MsbtMarkup.Help"/> means, in its own words, by exact token
    /// ("{pause:1}") and by kind ("pause", "anim", "tag"). "{pause} {pause:1} {pause:2} short/medium/long wait"
    /// gives each pause its own word; "{color:0}…{/color}" names two tokens.
    public static (Dictionary<string, string> ByToken, Dictionary<string, string> ByKind) HelpWords(string help)
    {
        var byToken = new Dictionary<string, string>(StringComparer.Ordinal);
        var byKind = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in help.Split(" · ", StringSplitOptions.RemoveEmptyEntries))
        {
            var words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var tokens = words.TakeWhile(w => w.StartsWith('{')).SelectMany(w => w.Split('…')).Where(t => t.Length > 0).ToList();
            string text = string.Join(' ', words.SkipWhile(w => w.StartsWith('{')));
            if (tokens.Count == 0 || text.Length == 0) continue;
            string lead = text.Split(' ')[0], rest = text[lead.Length..];
            var each = lead.Split('/');
            for (int i = 0; i < tokens.Count; i++)
            {
                string said = each.Length == tokens.Count && tokens.Count > 1 ? each[i] + rest : text;
                byToken.TryAdd(tokens[i], said);
                string kind = tokens[i].StartsWith("{tag", StringComparison.Ordinal) ? "tag" : KindOf(tokens[i]);
                byKind.TryAdd(kind, said);
            }
        }
        return (byToken, byKind);
    }

    static readonly (Dictionary<string, string> ByToken, Dictionary<string, string> ByKind) Help = HelpWords(MsbtMarkup.Help);

    static string Describe(string token, string kind)
    {
        string body = token.Trim('{', '}');
        string arg = MarkupTokens.Split(body).Arg;
        if (Help.ByToken.TryGetValue(token, out var exact) && kind is not ("color" or "size")) return exact;
        string K(string k, string fallback) => Help.ByKind.GetValueOrDefault(k, fallback);
        return kind switch
        {
            "anim" => $"the speaker plays {arg} ({K("anim", "animation")})",
            "color" when body == "/color" => "back to the normal colour",
            "color" => $"{K("color", "colour")} {arg} from here, until {{/color}}",
            "size" => $"{K("size", "text size")} {arg} %",
            "pause" => K("pause", "wait"),
            _ when kind.StartsWith("tag ", StringComparison.Ordinal) => body.StartsWith('/') ? "ends the game tag " + kind[4..] : "a game tag the app has no name for: " + K("tag", "leave it as it is"),
            _ => "",
        };
    }

    /// The options, for a character's message file first: the tokens its lines use come first (by its count), then
    /// everyone's (by count). Generic tags are listed per group and type with their five most common payloads.
    public List<TagOption> Options(string? characterFile = null)
    {
        string? mine = characterFile == null ? null : DialogueStore.FileName(characterFile);
        var rows = new List<TagOption>();
        foreach (var (token, byFile) in _uses)
        {
            string kind = KindOf(token);
            if (kind.Length == 0) continue;
            int count = byFile.Values.Sum(), here = mine != null ? byFile.Where(kv => DialogueStore.FileName(kv.Key).Equals(mine, StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value) : 0;
            rows.Add(new TagOption(token, kind, Describe(token, kind), count, here));
        }
        // a generic group.type: its most common payloads only
        var keep = rows.Where(r => !r.Kind.StartsWith("tag ", StringComparison.Ordinal))
            .Concat(rows.Where(r => r.Kind.StartsWith("tag ", StringComparison.Ordinal)).GroupBy(r => r.Kind).SelectMany(g => g.OrderByDescending(r => r.Here).ThenByDescending(r => r.Count).Take(5)));
        int Order(string kind) => kind switch { "anim" => 0, "pause" => 1, "page" => 2, "color" => 3, "size" => 4, _ => 5 };
        return keep.OrderByDescending(r => r.Here > 0).ThenBy(r => Order(r.Kind)).ThenByDescending(r => r.Here).ThenByDescending(r => r.Count).ThenBy(r => r.Token, StringComparer.Ordinal).ToList();
    }

    /// The options a search keeps: every word in the token, its kind or its description.
    public static IEnumerable<TagOption> Filter(IEnumerable<TagOption> options, string search)
    {
        var words = search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return options.Where(o => words.All(w => o.Token.Contains(w, StringComparison.OrdinalIgnoreCase) || o.Description.Contains(w, StringComparison.OrdinalIgnoreCase) || o.Kind.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }
}
