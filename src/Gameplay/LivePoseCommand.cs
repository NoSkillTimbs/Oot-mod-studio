using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OotModStudio.Workspace;

namespace OotModStudio.Gameplay;

/// What <c>live-pose</c> was asked to do. <see cref="Inspect"/>: inspection mode is on for this one run.
public sealed record LivePoseRequest(string OutFile, TimeSpan Length, string? Model, bool Inspect, bool NoPictures = false, bool PicturesOnly = false);

/// The try-out on a real game (the <c>live-pose</c> command): what is running, whether its window can be pictured, and
/// whether the model's movement can be found. It never saves the settings.
public static class LivePoseCommand
{
    public const int Pictures = 6;
    /// Matches printed; the file has them all.
    const int Printed = 20;

    /// The exit code: 0 when the movement was followed, 2 when not. The pictures, the memory and the skeletons come from
    /// the caller, so tests give their own.
    internal static int Run(StudioConfig cfg, LivePoseRequest ask, IGameProcesses processes, IWindowCapture capture,
        Func<IEnumerable<string>, IReadOnlyList<PoseSkeleton>> load, Func<GameState, IMemory?> open, Func<bool> savedOn,
        Action<string> say, CancellationToken stop, TimeSpan? pictureEvery = null, TimeSpan? searching = null)
    {
        cfg.NoSave = true;
        if (!ask.Inspect && !cfg.InspectionMode) throw new InvalidOperationException("Turn inspection mode on in the app first, or add --inspect.");
        // --inspect stands for the switch: the saved one isn't asked
        Func<bool> stillOn = ask.Inspect ? () => true : savedOn;
        var game = new GameWatcher(processes, () => cfg.Targets.ToList()).Look() ?? throw new InvalidOperationException("No game is running.");
        IReadOnlyList<string> files = ask.Model is { } named ? [Path.GetFullPath(named)] : game.ModelFiles;
        // said first, so that the user can wait and start again
        if (!ask.NoPictures && capture.Capture(game.Window, game.Pid, out var now) == CaptureStatus.Ok && Loading(now!))
            say("The game looks like it's on a loading screen (nearly all black). Wait until you see Link, then run this again.");
        say($"Game: {game.GameName}");
        say($"Mod: {game.Instance?.ModelName ?? (game.Mods.Count > 0 ? string.Join(", ", game.Mods) : "none")}{(game.Unsure is { } why ? $" ({why})" : "")}");
        say($"Models: {(files.Count > 0 ? string.Join(", ", files.Select(f => Path.GetFileName(f))) : "none")}");

        var (pictures, picture, verdict) = ask.NoPictures ? ([], null, "Pictures: not tried (--no-pictures).")
            : Look(game, capture, Path.GetFullPath(ask.OutFile), say, stop, pictureEvery ?? TimeSpan.FromSeconds(1));
        if (ask.PicturesOnly) files = [];

        var skeletons = files.Count > 0 && !stop.IsCancellationRequested ? load(files).Where(PoseFinder.Usable).ToArray() : [];
        string? nothing = ask.PicturesOnly ? "only pictures were asked for (--pictures-only)" : files.Count == 0 ? "there is no installed Link model to look for (name one with --model)"
            : skeletons.Length == 0 ? "the model's skeleton couldn't be read (is the game dump set?)" : null;
        var about = new { game = game.GameName, mods = game.Mods, unsure = game.Unsure, models = files.Select(f => Path.GetFileName(f)).ToArray(), pictures, pictureFile = picture };
        if (skeletons.Length > 0 && !stop.IsCancellationRequested) say("Searching for the movement. Keep Link on screen and the game running; Ctrl+C stops.");
        var done = LivePoseRecording.Record(() => open(game), skeletons, ask.Length, ask.OutFile, stillOn, say, stop, about, searching, Printed, new ScanOptions());
        string file = Path.GetFullPath(ask.OutFile);
        say(verdict);
        say(stop.IsCancellationRequested ? $"Result: stopped by you; what there was is in {file}."
            : done.Poses > 0 ? $"Result: the movement was followed, and {done.Poses} poses are in {file}."
            : done.Still ? $"Result: the model was found but it never moved, so there is no movement to look at. Walk about while this runs; the figures are in {file}."
            : nothing != null ? $"Result: the movement wasn't searched for, because {nothing}; the figures are in {file}."
            : $"Result: the movement wasn't found ({done.Searches} search(es), {done.Matches} skeleton(s) in the last, none followed); the figures are in {file}.");
        return done.Poses > 0 ? 0 : 2;
    }

    /// Pictures of the game's window a moment apart; the last one is saved, to see what the app sees.
    static (List<object> Figures, string? File, string Verdict) Look(GameState game, IWindowCapture capture, string outFile,
        Action<string> say, CancellationToken stop, TimeSpan every)
    {
        var figures = new List<object>();
        GameFrame? last = null, before = null;
        int good = 0, changed = 0;
        var took = new List<double>();
        for (int i = 1; i <= Pictures && !stop.IsCancellationRequested; i++)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var status = capture.Capture(game.Window, game.Pid, out var frame);
            double ms = clock.Elapsed.TotalMilliseconds;
            took.Add(ms);
            bool? oneColour = frame == null ? null : GameplaySession.OneColour(frame);
            bool? same = frame == null || before == null ? null : frame.Bgra.AsSpan().SequenceEqual(before.Bgra);
            if (status == CaptureStatus.Ok && oneColour == false) good++;
            if (same == false) changed++;
            figures.Add(new { width = frame?.Width, height = frame?.Height, status = status.ToString(), oneColour, sameAsBefore = same, milliseconds = Math.Round(ms, 1) });
            say($"Picture {i} of {Pictures}: " + (frame == null ? (status == CaptureStatus.Minimised ? "the game is minimised" : "the window can't be pictured")
                : $"{frame.Width}x{frame.Height}, {status}, {(oneColour == true ? "one colour" : "not one colour")}{(same == null ? "" : same == true ? ", same as the one before" : ", different from the one before")}") + $" (took {ms:0} ms)");
            last = before = frame;
            if (i < Pictures) stop.WaitHandle.WaitOne(every);
        }
        if (took.Count > 0) say($"Taking a picture took {took.Average():0} ms on average, {took.Max():0} ms at most.");
        string? saved = null;
        if (last != null)
        {
            string png = Path.ChangeExtension(outFile, ".png");
            if (png.Equals(outFile, StringComparison.OrdinalIgnoreCase)) png = Path.ChangeExtension(outFile, null) + "-picture.png";
            try { Save(last, png); saved = png; say($"The last picture is saved as {png}"); }
            catch (Exception e) when (e is ExternalException or IOException or UnauthorizedAccessException) { say("The picture couldn't be saved: " + e.Message); }
        }
        string verdict = good == 0 ? "Pictures: they don't work on this window."
            : good < figures.Count ? $"Pictures: only {good} of {figures.Count} worked."
            : changed == 0 ? "Pictures: they arrive but never change (is the game paused?)."
            : "Pictures: they work. Check that the saved one shows the game.";
        return (figures, saved, verdict);
    }

    /// Nearly all black, leaving out the top and bottom where an emulator has its menu and status bars.
    internal static bool Loading(GameFrame f)
    {
        int dark = 0, seen = 0;
        for (int y = f.Height / 12; y < f.Height - f.Height / 12; y += 4)
            for (int x = 0; x < f.Width; x += 4, seen++)
            {
                int i = (y * f.Width + x) * 4;
                if (f.Bgra[i] < 24 && f.Bgra[i + 1] < 24 && f.Bgra[i + 2] < 24) dark++;
            }
        return seen > 0 && dark >= seen * 0.95;
    }

    static void Save(GameFrame f, string file)
    {
        using var picture = new Bitmap(f.Width, f.Height, PixelFormat.Format32bppRgb);
        var data = picture.LockBits(new Rectangle(0, 0, f.Width, f.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(f.Bgra, 0, data.Scan0, f.Bgra.Length);
        picture.UnlockBits(data);
        picture.Save(file, ImageFormat.Png);
    }
}
