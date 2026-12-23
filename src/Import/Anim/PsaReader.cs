using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace OotModStudio.Import.Anim;

/// Unreal Engine animations (.psa, ActorX; what UE Viewer writes), with its .config beside it when there is one.
/// Places are stored in centimetres as x, z, y, and turns as x, z, y with the signs of all three reversed: checked against
/// the glTF of the same model on all 357 bones of a skeleton, root included.
public static class PsaReader
{
    public static SourceSkeleton Load(string file)
    {
        var b = File.ReadAllBytes(file); var parts = new Dictionary<string, (int At, int Size, int Count)>(StringComparer.Ordinal);
        for (int o = 0; o + 32 <= b.Length;)
        {
            string name = Text(b, o, 20); int size = Int(b, o + 24), count = Int(b, o + 28);
            if (size < 0 || count < 0 || o + 32 + (long)size * count > b.Length) throw new InvalidDataException($"{Path.GetFileName(file)} is cut short or isn't an Unreal animation (.psa).");
            parts.TryAdd(name, (o + 32, size, count)); o += 32 + size * count;
        }
        if (!parts.TryGetValue("BONENAMES", out var bones) || bones.Size < 108 || bones.Count == 0 || !parts.TryGetValue("ANIMINFO", out var info) || info.Size < 168 || !parts.TryGetValue("ANIMKEYS", out var keys) || keys.Size < 28)
            throw new InvalidDataException($"{Path.GetFileName(file)} isn't an Unreal animation (.psa).");
        var sk = new SourceSkeleton { File = file, Space = "Unreal animation (cm, Z up) converted to Y up, metres" };
        for (int i = 0; i < bones.Count; i++)
        {
            int at = bones.At + i * bones.Size, up = Int(b, at + 72); if (i == 0 || up < 0 || up >= i) up = i == 0 ? -1 : 0;
            var local = Place(b, at + 92, at + 76); string name = Text(b, at, 64).Trim(); sk.Joints.Add(new(name.Length > 0 ? name : $"bone{i}", up, local, up >= 0 ? local * sk.Joints[up].RestWorld : local));
        }
        // a set that keeps the model's own proportions: only the named bones take their places from the animation
        var moved = Moved(Path.ChangeExtension(file, ".config")); int n = bones.Count, all = keys.Count / n;
        for (int c = 0; c < info.Count; c++)
        {
            int at = info.At + c * info.Size, first = Int(b, at + 160), frames = Int(b, at + 164); float rate = BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(at + 152));
            if (Int(b, at + 128) != n) throw new InvalidDataException($"{Path.GetFileName(file)}: \"{Text(b, at, 64)}\" is made for another number of bones than the file holds.");
            if (frames <= 0 || first < 0 || first + frames > all) { sk.Warnings.Add($"{Text(b, at, 64)} has no frames in the file"); continue; }
            if (!(rate > 0) || !float.IsFinite(rate)) rate = SourceAnimationReader.Fps;
            int count = Math.Max(1, (int)MathF.Round((frames - 1) / rate * SourceAnimationReader.Fps)); var rows = new Matrix4x4[count + 1][];
            for (int f = 0; f <= count; f++)
            {
                float t = Math.Min(f / SourceAnimationReader.Fps * rate, frames - 1); int a = (int)t, next = Math.Min(a + 1, frames - 1); var row = rows[f] = new Matrix4x4[n];
                for (int i = 0; i < n; i++)
                {
                    int ka = keys.At + ((first + a) * n + i) * keys.Size, kb = keys.At + ((first + next) * n + i) * keys.Size; float w = t - a;
                    var turn = Quaternion.Slerp(Turn(b, ka + 12), Turn(b, kb + 12), w); var place = moved == null || moved.Contains(sk.Joints[i].Name) ? Vector3.Lerp(Spot(b, ka), Spot(b, kb), w) : sk.Joints[i].RestLocal.Translation;
                    row[i] = Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(place);
                }
            }
            var clip = new SourceClip { Name = Text(b, at, 64) is { Length: > 0 } called ? called : Path.GetFileNameWithoutExtension(file), FrameCount = count, Fps = SourceAnimationReader.Fps, Local = rows };
            for (int i = 0; i < n; i++) clip.Animated.Add(i);
            sk.Clips.Add(clip);
        }
        if (sk.Clips.Count == 0) sk.Warnings.Add($"{Path.GetFileName(file)} has a skeleton but no animations.");
        return sk;
    }

    /// UE Viewer's .config: with bAnimRotationOnly, the bones under UseTranslationBoneNames; null when every bone moves.
    static HashSet<string>? Moved(string config)
    {
        if (!File.Exists(config)) return null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase); bool only = false; string section = "";
        foreach (var raw in File.ReadLines(config))
        {
            var line = raw.Trim(); if (line.StartsWith('[')) section = line;
            else if (line.StartsWith("bAnimRotationOnly", StringComparison.OrdinalIgnoreCase)) only = line.EndsWith('1') || line.EndsWith("true", StringComparison.OrdinalIgnoreCase);
            else if (line.Length > 0 && section.Equals("[UseTranslationBoneNames]", StringComparison.OrdinalIgnoreCase)) names.Add(line);
        }
        return only ? names : null;
    }

    static Matrix4x4 Place(byte[] b, int spot, int turn) => Matrix4x4.CreateFromQuaternion(Turn(b, turn)) * Matrix4x4.CreateTranslation(Spot(b, spot));
    static Vector3 Spot(byte[] b, int o) => new Vector3(Num(b, o), Num(b, o + 8), Num(b, o + 4)) * 0.01f;
    static Quaternion Turn(byte[] b, int o) { var q = new Quaternion(-Num(b, o), -Num(b, o + 8), -Num(b, o + 4), Num(b, o + 12)); return q.LengthSquared() > 1e-8f ? Quaternion.Normalize(q) : Quaternion.Identity; }
    static float Num(byte[] b, int o) => BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(o)) is var x && float.IsFinite(x) ? x : 0;
    static int Int(byte[] b, int o) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(o));
    static string Text(byte[] b, int o, int n) { int e = Array.IndexOf(b, (byte)0, o, n); return Encoding.Latin1.GetString(b, o, e < 0 ? n : e - o); }
}
