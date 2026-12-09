using OotModStudio.Mods;

namespace OotModStudio.Gui.Schedule;

/// The write buttons of the Schedules files (schedules, dialogue, animation import) follow UI decision 2: the button
/// names the working mod ("Into:" at the top) and writes straight into it. With none the button asks, with the Into
/// list (<see cref="ModPicker"/>).
static class WorkingModWrite
{
    public const int MaxName = 24;

    /// The working mod from a tab's mod-root function; null when none is chosen.
    public static ModTarget? Of(Func<string?> root)
    {
        if (root() is not { Length: > 0 } r) return null;
        string full = Path.GetFullPath(r);
        return new ModTarget(Path.GetFileName(full.TrimEnd('\\', '/')), full);
    }

    public static string Short(string name) => name.Length <= MaxName ? name : name[..(MaxName - 1)] + "…";

    /// "Save to Malon swap", or "Save to…" (it will ask) with no working mod.
    public static string Label(ModTarget? mod, string what = "") =>
        mod == null ? $"Save{what} to…" : $"Save{what} to {Short(mod.Name)}";

    /// Runs a write of these tabs (a Talk line, Schedules, a place's lines, an animation import, sequence slots) into
    /// <paramref name="mod"/> inside a write session (review 3 card 1, DLG-B3): the install countdown, installs and
    /// the install check wait for it, as they wait for a swap. Committed when <paramref name="write"/> returns, failed
    /// (a waiting install is dropped) when it throws, or when <paramref name="write"/> fails the session itself. The
    /// text layer's save is not a mod write and needs none. <paramref name="mod"/> null: a write across several mods
    /// (clearing imported animations); the session covers every mod while it is open.
    /// While an install is copying the mods the write waits for it (WRITE-B1; the write gate owns the rule): awaited
    /// here, so the window's thread stays free.
    public static async Task<T> InSessionAsync<T>(Studio studio, ModTarget? mod, string what, Func<ModWriteSession, Task<T>> write)
    {
        using var session = await ModWrites.OpenAsync(studio, mod, what);
        var result = await write(session);
        session.Commit();
        return result;
    }

    /// <see cref="InSessionAsync{T}"/> for a write on the calling thread. While an install is copying the mods,
    /// <see cref="ModWrites.Open"/> waits for it: a pool thread blocks; the window's thread waits in the window's
    /// small "Waiting for the install" dialog (it never blocks), and <see cref="ModWriteRefusedException"/> (an
    /// IOException) is thrown, with nothing written, when the user chose "Don't write" there.
    public static T InSession<T>(Studio studio, ModTarget? mod, string what, Func<ModWriteSession, T> write)
    {
        using var session = ModWrites.Open(studio, mod, what);
        var result = write(session);
        session.Commit();
        return result;
    }
}
