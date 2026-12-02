using System.Text.Json;
using OotModStudio.Workspace;

namespace OotModStudio.Dialogue;

/// Text edits the app keeps between sessions. Every edited or added line that hasn't been written to a mod yet
/// is saved here as you type (%LOCALAPPDATA%\OotModStudio\dialogue_drafts.json) and put back the next time the
/// same text is loaded, still marked as edited. Writing a line to a mod or reverting it takes it out.
///
/// Edits belong to the text they were made on: they are kept per language and per mod whose text was shown (the
/// game's own text is "no mod"), and each remembers the text it was edited from. On load an edit is put back only
/// when the line still reads as it did then; one whose line has changed underneath it (the mod was updated, or the
/// edit comes from the older one-list-per-language file) is not applied over the new text — it stays kept and is
/// handed back as <see cref="Restored.Stale"/> for the user to use or discard. An added line never replaces a
/// line that already has its label.
public sealed class DialogueDrafts
{
    /// The drafts the running app uses; null (tests, command line, screenshots) keeps edits in memory only.
    public static DialogueDrafts? Shared { get; set; }

    /// From: the line's text when the edit was made (null: an added line, or unknown — an edit from the older file).
    public sealed record Draft(string File, string Label, string Markup, bool Added, string? From = null);

    sealed class Set
    {
        public string Language { get; set; } = "";
        /// The mod folder whose text the edits were made on; "": the game's own; "*": unknown (the older file).
        public string Mod { get; set; } = "";
        public List<Draft> Drafts { get; set; } = [];
    }

    sealed class Shape
    {
        public int Version { get; set; } = 2;
        public List<Set> Sets { get; set; } = [];
    }

    const string AnyMod = "*";

    /// The file; null: nothing is written, the drafts live as long as this object (tests, screenshots).
    public string? File { get; }
    readonly object _lock = new();
    Shape? _memory;

    public DialogueDrafts(string? file = null) =>
        File = file ?? Path.Combine(AppPaths.Local, "dialogue_drafts.json");

    DialogueDrafts(bool memory) { File = null; _memory = new Shape(); }

    /// Drafts that are never written anywhere.
    public static DialogueDrafts InMemory() => new(true);

    static string Key(string? mod)
    {
        if (string.IsNullOrWhiteSpace(mod)) return "";
        if (mod == DialogueSession.InGame) return mod;   // "in the game": not a folder
        try { return Path.GetFullPath(mod).TrimEnd('\\', '/'); } catch (Exception) { return mod; }
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    Shape Read()
    {
        if (File == null) return _memory ??= new Shape();
        try
        {
            if (System.IO.File.Exists(File))
            {
                using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(File));
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Version", out _))
                    return root.Deserialize<Shape>() ?? new Shape();
                // the first shape: { "<language>": [ drafts ] } — which mod they were made on was not recorded
                var old = root.Deserialize<Dictionary<string, List<Draft>>>() ?? [];
                var shape = new Shape();
                foreach (var (language, drafts) in old)
                    if (drafts is { Count: > 0 }) shape.Sets.Add(new Set { Language = language, Mod = AnyMod, Drafts = drafts });
                return shape;
            }
        }
        catch
        {
            // unreadable: kept aside, so the next save doesn't write over whatever was in it
            try { System.IO.File.Copy(File, File + ".unreadable", overwrite: true); } catch { }
        }
        return new Shape();
    }

    void Write(Shape all)
    {
        if (File == null) { _memory = all; return; }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            string tmp = File + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(tmp, File, overwrite: true);
        }
        catch { }
    }

    /// The drafts kept for this language and mod (null: the game's own text), with those of the older file, whose
    /// mod is unknown.
    public IReadOnlyList<Draft> For(string language, string? mod = null)
    {
        string key = Key(mod);
        lock (_lock) return Read().Sets.Where(s => s.Language == language && (Same(s.Mod, key) || s.Mod == AnyMod)).SelectMany(s => s.Drafts).ToList();
    }

    /// Where else edits of this language are kept: the mods (""/"the game's own text") other than <paramref name="mod"/>, with how many.
    public IReadOnlyList<(string Mod, int Count)> Elsewhere(string language, string? mod)
    {
        string key = Key(mod);
        lock (_lock) return Read().Sets.Where(s => s.Language == language && s.Mod != AnyMod && !Same(s.Mod, key) && s.Drafts.Count > 0).Select(s => (s.Mod, s.Drafts.Count)).ToList();
    }

    /// Saves the store's unwritten edits as the drafts of its language and of the mod its text came from, together
    /// with the <paramref name="stale"/> ones still waiting for the user (none at all: the entry goes). Drafts of the
    /// older file for this language are folded in: from now on they are this mod's.
    public void Save(DialogueStore store, string? mod = null, IEnumerable<Draft>? stale = null)
    {
        var drafts = store.Edited.Select(l => new Draft(l.File, l.Label, l.Markup, l.Added, l.Added ? null : l.LoadedMarkup)).ToList();
        if (stale != null)
            foreach (var d in stale)
                if (!drafts.Any(x => x.File == d.File && x.Label == d.Label)) drafts.Add(d);
        string key = Key(mod);
        lock (_lock)
        {
            var all = Read();
            int before = all.Sets.Count;
            bool had = all.Sets.RemoveAll(s => s.Language == store.Language && (Same(s.Mod, key) || s.Mod == AnyMod)) > 0;
            if (drafts.Count == 0 && !had) return;
            if (drafts.Count > 0) all.Sets.Add(new Set { Language = store.Language, Mod = key, Drafts = drafts });
            Write(all);
        }
    }

    /// Lines: edits put back. Skipped: drafts that cannot be used at all (the file is gone, the markup doesn't
    /// parse), named. Stale: edits whose line no longer reads as it did when they were made, or added lines whose
    /// label is taken — not applied; the user decides.
    public sealed record Restored(int Lines, List<string> Skipped, List<Draft> Stale);

    /// Puts the drafts of the store's language and of this mod back onto a freshly loaded store. A draft that equals
    /// what the store now has (it was written meanwhile) just isn't an edit any more.
    public Restored Apply(DialogueStore store, string? mod = null)
    {
        int n = 0;
        var skipped = new List<string>();
        var stale = new List<Draft>();
        foreach (var d in For(store.Language, mod))
        {
            try
            {
                var line = store.Find(d.File, d.Label);
                if (line == null)
                {
                    if (!store.HasFile(d.File)) { skipped.Add($"{DialogueStore.Reference(d.File, d.Label)} (no longer in the game's files)"); continue; }
                    if (!d.Added) { stale.Add(d); continue; }                 // the line it edited is gone from this text
                    store.Add(d.File, d.Label, d.Markup);
                    n++;
                }
                else if (line.Markup == d.Markup) continue;                    // already reads like that
                else if (d.Added) stale.Add(d);                                // never over a line that is there
                else if (d.From != null ? line.Markup == d.From : !line.Altered)
                {
                    // the text it was edited from (unknown for the older file: then the game's own text is taken to be it)
                    store.SetMarkup(line, d.Markup);
                    if (line.Edited) n++;
                }
                else stale.Add(d);
            }
            catch (Exception e) when (e is FormatException or ArgumentException or NotSupportedException or InvalidOperationException)
            {
                skipped.Add($"{DialogueStore.Reference(d.File, d.Label)} ({e.Message})");
            }
        }
        return new Restored(n, skipped, stale);
    }
}
