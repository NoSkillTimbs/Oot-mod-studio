using System.Numerics;

namespace OotModStudio.Import.Anim.Hkx;

/// A Havok qsTransform: translation, rotation, scale (applied scale, then rotation, then translation).
public readonly record struct QsTransform(Vector3 T, Quaternion R, Vector3 S)
{
    public static readonly QsTransform Identity = new(Vector3.Zero, Quaternion.Identity, Vector3.One);
    /// Row-vector matrix (System.Numerics): v' = v * M.
    public Matrix4x4 Matrix => Matrix4x4.CreateScale(S) * Matrix4x4.CreateFromQuaternion(R) * Matrix4x4.CreateTranslation(T);
}

/// One object (or embedded struct) of a Havok file, read the same way whether it came from a binary packfile or an
/// XML packfile. Members are looked up by their Havok names (e.g. "parentIndices").
public abstract class HkNode
{
    public abstract string Class { get; }
    /// Identifies the object within its file (two nodes for the same object have the same Id).
    public abstract string Id { get; }
    public abstract int Int(string member);
    public abstract float Real(string member);
    public abstract string? Str(string member);
    public abstract Vector4 Vec4(string member);
    public abstract HkNode? Ref(string member);
    public abstract List<HkNode?> RefArray(string member);
    public abstract List<HkNode> StructArray(string member, string structClass);
    public abstract short[] I16Array(string member);
    public abstract uint[] U32Array(string member);
    public abstract byte[] U8Array(string member);
    public abstract Vector4[] Vec4Array(string member);
    public abstract QsTransform[] QsArray(string member);
    public override string ToString() => Class;
}

/// What a Havok file holds, whichever container it came in.
public interface IHkDocument
{
    /// "binary packfile, 32-bit pointers" etc.
    string Format { get; }
    /// The Havok version string ("hk_2010.2.0-r1").
    string Version { get; }
    HkNode? Root { get; }
    /// Every object in the file (class names in file order).
    IReadOnlyList<HkNode> Objects { get; }
}
