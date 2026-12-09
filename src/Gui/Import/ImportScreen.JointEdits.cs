using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// The skeleton editor in the import preview (2026-12-08): joints dragged here move the built skeleton's rest joints
/// (ImportSession.MoveJoints: the model's shape never moves, the weights at each moved joint are worked out again),
/// so they reach the built mod, stay over a re-fit, and undo with Ctrl+Z / the preview's right-click menu. Grabbing a
/// joint pauses the test animation on its frame; Space plays it on. Every move here applies to all frames (the mod
/// carries the skeleton, not a per-frame key).
public sealed partial class ImportScreen : IJointEditHost
{
    float _pausedAt = -1;   // the test animation's frame while paused, or -1

    void HookJointEdits()
    {
        if (_vp == null) return;
        _vp.JointEditHost = this;
        _clipPick.SelectedIndexChanged += (_, _) => _pausedAt = -1;   // another test animation starts from its beginning
        _vp.ClipState = () => _clip == null ? (null, false) : ((int)TestFrame(), false);
        _vp.JointGrabbed += (_, _) => { if (_clip != null && _anim.Enabled) PauseTestClip(); };
        _vp.PlayToggleRequested += (_, _) =>
        {
            if (_clip == null) return;
            if (_anim.Enabled) PauseTestClip();
            else { _pausedAt = -1; _clock.Start(); _anim.Start(); }
        };
    }

    float TestFrame() => _pausedAt >= 0 ? _pausedAt : _clip == null ? 0 : (float)(_clock.Elapsed.TotalSeconds * 30 % Math.Max(1, _clip.FrameCount));

    void PauseTestClip() { _pausedAt = TestFrame(); _anim.Stop(); _clock.Stop(); }

    bool IJointEditHost.TakeAllFrames(IReadOnlyDictionary<int, Vector3> localDeltaByBone)
    {
        if (_session.Plan == null || _vp?.Model is not { } m) return false;
        var rest = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        foreach (var (i, d) in localDeltaByBone)
        {
            if (i < 0 || i >= m.Bones.Count) continue;
            int p = m.Bones[i].Parent;
            rest[m.Bones[i].Name] = JointOffsets.ToRest(p >= 0 ? m.Bones[p].BindWorld : Matrix4x4.Identity, d);
        }
        if (rest.Count == 0) return false;
        _session.MoveJoints(rest);
        _host.Log($"Moved by hand: {string.Join(", ", rest.Keys)} (up to {rest.Values.Max(v => v.Length()) * 100:0.0} cm).");
        _ = AfterJointChange();
        return true;
    }

    bool IJointEditHost.CanUndo => _session.CanUndoHand;
    bool IJointEditHost.Undo() { if (!_session.UndoHand()) return false; _host.Log("Joint move undone."); _ = AfterJointChange(); return true; }
    bool IJointEditHost.Reset() { if (!_session.ResetHand()) return false; _host.Log("Joints moved by hand put back."); _ = AfterJointChange(); return true; }

    /// The built model again with the joints as they are now; the paused test animation stays on its frame.
    async Task AfterJointChange()
    {
        _changedSinceBuild = true;
        // the view stays where the user had it (a new model frames itself)
        var cam = _vp?.Camera is { } c ? (c.Yaw, c.Pitch, c.Distance, c.Target) : default;
        if (!await RebuildBuilt(resetClip: false) || IsDisposed) return;
        if (_vp != null) { _vp.Camera.Yaw = cam.Yaw; _vp.Camera.Pitch = cam.Pitch; _vp.Camera.Distance = cam.Distance; _vp.Camera.Target = cam.Target; _vp.Invalidate(); }
        if (_clip != null && _session.Preview is { } preview && _vp != null)
        {
            _binding = ClipBinding.Same(_clip, preview); _pose = Pose.Bind(preview);
            _binding.ResetUnbound(_pose); _clip.Sample(TestFrame(), _pose, _binding);
            _vp.SetPose(_pose);
        }
        await RunChecks();
    }
}
