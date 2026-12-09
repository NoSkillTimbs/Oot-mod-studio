using System.Text;
using System.Text.Json;

namespace OotModStudio.Workspace;

/// What a read of a library side-file found (<see cref="LibraryFile"/>).
public enum LibraryFileState
{
    /// There is no such file: nothing was ever kept (or it was taken away on purpose). Saving is allowed.
    Missing,
    /// The file is there and was read and parsed. It may hold no entries (<see cref="LibraryRead.IsEmpty"/>): that is
    /// still Found, "empty on purpose", not Missing. Saving is allowed.
    Found,
    /// The file is there but couldn't be read (locked by a sync tool, no access) or couldn't be parsed (hand-edited
    /// badly, cut short). What it holds is NOT known, so it must never be treated as empty: saving is refused.
    Unreadable,
}

/// The result of one read of a side-file, and the token a save needs: <see cref="LibraryFile.Save"/> takes it, so a
/// store can't write a file without having looked at what the read of it said. Made only by <see cref="LibraryFile"/>.
public abstract class LibraryRead
{
    private protected LibraryRead(string path, LibraryFileState state, bool isEmpty, string? reason, string? setAsideCopy)
    {
        Path = path; State = state; IsEmpty = isEmpty; Reason = reason; SetAsideCopy = setAsideCopy;
    }

    /// The file that was read (and the one a save with this result writes).
    public string Path { get; }
    public LibraryFileState State { get; }
    public bool Found => State == LibraryFileState.Found;
    public bool Missing => State == LibraryFileState.Missing;
    public bool Unreadable => State == LibraryFileState.Unreadable;

    /// Found, and the file holds no entries: empty on purpose (a store that writes an empty file to say "this
    /// version's layer, with nothing in it"). False for Missing and Unreadable.
    public bool IsEmpty { get; }

    /// A save with this result is allowed (anything but Unreadable).
    public bool CanSave => !Unreadable;

    /// Unreadable: the bare reason (the exception's message). Null otherwise.
    public string? Reason { get; }

    /// Unreadable: the copy of the file kept beside it before anything else happens ("name.unreadable",
    /// "name.unreadable.2" … up to <see cref="LibraryFile.SetAsideCap"/>). Null when the file couldn't be read at
    /// all (locked), so there was nothing to copy; and null for Found and Missing.
    public string? SetAsideCopy { get; }

    /// Unreadable: a whole sentence for the user, e.g. "Couldn't read .equipment-offsets.json (…); try again. A
    /// copy was kept as .equipment-offsets.json.unreadable." Null otherwise.
    public string? Problem => !Unreadable ? null
        : $"Couldn't read {System.IO.Path.GetFileName(Path)} ({Reason}); try again."
          + (SetAsideCopy != null ? $" A copy was kept as {System.IO.Path.GetFileName(SetAsideCopy)}." : "");
}

/// <see cref="LibraryRead"/> with the parsed value.
public sealed class LibraryRead<T> : LibraryRead
{
    internal LibraryRead(string path, LibraryFileState state, T? value, bool isEmpty, string? reason, string? setAsideCopy)
        : base(path, state, isEmpty, reason, setAsideCopy) => Value = value;

    /// Found: what the parse made of the file. Default (null) for Missing and Unreadable.
    public T? Value { get; }

    /// The value when Found, else <paramref name="fallback"/>. For SHOWING things only: a store that then saves must
    /// still pass this result to <see cref="LibraryFile.Save"/>, which refuses when it was Unreadable.
    public T ValueOr(T fallback) => Found && Value is { } v ? v : fallback;
}

/// A save was refused because the read of the file it would replace was Unreadable: what the file holds isn't
/// known, so writing over it could lose it. An <see cref="IOException"/>, so code that already reports file
/// trouble reports this too; the message is a plain sentence for the user. Nothing was written.
public sealed class LibraryFileUnreadableException : IOException
{
    public LibraryFileUnreadableException(LibraryRead read)
        : base($"Couldn't read {System.IO.Path.GetFileName(read.Path)} ({read.Reason}), so it wasn't saved over and nothing was changed; try again."
               + (read.SetAsideCopy != null ? $" A copy was kept as {System.IO.Path.GetFileName(read.SetAsideCopy)}." : ""))
        => Read = read;

    /// The read that the refused save was given.
    public LibraryRead Read { get; }
}

/// The one way a library side-file (a small file a mod keeps beside its romfs: .equipment-offsets.json, the text
/// layer, the voice records …) is read and written, so "couldn't read it" is never taken for "it's empty"
/// (review 2026-11-25, candidate 2; EQ-N1 and its siblings).
///
/// The rules, each kept here once:
///  1. A read is Found, Missing or Unreadable (<see cref="LibraryFileState"/>). Unreadable covers a file that can't
///     be opened (IOException, UnauthorizedAccessException: locked by OneDrive/Dropbox, no access) and one the
///     caller's parse rejects (JsonException, FormatException, InvalidDataException, InvalidOperationException).
///  2. An Unreadable file is copied aside before anything else (name.unreadable, then .2 … up to
///     <see cref="SetAsideCap"/>), when its bytes could be read at all. The same bytes are never copied twice.
///  3. A save takes the read's result and is refused when it was Unreadable (<see cref="LibraryFileUnreadableException"/>,
///     or false from the Try forms). So does <see cref="Delete"/>.
///  4. A write is atomic: a temp file in the same folder, moved over the file; a sharing violation is retried briefly.
///  5. A file with no entries is Found and <see cref="LibraryRead.IsEmpty"/>, not Missing.
///  6. A change that spans several files sets a mark first and clears it last (<see cref="MarkUnfinished"/>), so a
///     reader can tell the last change stopped part way.
///
/// A read-modify-write store:
/// <code>
/// var read = LibraryFile.Read(path, text => Parse(text), isEmpty: v => v.Count == 0);
/// if (read.Unreadable) { warn(read.Problem); }             // show it; never carry on as if the file were empty
/// var entries = read.ValueOr(new Dictionary&lt;string, Entry&gt;());
/// entries[key] = entry;
/// LibraryFile.Save(read, Serialize(entries));               // throws LibraryFileUnreadableException when read.Unreadable
/// // or: if (!LibraryFile.TrySave(read, Serialize(entries), out string? problem)) warn(problem);
/// </code>
public static class LibraryFile
{
    /// How many set-aside copies of one file are kept. When all are used and the file is unreadable in a new way,
    /// the oldest copy is the one replaced.
    public const int SetAsideCap = 5;

    /// The names this module gives the files it keeps beside a side-file (name + suffix): the set-aside copy of an
    /// unreadable file (".unreadable", then ".unreadable.2" …), the temp file of an atomic write (".writing", the
    /// same name ModWrites uses inside romfs) and the "unfinished" mark. Code that lists or installs a mod's files
    /// leaves them out through <see cref="IsHelperFile"/>, not through its own list.
    public const string SetAsideSuffix = ".unreadable", WritingSuffix = ".writing", UnfinishedSuffix = ".unfinished";

    /// Whether <paramref name="fileName"/> (a name or a path) is one of the files this module keeps beside a
    /// side-file (<see cref="SetAsideSuffix"/>, <see cref="WritingSuffix"/>, <see cref="UnfinishedSuffix"/>), never a
    /// file of the mod's own.
    public static bool IsHelperFile(string fileName)
    {
        string name = Path.GetFileName(fileName);
        if (name.EndsWith(WritingSuffix, StringComparison.Ordinal) || name.EndsWith(UnfinishedSuffix, StringComparison.Ordinal) || name.EndsWith(SetAsideSuffix, StringComparison.Ordinal)) return true;
        // name.unreadable.2 … name.unreadable.<SetAsideCap>
        int dot = name.LastIndexOf('.');
        return dot > 0 && int.TryParse(name.AsSpan(dot + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n)
               && n >= 2 && n <= SetAsideCap && name.AsSpan(0, dot).EndsWith(SetAsideSuffix, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ reading

    /// Reads a text side-file. <paramref name="parse"/> gets the file's text (a UTF-8/UTF-16 byte order mark is
    /// understood and dropped) and returns the value, or throws JsonException, FormatException, InvalidDataException
    /// or InvalidOperationException for a file it can't make sense of: that is Unreadable, with a set-aside copy.
    /// Any other exception from the parse is a bug and comes out as it is.
    /// <paramref name="isEmpty"/>: whether a parsed value holds no entries (default: the text is blank).
    /// Never throws for a missing, locked or broken file. A null or blank path reads as Missing.
    public static LibraryRead<T> Read<T>(string? path, Func<string, T> parse, Func<T, bool>? isEmpty = null)
    {
        bool blank = false;
        return ReadBytes(path, bytes => { string text = Decode(bytes); blank = string.IsNullOrWhiteSpace(text); return parse(text); }, isEmpty ?? (_ => blank));
    }

    /// <see cref="Read"/> for a binary side-file: <paramref name="parse"/> gets the file's bytes
    /// (<paramref name="isEmpty"/> default: no bytes).
    public static LibraryRead<T> ReadBytes<T>(string? path, Func<byte[], T> parse, Func<T, bool>? isEmpty = null)
    {
        if (string.IsNullOrWhiteSpace(path)) return new LibraryRead<T>(path ?? "", LibraryFileState.Missing, default, false, null, null);
        byte[] bytes;
        try
        {
            if (!File.Exists(path)) return new LibraryRead<T>(path, LibraryFileState.Missing, default, false, null, null);
            bytes = Retry(() => ReadShared(path));
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new LibraryRead<T>(path, LibraryFileState.Missing, default, false, null, null);   // gone between the look and the read
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // it is there but can't be opened: nothing to copy aside, and nothing known about what it holds
            return new LibraryRead<T>(path, LibraryFileState.Unreadable, default, false, e.Message, null);
        }
        try
        {
            T value = parse(bytes);
            bool empty = isEmpty != null ? isEmpty(value) : bytes.Length == 0;
            return new LibraryRead<T>(path, LibraryFileState.Found, value, empty, null, null);
        }
        catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or InvalidOperationException)
        {
            return new LibraryRead<T>(path, LibraryFileState.Unreadable, default, false, e.Message, SetAside(path, bytes));
        }
    }

    /// The state of a file whose content needs no parsing (any content is Found; no bytes is IsEmpty).
    public static LibraryRead<byte[]> ReadRaw(string? path) => ReadBytes(path, b => b);

    static byte[] ReadShared(string path)
    {
        // others may go on writing or replacing it (a sync tool): we only want its bytes
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var bytes = new byte[fs.Length];
        fs.ReadExactly(bytes);
        return bytes;
    }

    static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    // ------------------------------------------------------------------ the set-aside copy

    /// The set-aside copies of <paramref name="path"/> that exist, in slot order (name.unreadable, name.unreadable.2 …).
    public static IReadOnlyList<string> SetAsideCopies(string path) => Slots(path).Where(File.Exists).ToList();

    static IEnumerable<string> Slots(string path) =>
        Enumerable.Range(1, SetAsideCap).Select(n => path + SetAsideSuffix + (n == 1 ? "" : "." + n.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// Keeps <paramref name="bytes"/> (the unreadable file's content) beside the file and returns the copy's path;
    /// null when it couldn't be written. A copy that already holds the same bytes is used as it is.
    static string? SetAside(string path, byte[] bytes)
    {
        try
        {
            var slots = Slots(path).ToList();
            string? free = null;
            foreach (string slot in slots)
            {
                if (!File.Exists(slot)) { free ??= slot; continue; }
                try { if (new FileInfo(slot).Length == bytes.Length && ReadShared(slot).AsSpan().SequenceEqual(bytes)) return slot; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            // every slot holds some other broken version: the oldest one makes room (the cap; see SetAsideCap)
            string target = free ?? slots.OrderBy(File.GetLastWriteTimeUtc).First();
            WriteAtomic(target, bytes);
            return target;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// The user was told a file couldn't be read and chose to replace it (a settings file that starts again): a read
    /// that a save may use, when the unreadable file's bytes were kept aside (<see cref="LibraryRead.SetAsideCopy"/>)
    /// and that copy still reads. Null when they weren't (the file couldn't be opened at all, or the copy is gone):
    /// then what the file holds is kept nowhere else and replacing it stays refused. Not for stores whose records
    /// matter more than a fresh start: they keep refusing until the file reads.
    public static LibraryRead<byte[]>? ReplaceKept(LibraryRead unreadable)
    {
        ArgumentNullException.ThrowIfNull(unreadable);
        if (!unreadable.Unreadable || unreadable.SetAsideCopy is not { } copy) return null;
        var kept = ReadRaw(copy);
        return kept.Found ? new LibraryRead<byte[]>(unreadable.Path, LibraryFileState.Found, kept.Value, kept.IsEmpty, null, copy) : null;
    }

    /// Copies <paramref name="file"/> to <paramref name="copy"/> once (a format copy kept before a store's first
    /// write in a newer format, e.g. EquipmentOffsets' 1.5.2-format copy): read shared and written atomically, with
    /// the same brief retry as a save. Nothing happens when the copy is already there or the file isn't. Returns
    /// whether a copy was made. Throws IOException or UnauthorizedAccessException when it can't be made.
    public static bool KeepCopyOnce(string file, string copy)
    {
        if (File.Exists(copy) || !File.Exists(file)) return false;
        byte[] bytes;
        try { bytes = Retry(() => ReadShared(file)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
        WriteAtomic(copy, bytes);
        return true;
    }

    // ------------------------------------------------------------------ writing

    /// Writes <paramref name="text"/> (UTF-8, no byte order mark) as the file <paramref name="read"/> was read from:
    /// atomically, with a brief retry on a sharing violation. Empty text writes an empty file ("empty on purpose"),
    /// it does not delete. Throws <see cref="LibraryFileUnreadableException"/>, writing nothing, when the read was
    /// Unreadable; IOException or UnauthorizedAccessException when the file can't be written (the old file is then
    /// still whole). The same result may be used for later saves of the same file.
    public static void Save(LibraryRead read, string text) => SaveBytes(read, new UTF8Encoding(false).GetBytes(text));

    /// <see cref="Save"/> for bytes.
    public static void SaveBytes(LibraryRead read, byte[] bytes)
    {
        Allow(read);
        WriteAtomic(read.Path, bytes);
    }

    /// <see cref="Save"/> without the throw: false, and why in a plain sentence, when the save was refused (the
    /// read was Unreadable) or the file couldn't be written. Nothing is lost either way.
    public static bool TrySave(LibraryRead read, string text, out string? problem) => Try(() => Save(read, text), read, "save", out problem);

    /// <see cref="SaveBytes"/> without the throw (see <see cref="TrySave"/>).
    public static bool TrySaveBytes(LibraryRead read, byte[] bytes, out string? problem) => Try(() => SaveBytes(read, bytes), read, "save", out problem);

    /// Takes the file away (a store with nothing left to keep; after it a read is Missing). Refused like a save
    /// when the read was Unreadable. No file: nothing happens.
    public static void Delete(LibraryRead read)
    {
        Allow(read);
        DeleteIfThere(read.Path);
    }

    /// <see cref="Delete"/> without the throw (see <see cref="TrySave"/>).
    public static bool TryDelete(LibraryRead read, out string? problem) => Try(() => Delete(read), read, "remove", out problem);

    static void Allow(LibraryRead read)
    {
        ArgumentNullException.ThrowIfNull(read);
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        if (string.IsNullOrWhiteSpace(read.Path)) throw new ArgumentException("The read has no file path, so there is nowhere to save.", nameof(read));
    }

    static bool Try(Action act, LibraryRead read, string verb, out string? problem)
    {
        try { act(); problem = null; return true; }
        catch (LibraryFileUnreadableException e) { problem = e.Message; return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Couldn't {verb} {Path.GetFileName(read.Path)} ({e.Message}); try again.";
            return false;
        }
    }

    static void DeleteIfThere(string file)
    {
        try { Retry(() => { File.Delete(file); return true; }); }
        catch (DirectoryNotFoundException) { }   // no folder, so no file
    }

    /// Written beside the file and moved over it: a crash or a failed move never leaves half a file.
    static void WriteAtomic(string path, byte[] bytes)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
        string tmp = path + WritingSuffix;
        try
        {
            Retry(() =>
            {
                using var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
                fs.Write(bytes);
                fs.Flush(flushToDisk: true);
                return true;
            });
            Retry(() => { File.Move(tmp, path, overwrite: true); return true; });
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// Runs a file operation, trying again a few times (about half a second in all: 8 tries) while another program holds
    /// the file: a sync tool's lock is usually gone in a moment. The last failure comes out as it is.
    static T Retry<T>(Func<T> op)
    {
        const int tries = 8;
        for (int attempt = 1; ; attempt++)
        {
            try { return op(); }
            catch (Exception e) when (attempt < tries && IsBusy(e)) { Thread.Sleep(20 * attempt); }
        }
    }

    /// A sharing or lock violation (ERROR_SHARING_VIOLATION 32, ERROR_LOCK_VIOLATION 33), or access denied (what
    /// replacing a file another program has open reports).
    static bool IsBusy(Exception e) =>
        e is UnauthorizedAccessException
        || (e is IOException and not (FileNotFoundException or DirectoryNotFoundException or PathTooLongException) && (e.HResult & 0xFFFF) is 32 or 33);

    // ------------------------------------------------------------------ the "unfinished" mark

    /// Before a change that writes several files (a side-file's records plus the game files they describe): leaves
    /// a mark beside <paramref name="path"/> saying <paramref name="what"/> is under way. Clear it with
    /// <see cref="ClearUnfinished"/> only after the last file is written. If the change stops part way (an error,
    /// the app closed), the mark stays and <see cref="Unfinished"/> says so: the next run finishes or redoes the
    /// change instead of trusting records that may be ahead of the files (no rolling back over files already
    /// written). Throws IOException or UnauthorizedAccessException when the mark can't be written: don't start.
    ///
    /// The audio path keeps the same fact as a field in its own file ("unfinished": true in .audio-choices.json,
    /// AudioChoiceSet.Unfinished); this is the same idea for a store with no such field, or a change over several stores.
    public static void MarkUnfinished(string path, string what) =>
        WriteAtomic(path + UnfinishedSuffix, new UTF8Encoding(false).GetBytes(string.IsNullOrWhiteSpace(what) ? "a change" : what.Trim()));

    /// The change marked by <see cref="MarkUnfinished"/> is complete. No mark: nothing happens.
    public static void ClearUnfinished(string path) => DeleteIfThere(path + UnfinishedSuffix);

    /// What the last multi-file change of <paramref name="path"/> was, when it didn't finish (the text given to
    /// <see cref="MarkUnfinished"/>); null when the last change finished or there was none. A mark that is there
    /// but can't be read still counts as unfinished ("a change").
    public static string? Unfinished(string path)
    {
        var mark = Read(path + UnfinishedSuffix, text => text.Trim());
        return mark.Missing ? null : mark.Found && mark.Value is { Length: > 0 } what ? what : "a change";
    }

    /// The last multi-file change of <paramref name="path"/> didn't finish (see <see cref="Unfinished"/>).
    public static bool IsUnfinished(string path) => Unfinished(path) != null;
}
