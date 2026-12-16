namespace OotModStudio.Sound.Audio;

/// "Export all…": the game's own sounds as .wav files, one folder per category and group. Each bank is read once.
/// A file already there is left as it is, so a cancelled export carries on where it stopped.
public static class AudioExport
{
    public sealed record Result(int Written, int AlreadyThere, IReadOnlyList<string> Problems);

    /// The size the .wav files take (16-bit).
    public static long Bytes(IEnumerable<AudioEntry> entries) =>
        entries.Sum(e => 68L + (long)(e.Seconds * (e.SampleRate > 0 ? e.SampleRate : 48000)) * e.Channels * 2);

    /// Where each sound goes under the folder: "Voices\Young Link\Angry #1.wav".
    public static List<(AudioEntry Entry, string Path)> Plan(IEnumerable<AudioEntry> entries)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var res = new List<(AudioEntry, string)>();
        foreach (var e in entries)
        {
            string dir = Path.Combine(Safe(AudioCatalog.CategoryName(e.Category)), Safe(e.Group));
            string file = Path.Combine(dir, Safe(e.Name) + ".wav");
            if (!used.Add(file)) used.Add(file = Path.Combine(dir, $"{Safe(e.Name)} [{Safe(e.Cue)}].wav"));
            res.Add((e, file));
        }
        return res;
    }

    static string Safe(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, c == ':' ? '-' : '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "Sound" : name;
    }

    public static Result All(Studio studio, IEnumerable<AudioEntry> entries, string folder, Action<int, int>? progress = null, CancellationToken cancel = default)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var plan = Plan(entries);
        int done = 0, written = 0, there = 0;
        var problems = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var reading = new object();   // the dump is read by one at a time; unpacking and decoding run side by side
        byte[]? Read(string path) { lock (reading) return van.Read(path); }
        var options = Workspace.Throttle.CpuOptions();
        options.CancellationToken = cancel;
        Parallel.ForEach(plan.GroupBy(p => p.Entry.Banks[0]), options, bankSounds =>
        {
            AudioBars? bars = null;
            string? bankProblem = null;
            foreach (var (e, relative) in bankSounds)
            {
                cancel.ThrowIfCancellationRequested();
                string file = Path.Combine(folder, relative);
                try
                {
                    if (File.Exists(file)) { Interlocked.Increment(ref there); continue; }
                    if (bars == null && bankProblem == null)
                    {
                        try { bars = AudioBars.Parse(studio.Game.Decompress(Read(bankSounds.Key) ?? throw new InvalidDataException("the bank is missing"), bankSounds.Key)); }
                        catch (Exception x) when (x is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { bankProblem = x.Message; }
                    }
                    var cue = bars?.Find(e.Cue);
                    if (cue?.Bwav is not { } bwav) { problems.Enqueue($"{e.Cue}: {bankProblem ?? "not in its bank"}"); continue; }
                    if ((cue.TypeField & 1) != 0) bwav = Read($"Sound/Resource/Stream/{e.Cue}.bwav") ?? bwav;
                    var wav = AudioSounds.ExportWav(bwav);
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllBytes(file + ".part", wav);
                    File.Move(file + ".part", file);
                    Interlocked.Increment(ref written);
                }
                // a full or missing disk stops the export; a sound that doesn't decode is only listed
                catch (Exception x) when (x is InvalidDataException or ArgumentException or IndexOutOfRangeException or NotSupportedException) { problems.Enqueue($"{e.Cue}: {x.Message}"); }
                finally { progress?.Invoke(Interlocked.Increment(ref done), plan.Count); }
            }
        });
        return new Result(written, there, problems.ToArray());
    }
}
