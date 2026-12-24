using System.Buffers.Binary;
using OotModStudio.Import.Anim;
using OotModStudio.Import.Write;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// All animations of one .anim.bfres (skeletal, material, bone visibility). Per clip metadata is available right away and
/// curves are compiled when a clip is sampled.
///
/// The skeletal clips are read by the app's own reader (<see cref="Fska"/>), side by side: Toolbox's loader
/// (<see cref="ResLoader"/>) opens one file at a time in the whole app, and a set took it 1.5 to 3 seconds and ten times the
/// file in memory, so the parts of an import that run at once queued for it. It is still used for the material and
/// visibility clips, when they are asked for, and for a file whose skeletal clips aren't the game's own kind.
public sealed class AnimationArchive
{
    readonly Lazy<ResFile> _res;
    readonly Lazy<(IReadOnlyList<MaterialClip>, IReadOnlyList<VisibilityClip>)> _others;

    public string Name { get; }
    public IReadOnlyList<SkeletalClip> Skeletal { get; }
    public IReadOnlyList<MaterialClip> Material => _others.Value.Item1;
    public IReadOnlyList<VisibilityClip> Visibility => _others.Value.Item2;
    public ResFile Res => _res.Value;

    /// The skeletal clips as the file stores them, in order (null: read by the loader).
    internal IReadOnlyList<FskaClip>? Stored { get; }

    AnimationArchive(string? name, byte[] plain, bool ownReader)
    {
        var raw = new RawCurveReader(plain);
        _res = new(() => ResLoader.Load(plain));
        _others = new(() => ownReader && U16(plain, 0xE4) == 0 && U16(plain, 0xE6) == 0 ? ([], [])
            : ((Res.MaterialAnims ?? []).Select(a => new MaterialClip(a, raw)).ToArray(), (Res.BoneVisibilityAnims ?? []).Select(a => new VisibilityClip(a, raw)).ToArray()));
        if (ownReader && ReadStored(plain) is var (file, clips))
        {
            Stored = clips;
            Name = name ?? file;
            Skeletal = clips.Select((c, i) => new SkeletalClip(c, raw, i)).ToArray();
            return;
        }
        Name = name ?? Res.Name ?? "anim";
        Skeletal = (Res.SkeletalAnims ?? []).Select((a, i) => new SkeletalClip(a, raw, i)).ToArray();
    }

    /// Loads a decompressed .anim.bfres. Install the external string table (ResLoader.SetExternalStrings) first.
    public static AnimationArchive Load(byte[] plainBfres, string? name = null) => new(name, plainBfres, ownReader: true);

    /// Tests: every clip through Toolbox's loader.
    internal static AnimationArchive LoadWithLoader(byte[] plainBfres, string? name = null) => new(name, plainBfres, ownReader: false);

    /// The file's name and skeletal clips, or null when the loader has to read them: a name kept in the game's shared
    /// table, another kind of curve, user data, a file that isn't laid out as the game's.
    static (string Name, List<FskaClip> Clips)? ReadStored(byte[] plain)
    {
        try
        {
            var img = new BfresImage(plain);
            if (img.InlineString(img.U64(0x20)) is not { Length: > 0 } file) return null;
            var clips = Fska.ReadAll(img);
            return clips.All(c => c.Name.Length > 0 && c.Bones.All(b => b.Name.Length > 0 && b.Curves.All(CurveTrack.Stored))) ? (file, clips) : null;
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or ArgumentException or IndexOutOfRangeException or OverflowException) { return null; }
    }

    static int U16(byte[] d, int at) => at + 2 <= d.Length ? BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at)) : 0;

    public SkeletalClip? FindSkeletal(string name) => Skeletal.FirstOrDefault(c => c.Name == name);
}

public enum ClipKind { Skeletal, Material, Visibility }

/// Name/frames/loop and the bones (skeletal, visibility) or materials (material) a clip touches.
public sealed record ClipInfo(ClipKind Kind, string Name, int FrameCount, bool Loop, IReadOnlyList<string> Targets, MaterialChannelCategory Categories);
