using OotModStudio.Preview;
using OotModStudio.Preview.Animation;

namespace OotModStudio.Export.Anim;

public enum AnimExportFormat
{
    /// glTF binary: the skeleton and the motion, for Blender and other 3D programs.
    Glb,
    /// The set file the clip is in (Model/&lt;set&gt;.anim.bfres.zs), byte for byte as the game or the mod stores it.
    GameFile,
    /// The same file decompressed (.anim.bfres): it opens without the game's compression dictionary.
    GameFileUnpacked,
}

/// One clip to export. <param name="SetPath">romfs path of the animation set it is in</param>
/// <param name="Cutscene">the set is a cutscene's (it plays by another rule on a swapped model)</param>
public sealed record AnimExportClip(string SetPath, string Clip, bool Cutscene = false);

/// Where exported clips come from, and the model they play on.
public sealed class AnimExportSource
{
    public required PreviewModel Model { get; init; }
    /// A set's file as stored: the mod's copy where a mod has one, else the game's. Any thread.
    public required Func<string, byte[]> ReadSet { get; init; }
    public required Func<byte[], string, byte[]> Unpack { get; init; }
    /// How the game plays a clip on the model (clip, model, cutscene); null: on its own skeleton.
    public Func<SkeletalClip, PreviewModel, bool, ClipBinding>? Bind { get; init; }
    public ITextureSource? Textures { get; init; }
}

/// <param name="WithModel">GLB: also the model's mesh and textures</param>
public sealed record AnimExportOptions(string Folder, AnimExportFormat Format = AnimExportFormat.Glb, bool WithModel = false);

/// <param name="Files">the files written, each whole</param>
/// <param name="Notes">what was left out, and why a clip wasn't written</param>
public sealed record AnimExportResult(IReadOnlyList<string> Files, IReadOnlyList<string> Notes, int Failed, bool Cancelled);

/// Writes animations out of the game (or a mod) into a folder the user picked: one GLB per clip, or the game's own set
/// files. A file appears under its name only once it is whole, and never over another file ("Wait (2).glb").
public static class AnimExport
{
    const string SetSuffix = ".anim.bfres.zs";

    /// Stops between frames and files when cancelled: the files already written stay and are in the result.
    public static AnimExportResult Run(AnimExportSource source, IReadOnlyList<AnimExportClip> clips, AnimExportOptions o,
                                       IProgress<(double Fraction, string Step)>? progress = null, CancellationToken cancel = default)
    {
        var files = new List<string>();
        var notes = new List<string>();
        int failed = 0;
        Directory.CreateDirectory(o.Folder);
        try
        {
            if (o.Format == AnimExportFormat.Glb) Clips();
            else Sets();
            return new AnimExportResult(files, notes, failed, false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { return new AnimExportResult(files, notes, failed, true); }

        void Clips()
        {
            progress?.Report((0, o.WithModel ? "Reading the model and its textures" : "Reading the skeleton"));
            var glb = new AnimGlb(source.Model, source.Textures, o.WithModel);
            notes.AddRange(glb.Warnings);
            int done = 0, faces = 0;
            foreach (var set in clips.GroupBy(c => c.SetPath, StringComparer.Ordinal))
            {
                cancel.ThrowIfCancellationRequested();
                AnimationArchive? arc = null;
                string why = "";
                try { arc = AnimationArchive.Load(source.Unpack(source.ReadSet(set.Key), set.Key), SetName(set.Key)); }
                catch (Exception e) when (e is not OperationCanceledException) { why = $"{SetName(set.Key)} couldn't be read: {e.Message}"; }
                foreach (var c in set)
                {
                    cancel.ThrowIfCancellationRequested();
                    progress?.Report((done++ / (double)clips.Count, c.Clip));
                    var clip = arc?.FindSkeletal(c.Clip);
                    if (clip == null) { failed++; notes.Add($"{c.Clip} wasn't written: {(arc == null ? why : "it has no bone motion")}"); continue; }
                    try
                    {
                        var binding = source.Bind?.Invoke(clip, source.Model, c.Cutscene) ?? ClipBinding.Same(clip, source.Model);
                        var bytes = glb.With(clip, binding, SetName(c.SetPath), cancel);
                        files.Add(Write(o.Folder, ShortSet(c.SetPath) + "_" + c.Clip, ".glb", bytes, cancel));
                    }
                    catch (InvalidDataException e) { failed++; notes.Add($"{c.Clip} wasn't written: {e.Message}"); continue; }
                    if (arc!.Material.Any(m => m.Name == clip.Name && m.HasTexturePatterns) || arc.Res.ShapeAnims?.Any(s => s.Name == clip.Name) == true) faces++;
                }
            }
            if (faces > 0) notes.Add($"{faces} of the animations also change face textures or shapes (blinks, some mouths); a GLB holds the bone motion only.");
        }

        void Sets()
        {
            var sets = clips.Select(c => c.SetPath).Distinct(StringComparer.Ordinal).ToList();
            for (int i = 0; i < sets.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report((i / (double)sets.Count, SetName(sets[i])));
                try
                {
                    var bytes = source.ReadSet(sets[i]);
                    bool unpack = o.Format == AnimExportFormat.GameFileUnpacked;
                    files.Add(Write(o.Folder, SetName(sets[i]), unpack ? ".anim.bfres" : SetSuffix, unpack ? source.Unpack(bytes, sets[i]) : bytes, cancel));
                }
                catch (Exception e) when (e is InvalidDataException or FileNotFoundException) { failed++; notes.Add($"{SetName(sets[i])} wasn't written: {e.Message}"); }
            }
        }
    }

    /// "Model/Player_Adult_01_Animation.anim.bfres.zs" -> "Player_Adult_01_Animation".
    public static string SetName(string setPath)
    {
        string n = Path.GetFileName(setPath);
        return n.EndsWith(SetSuffix, StringComparison.OrdinalIgnoreCase) ? n[..^SetSuffix.Length] : n;
    }

    static string ShortSet(string setPath) => SetName(setPath).Replace("_Animation", "");

    /// A file name Windows takes: no forbidden characters, no device name (CON, LPT1…), no dot or space at the end.
    public static string SafeName(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        string s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray()).TrimEnd('.', ' ').TrimStart(' ');
        if (s.Length > 120) s = s[..120].TrimEnd('.', ' ');
        if (s.Length == 0) return "animation";
        string stem = s.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        bool device = stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && stem[..3] is "COM" or "LPT" && char.IsDigit(stem[^1]));
        return device ? "_" + s : s;
    }

    /// Written beside its place first, then given its name: the first free one of "x", "x (2)", "x (3)"…
    static string Write(string folder, string name, string extension, byte[] bytes, CancellationToken cancel)
    {
        name = SafeName(name);
        string part = Path.Combine(folder, $"{Guid.NewGuid():N}.part");
        try
        {
            File.WriteAllBytes(part, bytes);
            cancel.ThrowIfCancellationRequested();
            for (int n = 1; ; n++)
            {
                string to = Path.Combine(folder, (n == 1 ? name : $"{name} ({n})") + extension);
                if (File.Exists(to) || Directory.Exists(to)) continue;
                try { File.Move(part, to); return to; }
                catch (IOException) when (File.Exists(to)) { }   // taken in between: the next name
            }
        }
        finally { try { File.Delete(part); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }
}
