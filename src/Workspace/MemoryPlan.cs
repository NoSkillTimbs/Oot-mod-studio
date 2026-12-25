namespace OotModStudio.Workspace;

/// What the app may keep in memory on a PC with this much RAM: the one table every cache takes its limit from, so what a
/// small PC gets is read (and tested) in one place. Together the caches never pass half of the RAM; the game runs beside
/// the app. These are limits: a cache holds only what was used.
/// <param name="Ram">the RAM the app can count on (bytes)</param>
public sealed record MemoryPlan(long Ram)
{
    const long MB = 1L << 20, GB = 1L << 30;

    /// This PC's (the runtime's view: physical memory, or a limit set for the process); 8 GB when it can't be read.
    public static MemoryPlan Here { get; } = new(ReadRam());
    static long ReadRam()
    {
        long r = 0;
        try { r = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes; } catch (Exception) { }
        return r > 0 ? r : 8 * GB;
    }

    /// Less than 8 GB ("8 GB" PCs report a little under): fewer threads, light 3D, smaller archives.
    public bool Small => Ram < 8 * GB - 512 * MB;

    long Share(int part, long min, long max) => Math.Clamp(Ram / part, min, max);

    // ---- the 3D previews
    /// Decoded textures, all previews together.
    public long PreviewTextures => Share(16, 128 * MB, 512 * MB);
    public long PreviewModels => Share(32, 64 * MB, 256 * MB);
    /// Animation archives read for a preview.
    public long ViewClips => Share(32, 256 * MB, 512 * MB);

    // ---- imports and swaps
    /// Animation archives while an import fits its sets; for that time it stands in place of <see cref="ViewClips"/>.
    public long FitClips => Small ? Share(6, 384 * MB, 1 * GB) : Share(8, 1 * GB, 3 * GB);
    /// Game and mod files a swap reads again and again.
    public long SwapFiles => Share(16, 96 * MB, 768 * MB);
    /// Files made for the next install.
    public long InstallFiles => Share(64, 16 * MB, 128 * MB);

    // ---- sound
    public long SoundBanks => Small ? Share(16, 128 * MB, 512 * MB) : Share(8, 128 * MB, 1 * GB);
    public long BankSources => Share(32, 48 * MB, 256 * MB);
    public long DecodedSounds => Share(128, 16 * MB, 64 * MB);

    /// All of them full at once.
    public long Most => PreviewTextures + PreviewModels + Math.Max(ViewClips, FitClips) + SwapFiles + InstallFiles + SoundBanks + BankSources + DecodedSounds;

    /// Garbage worth a full collection (<see cref="Preview.MemoryTidy"/>): on a small PC half a gigabyte of it is what the
    /// game beside the app needs.
    public long Garbage => Share(32, 128 * MB, 512 * MB);
}
