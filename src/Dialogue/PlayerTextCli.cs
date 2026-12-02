namespace OotModStudio.Dialogue;

/// <c>dialogue player-map &lt;reference mod&gt; [--name Malon] [--write &lt;file&gt;] [--diff &lt;file&gt;]</c>: learns the
/// player text map (<see cref="PlayerText.LearnFromMod"/>) and says what the reference changed, by kind.
public static class PlayerTextCli
{
    public static int Map(Studio studio, List<string> a)
    {
        string? Opt(string name)
        {
            int i = a.IndexOf(name);
            if (i < 0) return null;
            if (i + 1 >= a.Count) throw new ArgumentException(name + " needs a value");
            var v = a[i + 1]; a.RemoveRange(i, 2); return v;
        }
        string name = Opt("--name") ?? "Malon";
        string? write = Opt("--write"), diff = Opt("--diff");
        if (a.Count < 1) throw new ArgumentException("dialogue player-map <reference mod folder> [--name Malon] [--write <file>] [--diff <file>]");
        string root = Path.GetFullPath(a[0]);
        var (all, by) = PlayerText.LearnFromMod(studio, root, name);
        foreach (var (lang, l) in by)
        {
            Console.WriteLine($"{lang}: {l.Changed} lines changed; {l.Lines.Count} have words about Link; {l.Reworded.Count} reworded beyond single words (not learned)");
            foreach (var g in l.Changes.GroupBy(c => c.Kind).OrderBy(g => g.Key))
                Console.WriteLine($"  {g.Key,-8} {g.Count(),5} words in {g.Select(c => c.File + ":" + c.Label).Distinct().Count()} lines");
        }
        Console.WriteLine($"map: {all.Lines.Count} lines ({all.Lines.Count(l => l.Era == PlayerEra.Child)} young, {all.Lines.Count(l => l.Era == PlayerEra.Adult)} adult, {all.Lines.Count(l => l.Era == PlayerEra.Any)} either), " +
                          $"{all.Lines.Sum(l => l.Words.Count)} words ({all.Lines.Sum(l => l.Words.Count(w => w.IsName))} names)");
        Console.WriteLine("word changes (game -> reference), most common first:");
        foreach (var g in all.Changes.GroupBy(c => (c.Kind, c.From, c.To)).OrderByDescending(g => g.Count()).Take(80))
            Console.WriteLine($"  {g.Count(),5} {g.Key.Kind,-8} {g.Key.From} -> {g.Key.To}   e.g. {g.First().File}:{g.First().Label}");
        if (diff != null)
        {
            using var w = new StreamWriter(diff);
            foreach (var c in all.Changes) w.WriteLine($"{c.File}\t{c.Label}\t{c.Kind}\t{c.From}\t{c.To}");
            foreach (var r in all.Reworded) w.WriteLine($"{r.File}\t{r.Label}\tReworded\t\t");
            Console.WriteLine("wrote " + diff);
        }
        if (write != null)
        {
            File.WriteAllText(write, PlayerText.MapSource(all.Lines, $"the {name} reference mod's {string.Join("/", by.Keys)} text against the game's ({string.Join(", ", by.Keys.Select(k => DialogueStore.ArchivePath(studio, k)))})"));
            Console.WriteLine("wrote " + write);
        }
        return 0;
    }
}
