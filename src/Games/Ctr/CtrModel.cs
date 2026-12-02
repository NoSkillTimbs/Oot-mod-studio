using OotModStudio.Import;
using OotModStudio.Import.Materials;

namespace OotModStudio.Games.Ctr;

/// 3DS character files as the app uses them: a ZAR/GAR archive (or a bare CMB/CTXB) read as a model source, its
/// textures listed and replaced.
public static class CtrModel
{
    public static bool IsCtrFile(string path)
    {
        return FileIdentification.IsCtrFile(path);
    }

    /// The CMB / CTXB files inside an archive (or the file itself).
    public static IEnumerable<(string Name, byte[] Data)> InnerFiles(byte[] d, string name)
    {
        var raw = Lz11.Unpack(d, out _);
        if (ZarArchive.IsArchive(raw))
        {
            foreach (var f in ZarArchive.Read(d).Files)
                if (CmbFile.IsCmb(f.Data) || Ctxb.IsCtxb(f.Data)) yield return (f.Name, f.Data);
        }
        else if (CmbFile.IsCmb(raw) || Ctxb.IsCtxb(raw)) yield return (name, raw);
    }

    public static List<CtrTextureSlot> Slots(byte[] data) => CmbFile.IsCmb(data) ? CmbFile.Parse(data).Textures : Ctxb.Slots(data);

    /// The archive's model (the named CMB, else the largest) as an import source.
    public static SourceModel Load(string path, string? inner)
    {
        var d = File.ReadAllBytes(path);
        var cmbs = InnerFiles(d, Path.GetFileName(path)).Where(f => CmbFile.IsCmb(f.Data)).ToList();
        if (cmbs.Count == 0) throw new InvalidDataException($"{Path.GetFileName(path)} has no CMB model");
        var pick = inner != null ? cmbs.FirstOrDefault(c => c.Name.Equals(inner, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(c.Name).Equals(inner, StringComparison.OrdinalIgnoreCase))
                 : cmbs.OrderByDescending(c => c.Data.Length).First();
        if (pick.Data == null) throw new ArgumentException($"no CMB named {inner}; it has {string.Join(", ", cmbs.Select(c => c.Name))}");
        var src = CmbFile.Parse(pick.Data).ToSourceModel(Path.GetFullPath(path) + "|" + pick.Name);
        if (cmbs.Count > 1) src.Warnings.Add($"{cmbs.Count} models in the archive; read {pick.Name} (others: {string.Join(", ", cmbs.Where(c => c.Name != pick.Name).Select(c => c.Name).Take(6))})");
        return src;
    }

    /// Replaces one texture (by name) in a CMB/CTXB, or in the CMB/CTXB inside an archive (repacked as it was stored).
    public static byte[] ReplaceTexture(byte[] file, string? inner, string texture, RgbaImage img, out string what)
    {
        var raw = Lz11.Unpack(file, out _);
        if (ZarArchive.IsArchive(raw))
        {
            var z = ZarArchive.Read(file);
            foreach (var f in z.Files.Where(f => inner == null || f.Name.Equals(inner, StringComparison.OrdinalIgnoreCase) || Path.GetFileName(f.Name).Equals(inner, StringComparison.OrdinalIgnoreCase)))
            {
                if (!CmbFile.IsCmb(f.Data) && !Ctxb.IsCtxb(f.Data)) continue;
                var slot = Slots(f.Data).FirstOrDefault(s => s.Name.Equals(texture, StringComparison.OrdinalIgnoreCase));
                if (slot == null) continue;
                var copy = (byte[])f.Data.Clone();
                CmbFile.ReplaceSlot(copy, slot, img);
                f.Data = copy;
                what = $"replaced {slot.Name} ({slot.Width}x{slot.Height} {slot.Format}, {slot.Levels} level(s)) in {f.Name}";
                return z.Write();
            }
            throw new ArgumentException($"no texture named {texture} in the archive");
        }
        var d = (byte[])raw.Clone();
        var s = Slots(d).FirstOrDefault(x => x.Name.Equals(texture, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"no texture named {texture}");
        CmbFile.ReplaceSlot(d, s, img);
        what = $"replaced {s.Name} ({s.Width}x{s.Height} {s.Format})";
        return d;
    }
}
