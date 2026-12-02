using System.Reflection;
using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview.Animation;

/// A bone visibility animation (FBVS): per bone base visibility plus optional step-bool curves
/// (curve AnimDataOffset = index into the name list). Meshes skinned/bound to a hidden bone should not be drawn.
public sealed class VisibilityClip
{
    readonly VisibilityAnim _anim;
    readonly RawCurveReader? _raw;
    CurveTrack?[]? _curves;

    public string Name { get; }
    public int FrameCount { get; }
    public bool Loop { get; }
    public IReadOnlyList<string> BoneNames { get; }
    public IReadOnlyList<bool> BaseVisible { get; }
    /// True when the file marks this as a material (not bone) visibility animation (flag 0x100).
    public bool IsMaterialVisibility { get; }

    public VisibilityClip(VisibilityAnim anim, RawCurveReader? raw = null)
    {
        _anim = anim; _raw = raw;
        Name = anim.Name ?? "";
        FrameCount = anim.FrameCount;
        Loop = anim.Loop;
        BoneNames = anim.Names?.ToArray() ?? [];
        var bases = anim.BaseDataList ?? [];
        BaseVisible = Enumerable.Range(0, BoneNames.Count).Select(i => i >= bases.Length || bases[i]).ToArray();
        try
        {
            var f = typeof(VisibilityAnim).GetField("_flags", BindingFlags.Instance | BindingFlags.NonPublic);
            IsMaterialVisibility = f?.GetValue(anim) is ushort flags && (flags & 0x100) != 0;
        }
        catch { IsMaterialVisibility = false; }
    }

    public float WrapFrame(float frame)
    {
        if (float.IsNaN(frame) || FrameCount <= 0) return 0;
        if (Loop) { float r = frame % FrameCount; return r < 0 ? r + FrameCount : r; }
        return Math.Clamp(frame, 0, FrameCount);
    }

    /// Replaces the contents of a ModelViewport.HiddenBones set with this clip's hidden bones at a frame
    /// (does nothing to the set for material-visibility clips). Call Invalidate() on the viewport afterwards.
    public void ApplyTo(HashSet<string> hiddenBones, float frame, bool clear = true)
    {
        if (clear) hiddenBones.Clear();
        if (IsMaterialVisibility) return;
        hiddenBones.UnionWith(Sample(frame));
    }

    /// Bones (or materials, see <see cref="IsMaterialVisibility"/>) hidden at this frame.
    public HashSet<string> Sample(float frame)
    {
        if (_curves == null)
        {
            var cs = new CurveTrack?[BoneNames.Count];
            foreach (var c in _anim.Curves ?? [])
                if (c.AnimDataOffset < cs.Length) cs[c.AnimDataOffset] = CurveTrack.FromCurve(c, _raw);
            _curves = cs;
        }
        float f = WrapFrame(frame);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < BoneNames.Count; i++)
        {
            bool visible = _curves[i] is { } c ? c.EvaluateBool(f) : BaseVisible[i];
            if (!visible) hidden.Add(BoneNames[i]);
        }
        return hidden;
    }
}
