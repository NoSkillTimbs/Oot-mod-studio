using System.Numerics;
using OotModStudio.Preview;
using OotModStudio.Preview.Animation;
using OotModStudio.Preview.Render;

namespace OotModStudio.Gui;

/// The skeleton editor in the import preview: joints dragged here move the built skeleton's rest joints
/// (ImportSession.MoveJoints: the model's shape never moves, the weights at each moved joint are worked out again),
/// so they reach the built mod, stay over a re-fit, and undo as every change here does: Undo, Ctrl+Z / the preview's
/// right-click menu. Joints turned here go into every animation the mod ships (ImportPlan.HandTurns). Grabbing a joint
/// pauses the test animation on its frame; Space plays it on. Every edit here applies to all frames.
public sealed partial class ImportScreen : IJointEditHost
{
    float _pausedAt = -1;   // the test animation's frame while paused, or -1

    void HookJointEdits()
    {
        if (_vp == null) return;
        _vp.JointEditHost = this;
        _clipPick.SelectedIndexChanged += (_, _) => _pausedAt = -1;   // another test animation starts from its beginning
        _vp.ClipState = () => _test == null ? (null, false) : ((int)TestFrame(), false);
        _vp.JointGrabbed += (_, _) => { if (_test != null && _anim.Enabled) PauseTestClip(); };
        _vp.PlayToggleRequested += (_, _) => TogglePlay();
    }

    float _from;            // the frame it plays on from

    float TestFrame() => _pausedAt >= 0 ? _pausedAt : _test == null ? 0 : (float)((_from + _clock.Elapsed.TotalSeconds * 30) % _test.FrameCount);

    void PauseTestClip() { _pausedAt = TestFrame(); _anim.Stop(); _clock.Stop(); ShowPlaying(); }

    bool IJointEditHost.TakeAllFrames(IReadOnlyDictionary<int, JointEdit> made)
    {
        if (_session.Plan == null || _showingGame || _vp?.Model is not { } m) return false;
        var rest = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        var turns = new Dictionary<string, Quaternion>(StringComparer.Ordinal);
        foreach (var (i, e) in made)
        {
            if (i < 0 || i >= m.Bones.Count) continue;
            int p = m.Bones[i].Parent;
            if (e.Moves) rest[m.Bones[i].Name] = JointOffsets.ToRest(p >= 0 ? m.Bones[p].BindWorld : Matrix4x4.Identity, e.Move);
            if (e.Turns) turns[m.Bones[i].Name] = e.Turn;
        }
        if (rest.Count + turns.Count == 0) return false;
        if (!_session.MoveJoints(rest, turns)) return false;   // a save is running
        if (rest.Count > 0) _host.Log($"Moved by hand: {string.Join(", ", rest.Keys)} (up to {rest.Values.Max(v => v.Length()) * 100:0.0} cm).");
        if (turns.Count > 0) _host.Log($"Turned by hand: {string.Join(", ", turns.Keys)} (up to {turns.Values.Max(q => 2 * MathF.Acos(Math.Clamp(MathF.Abs(q.W), 0, 1))) * 180 / MathF.PI:0}°).");
        _ = rest.Count > 0 ? AfterJointChange() : AfterTurn();   // a turn is no part of the built model: nothing to make again
        return true;
    }

    IReadOnlyDictionary<string, Quaternion> IJointEditHost.Turns => _session.HandTurns;

    IReadOnlyDictionary<string, Vector3> IJointEditHost.Moves
    {
        get
        {
            var res = new Dictionary<string, Vector3>(StringComparer.Ordinal);
            if (_session.Preview is not { } m) return res;
            float scale = _session.Plan?.Fitted is { Scale: > 1e-6f } f ? f.Scale : 1;
            foreach (var (bone, v) in _session.HandOffsets)
                if (m.Bone(bone) is var b and >= 0) res[bone] = JointOffsets.ToLocal(m.Bones[b].Parent is var p and >= 0 ? m.Bones[p].BindWorld : Matrix4x4.Identity, v * scale);
            return res;
        }
    }

    async Task AfterTurn() { ShowUndo(); ShowStatus(); await RunChecks(); }

    bool IJointEditHost.CanUndo => _session.CanUndo;
    bool IJointEditHost.Undo() { if (!_session.CanUndo) return false; _ = UndoLast(); return true; }
    bool IJointEditHost.Reset(IReadOnlyCollection<int>? bones)
    {
        var names = bones == null || _vp?.Model is not { } m ? null : bones.Where(i => i >= 0 && i < m.Bones.Count).Select(i => m.Bones[i].Name).ToList();
        if (!_session.ResetHand(names)) return false;
        _host.Log(names == null ? "Joints edited by hand put back." : $"Put back: {string.Join(", ", names)}.");
        _ = AfterJointChange();
        return true;
    }

    /// The built model again with the joints as they are now; the view and the test animation's frame stay.
    async Task AfterJointChange()
    {
        ShowUndo(); ShowStatus();
        if (!await RebuildBuilt() || IsDisposed) return;
        await RunChecks();
    }
}
