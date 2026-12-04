using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// link-cap off|on adult|child|dark &lt;mod folder&gt;: "Wear the cap" from the command line (<see cref="LinkCap"/>).
public static class LinkCapCli
{
    public const string Usage = "link-cap off|on adult|child|dark <mod folder>";

    public static int Run(Studio studio, List<string> args)
    {
        bool off = args.Count > 0 && args[0].Equals("off", StringComparison.OrdinalIgnoreCase);
        var wearer = args.Count > 1 ? LinkCap.Wearers.FirstOrDefault(w => w.Key.Equals(args[1], StringComparison.OrdinalIgnoreCase)) : null;
        if (args.Count != 3 || wearer == null || !off && !args[0].Equals("on", StringComparison.OrdinalIgnoreCase)) { Console.Error.WriteLine(Usage); return 1; }
        string mod = Path.GetFullPath(args[2]);
        if (!Directory.Exists(mod)) { Console.Error.WriteLine($"No such mod folder: {mod}"); return 1; }
        try
        {
            LinkCap.Result res;
            using (var writing = ModWrites.Open(studio, ModWrites.For(studio, mod), "Link's cap"))
            {
                res = off ? LinkCap.Off(studio, writing, wearer) : LinkCap.On(studio, writing, wearer);
                writing.Commit();
            }
            foreach (var w in res.Written) Console.WriteLine(File.Exists(w.File) ? $"wrote {w.RomfsPath}" : $"took out {w.RomfsPath}");
            foreach (var s in res.Said) Console.WriteLine(s);
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException) { Console.Error.WriteLine(e.Message); return 2; }
    }
}
