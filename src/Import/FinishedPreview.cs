using System.Diagnostics;
using OotModStudio.Import.Build;
using OotModStudio.Preview;
using OotModStudio.Preview.Textures;

namespace OotModStudio.Import;

/// The model exactly as a save writes it (reduced, with its detail levels, compressed textures, attach points, tunics,
/// body fit and eyes), made in memory by the build's own <see cref="ImportPipeline.Finish"/>. Animation sets,
/// cutscenes, file compression and the voice are left out: the picture doesn't need them.
public sealed class FinishedPreview
{
    public required PreviewModel Model { get; init; }
    /// The files the build writes, by romfs path, as they are before compression.
    internal Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    TextureLibrary? _textures;

    /// The new textures from memory, the game's own from the game, anything else from <paramref name="fallback"/>.
    public ITextureSource Textures(ITextureSource? fallback) => new Source(_textures, fallback);

    sealed class Source(TextureLibrary? mine, ITextureSource? fallback) : ITextureSource
    {
        public DecodedTexture? Get(string textureName) => mine?.Get(textureName) ?? fallback?.Get(textureName);
    }

    /// Writes nothing. <paramref name="modRomfs"/>: the mod the save would go into (read only; it may not exist yet).
    public static FinishedPreview Make(Studio studio, ImportPlan plan, ImportSettings chosen, string modRomfs, BuiltModel? built = null, Action<string>? log = null, CancellationToken cancel = default)
    {
        // each stage's time: from one reported step to the next
        var clock = Stopwatch.StartNew();
        string step = "preparing"; double since = 0;
        void Stage(string next)
        {
            if (next == step) return;
            double now = clock.Elapsed.TotalSeconds;
            log?.Invoke($"finished preview: {step} {now - since:0.0} s");
            step = next; since = now;
        }
        var told = CancelProgress.Over(new Said(p => Stage(p.Item2)), cancel);
        var done = ImportPipeline.Finish(studio, plan, chosen, modRomfs, told, built);
        cancel.ThrowIfCancellationRequested();
        Stage("loading the picture");
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rel, plain) in done.Result.Textures) files[rel] = plain;
        foreach (var (rel, plain) in done.Others) files[rel] = plain;
        var made = new FinishedPreview { Model = PreviewModelLoader.Load(done.ModelPlain, plan.TargetName) };
        foreach (var (rel, plain) in files) made.Files[rel] = plain;
        made.Files[done.ModelRel] = done.ModelPlain;
        if (done.ClothRel != null && done.ClothBytes != null) made.Files[done.ClothRel] = done.ClothBytes;
        if (done.PackPlain != null) made.Files[done.PackRel] = done.PackPlain;
        made._textures = new TextureLibrary(rel => made.Files.GetValueOrDefault(rel) ?? studio.Vanilla?.Read(rel), (d, p) => studio.Game.Decompress(d, p));
        Stage("done");
        log?.Invoke($"finished preview: {clock.Elapsed.TotalSeconds:0.0} s in all");
        return made;
    }

    /// A progress that answers on the thread that reports (Progress&lt;T&gt; would post it elsewhere, so a cancel would be late).
    sealed class Said(Action<(double, string)> take) : IProgress<(double, string)>
    {
        public void Report((double, string) value) => take(value);
    }
}
