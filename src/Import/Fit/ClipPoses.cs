using System.Collections.Concurrent;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.GameDraw;

namespace OotModStudio.Import.Fit;

/// The poses the clip check looks at (design F2): rest, idle, run, dash, a sword slash with a hard wrist bend, the
/// ocarina, the pause-menu pose. Link's own clips, played the way the game plays them on the model: retargeted
/// (<see cref="ClipBinding.Engine"/>: the clip's rotations on the model's bones, the model's own bone lengths; on a
/// model with Link's skeleton that is the clip as stored), with the helper bones driven by the game's rule
/// (<see cref="GamePose.Apply"/>; for an own-shape import its own helper document).
public static class ClipPoses
{
    /// (name, words, clip names to try in order, frames as fractions of the clip; a negative value is a frame number)
    static readonly (string Name, string Words, string[] Clips, float[] Frames)[] Wanted =
    [
        ("idle", "standing", ["Wait"], [0, -60]),
        ("run", "running", ["Move_Run"], [0, -6, -13, -19]),
        ("dash", "dashing", ["Move_Dash", "Move_Dash_Lp", "Move_RunDash", "Dash"], [0, 0.5f]),
        ("slash", "in the sword slash", ["Sword_Attack_Horizontal1_From_L", "Sword_Attack_Horizontal1", "Sword_Attack_Vertical1"], [0, 0.25f, 0.5f, 0.75f]),
        ("ocarina", "playing the ocarina", ["Ocarina_Adult_A_lp", "Ocarina_Adult_A"], [-10, -70]),
        ("menu", "in the pause-menu pose", ["Pouch_Wait_LSword", "Pouch_Wait"], [0]),
    ];

    /// The poses for <paramref name="body"/> (rest first). <paramref name="game"/>: a game file (plain) by romfs path.
    /// Clips the game doesn't have are said in <paramref name="notes"/> and left out.
    public static List<CheckPose> Make(PreviewModel body, string player, Func<string, byte[]?> game, HelperBones? helper, ICollection<string>? notes = null)
    {
        var res = new List<CheckPose> { new("rest", "at rest", GamePose.Apply(body, Pose.Bind(body), helper)) };
        var archives = new List<AnimationArchive>();
        foreach (var s in new[] { "04", "01", "03", "02", "02_H", "Cba", "Demo" })
            try { if (game($"Model/{player}_{s}_Animation.anim.bfres.zs") is { } ab) archives.Add(Archive(player + s, ab)); }
            catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException) { }
        foreach (var (name, words, clips, frames) in Wanted)
        {
            SkeletalClip? clip = null;
            foreach (var c in clips) { foreach (var a in archives) if ((clip = a.FindSkeletal(c)) != null) break; if (clip != null) break; }
            // not under the expected names: the plainest clip whose name has the word (shortest name), never a cutscene's
            string? word = name switch { "dash" => "Dash", "ocarina" => "Ocarina", "menu" => "Pouch_Wait", _ => null };
            if (clip == null && word != null)
                clip = archives.SelectMany(a => a.Skeletal).Where(c => c.Name.Contains(word, StringComparison.Ordinal) && !c.Name.StartsWith("Dm_", StringComparison.Ordinal) && !c.Name.StartsWith("Demo", StringComparison.Ordinal)).OrderBy(c => c.Name.Length).ThenBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault();
            if (clip == null) { notes?.Add($"clip check: Link has no {string.Join("/", clips)} clip; {name} not checked"); continue; }
            foreach (var f in frames)
            {
                float frame = f < 0 ? Math.Min(-f, Math.Max(0, clip.FrameCount - 1)) : f * Math.Max(0, clip.FrameCount - 1);
                var p = Pose.Bind(body);
                var b = GamePlayback.Bind(clip, body, BuildPlayback.Swapped);
                b.ResetUnbound(p);
                clip.Sample(frame, p, b);
                res.Add(new CheckPose($"{name} {frame:0} ({clip.Name})", words, GamePose.Apply(body, p, helper)));
            }
        }
        return res;
    }

    /// Link's parsed clip archives, kept between checks: keyed on their contents.
    static readonly ConcurrentDictionary<string, (AnimationArchive Archive, long Used)> Archives = new(StringComparer.Ordinal);
    static long _use;

    internal static AnimationArchive Archive(string key, byte[] bytes)
    {
        string k = $"{key}|{bytes.Length}|{System.IO.Hashing.XxHash64.HashToUInt64(bytes):x16}";
        long use = Interlocked.Increment(ref _use);
        var hit = Archives.AddOrUpdate(k, _ => (AnimationArchive.Load(bytes), use), (_, v) => (v.Archive, use));
        if (Archives.Count > 8)
            foreach (var old in Archives.OrderBy(kv => kv.Value.Used).Take(Archives.Count - 8).Select(kv => kv.Key).ToList()) Archives.TryRemove(old, out _);
        return hit.Archive;
    }
}
