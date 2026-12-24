using OotModStudio.Import;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// The finished preview: the quick one shows at once, and once nothing has changed for a moment the model is made as
/// it will be saved, in the background, and put in its place.
public sealed partial class ImportScreen
{
    internal const string QuickWords = "Quick preview", FinishedWords = "As it will be saved";
    /// How long nothing may change before the finished one is started.
    const double QuietSeconds = 1.5;

    readonly Label _previewKind = new() { AutoSize = true, UseMnemonic = false, Tag = "muted", Text = QuickWords, Margin = new Padding(8, 0, 0, 0) };
    readonly System.Windows.Forms.Timer _finishTimer = new() { Interval = 250 };
    readonly System.Diagnostics.Stopwatch _quiet = new();
    int _seenChanges = -1, _triedChanges = -1;
    bool _making;
    PreviewModel? _shownFinished;

    void NewFinishedPreview()
    {
        _play.Row(_previewKind, _hairNote);
        _finishTimer.Tick += async (_, _) => await FinishTick();
        _finishTimer.Start();
        FormClosed += (_, _) => _finishTimer.Dispose();
    }

    /// The textures of the model the preview shows as the user's own.
    ITextureSource MyTextures(ImportPlan plan) =>
        _session.Finished is { } done ? done.Textures(_host.GameTextures) : new ImportTextures(plan.Materials, _host.GameTextures);

    internal async Task FinishTick()
    {
        if (IsDisposed) return;   // (no viewport in the tests: the steps are the same, nothing is drawn)
        if (_session.Changes != _seenChanges)
        {
            _seenChanges = _session.Changes;
            _quiet.Restart();
            if (_session.Finished == null)
            {
                _previewKind.Text = QuickWords;
                // a change that made nothing again (a turned joint, the quality) still leaves the old finished one up
                if (_shownFinished != null && _vp != null && ReferenceEquals(_vp.Model, _shownFinished)) await ShowMyModel();
                _shownFinished = null;
            }
            return;
        }
        // turns by hand are drawn over the quick model; the finished one would have them twice
        if (_making || _triedChanges == _seenChanges || _quiet.Elapsed.TotalSeconds < QuietSeconds || _checking || _saving || _session.Building
            || _session.Finished != null || _session.Built == null || _session.HandTurns.Count > 0 || _openPart != null || _showingGame || _outfitShown != null) return;
        _making = true; _triedChanges = _seenChanges;
        var times = new List<string>();
        try
        {
            string romfs = _intoMod?.Romfs ?? Path.Combine(Path.GetTempPath(), "OotModStudio-no-mod", "romfs");   // only read
            var made = await _session.MakeFinished(romfs, line => { lock (times) times.Add(line); });
            if (made == null || IsDisposed) return;
            foreach (var line in times) _host.Log(line);
            await ShowMyModel();
            if (IsDisposed || !ReferenceEquals(_session.Finished, made)) return;
            _shownFinished = made.Model;
            _previewKind.Text = FinishedWords;
            await RunChecks();
        }
        catch (Exception ex)
        {
            _host.Log($"Couldn't make the finished preview: {ex.Message}");
            if (!IsDisposed) _previewKind.Text = $"{QuickWords} (the finished one failed: {ex.Message})";
        }
        finally { _making = false; }
    }

    /// The model (finished when there is one) back in the preview with the same view, pose and animation.
    async Task ShowMyModel()
    {
        if (_vp == null || _session.Plan is not { } plan || _session.Preview is not { } mine || _showingGame || _outfitShown != null) return;
        var view = View();
        _vp.SetHighlight(null);
        await _host.ShowInViewport(_vp, mine);
        if (IsDisposed || !ReferenceEquals(_session.Preview, mine)) return;
        _vp.Textures = MyTextures(plan);
        PutView(view);
        ShowTestFrame();
        _vp.Invalidate();
    }
}
