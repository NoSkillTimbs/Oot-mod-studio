using System.Buffers.Binary;
using OotModStudio.Import.Write;

namespace OotModStudio.Import.Anim;

public static partial class AnimCli
{
    static int RoundTrip(Studio studio, List<string> a)
    {
        if (!studio.EnsureExternalStrings()) throw new InvalidOperationException("Game dump needed.");
        bool noSamples = a.Remove("--no-samples");
        int limit = int.MaxValue;
        int li = a.IndexOf("--limit"); if (li >= 0) { limit = int.Parse(a[li + 1]); a.RemoveRange(li, 2); }
        string what = a.Count > 0 ? a[0] : "all";
        var van = studio.Vanilla ?? throw new InvalidOperationException("Game dump needed.");
        var paths = what == "all" ? van.Paths.Where(p => p.StartsWith("Model/") && p.EndsWith(".anim.bfres.zs")).OrderBy(p => p, StringComparer.Ordinal).Take(limit).ToList()
                  : van.Paths.Where(p => p.Contains(what) && p.EndsWith(".anim.bfres.zs")).Take(limit).ToList();
        int ok = 0, rebuilt = 0, skel = 0, bad = 0;
        foreach (var p in paths)
        {
            var plain = studio.Game.Decompress(van.Read(p)!, p);
            var r = AnimRoundTrip.Check(p, plain, !noSamples);
            if (r.SkeletalOnly) skel++;
            if (r.BytesEqual == true) rebuilt++;
            if (r.Error == null && r.Mismatched == 0 && r.BytesEqual != false) ok++; else { bad++; Console.WriteLine(r); }
            if (paths.Count <= 20) Console.WriteLine(r);
        }
        Console.WriteLine($"{paths.Count} archives: {skel} skeletal-only, {rebuilt} rebuilt byte-identical; {ok} fully passed, {bad} with differences");
        return bad == 0 ? 0 : 1;
    }

    static int RawDump(byte[] d, int maxClips)
    {
        var img = new BfresImage(d);
        int arr = img.Ptr(0x58), n = img.U16(0xE2);
        Console.WriteLine($"skeletal {n} at {arr:X} dict {img.Ptr(0x60):X}; mat {img.Ptr(0x68):X}/{img.U16(0xE4)} sizes sec0 {img.Sections[0].Size:X} rlt {img.RelocationOffset:X}");
        for (int c = 0; c < Math.Min(n, maxClips); c++)
        {
            int s = arr + c * 0x50;
            Console.WriteLine($"FSKA@{s:X} flags {img.U32(s + 4):X8} name {img.InlineString(img.U64(s + 8))} path '{img.InlineString(img.U64(s + 16))}' skel {img.Ptr(s + 24):X} bind {img.Ptr(s + 32):X} bones {img.Ptr(s + 40):X} ud {img.Ptr(s + 48):X}/{img.Ptr(s + 56):X} frames {img.U32(s + 64)} curves {img.U32(s + 68)} baked {img.U32(s + 72):X} nb {img.U16(s + 76)} nud {img.U16(s + 78)}");
            int nb = img.U16(s + 76), ba = img.Ptr(s + 40);
            for (int b = 0; b < nb; b++)
            {
                int o = ba + b * 0x38;
                int nc = d[o + 46];
                Console.WriteLine($"  bone@{o:X} {img.InlineString(img.U64(o))} curves {img.Ptr(o + 8):X} base {img.Ptr(o + 16):X} u {img.U64(o + 24):X}/{img.U64(o + 32):X} flags {img.U32(o + 40):X8} bR {d[o + 44]} bT {d[o + 45]} nc {nc} bBT {d[o + 47]} begin {img.U32(o + 48)} pad {img.U32(o + 52):X}");
                int bd = img.Ptr(o + 16);
                if (bd != 0) Console.WriteLine("     base " + string.Join(" ", Enumerable.Range(0, 10).Select(i => BitConverter.ToSingle(d, bd + i * 4).ToString("0.###"))));
                for (int k = 0; k < nc; k++)
                {
                    int cv = img.Ptr(o + 8) + k * 0x30;
                    int fo = img.Ptr(cv), ko = img.Ptr(cv + 8);
                    ushort fl = img.U16(cv + 16), cnt = img.U16(cv + 18);
                    Console.WriteLine($"     curve@{cv:X} fr {fo:X} keys {ko:X} (fgap {ko - fo}) flags {fl:X4} n {cnt} tgt {img.U32(cv + 20)} {F(cv + 24)}..{F(cv + 28)} sc {F(cv + 32)} off {F(cv + 36)} del {F(cv + 40)} pad {img.U32(cv + 44):X}");
                }
            }
        }
        return 0;
        string F(int o) => BinaryPrimitives.ReadSingleLittleEndian(d.AsSpan(o)).ToString("0.#####");
    }
}
