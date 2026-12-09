using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using OotModStudio.Mods;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Sound;

/// The game's copy of one bank, read once: its unpacked bytes (what a rebuilt bank is compared with) and the parsed
/// bank. Shared by everything in one change: never change its entries (take <see cref="AudioBars.Copy"/> first).
internal sealed class GameBank(byte[] plain, AudioBars bars)
{
    public byte[] Plain { get; } = plain;
    public AudioBars Bars { get; } = bars;
    Dictionary<string, BarsEntry>? _byName;
    public Dictionary<string, BarsEntry> ByName => _byName ??= SoundBanks.ByName(Bars);
    /// What it holds in memory: the unpacked bytes and the parsed copies of them.
    public long Bytes => Plain.Length + GameBanks.SizeOf(Bars);
}

/// A mod's copy of one bank as one change read it: none (<see cref="File"/> null), parsed (<see cref="Bars"/>), or
/// there but not readable as a bank (<see cref="Error"/>: each caller decides what that means, as it did before).
internal sealed class ModBank(string? file, AudioBars? bars, Exception? error)
{
    public string? File { get; } = file;
    public AudioBars? Bars { get; } = bars;
    public Exception? Error { get; } = error;
    Dictionary<string, BarsEntry>? _byName;
    public Dictionary<string, BarsEntry>? ByName => Bars == null ? null : _byName ??= SoundBanks.ByName(Bars);

    /// The file couldn't be read at all (not: it isn't a bank): thrown again, as the read itself threw.
    public void ThrowIfUnreadFile()
    {
        if (Error is IOException) ExceptionDispatchInfo.Capture(Error).Throw();
    }
}

/// The banks one change to a mod's sounds reads (review 2026-11-25, candidate 6: "parse once"): the game's copy of a
/// bank is unpacked and parsed once for the scan, the rebuild and the check after it (it was unpacked 3–4 times per
/// bank, and twice per sound by the check), and the mod's copy once before the rebuild and once after. A
/// <see cref="SoundBankLease"/> keeps one for as long as it is held; the static entry points make one per call.
/// The game's banks are kept up to a share of the RAM (<see cref="Workspace.Throttle.MemoryBudget"/>); past it the
/// least recently used is let go and read again if it is asked for (counted: <see cref="BankTally"/>).
internal sealed class BankReads(Studio studio)
{
    static readonly long Budget = Workspace.Throttle.MemoryBudget(8, 128L << 20, 1L << 30);

    public Studio Studio { get; } = studio;

    readonly object _gate = new();
    readonly Dictionary<string, LinkedListNode<(string Path, GameBank Bank)>> _game = new(StringComparer.Ordinal);
    readonly LinkedList<(string Path, GameBank Bank)> _order = new();
    readonly Dictionary<string, ModBank> _mod = new(StringComparer.OrdinalIgnoreCase);
    long _bytes;
    int _changed;

    /// Files written into or removed from the mod through this change so far (AUD-N2: a rebuild that throws puts the
    /// records back only when this hasn't moved).
    public int FilesChanged => Volatile.Read(ref _changed);
    internal void FileChanged() => Interlocked.Increment(ref _changed);

    /// The game's bank (read once). Throws when there is no dump, or the dump doesn't have it.
    public GameBank Game(string bankPath)
    {
        lock (_gate)
        {
            if (_game.TryGetValue(bankPath, out var hit)) { _order.Remove(hit); _order.AddFirst(hit); return hit.Value.Bank; }
            var (plain, bars) = GameBanks.Read(Studio, bankPath);
            var bank = new GameBank(plain, bars);
            _game[bankPath] = _order.AddFirst((bankPath, bank));
            _bytes += bank.Bytes;
            while (_bytes > Budget && _order.Count > 1 && _order.Last is { } old)
            {
                _order.RemoveLast();
                _game.Remove(old.Value.Path);
                _bytes -= old.Value.Bank.Bytes;
            }
            GameBanks.Offer(Studio, bankPath, bars);   // a source's bank is often one already read here
            return bank;
        }
    }

    /// A bank some sound is taken from (read-only): this change's copy when it has one, else the kept source banks.
    public AudioBars Source(string bankPath)
    {
        lock (_gate) if (_game.TryGetValue(bankPath, out var hit)) return hit.Value.Bank.Bars;
        // not kept either: read it as this change's (a bank a sound is taken from is often one built next, and it
        // would be unpacked a second time for that)
        return GameBanks.Kept(Studio, bankPath) ?? Game(bankPath).Bars;
    }

    static string Key(string modRoot, string bankPath) => Path.GetFullPath(modRoot).TrimEnd('\\', '/') + "|" + bankPath;

    /// The mod's copy of the bank as it is on disk now (read once until it is written or taken).
    public ModBank Mod(string modRoot, string bankPath)
    {
        string key = Key(modRoot, bankPath);
        lock (_gate)
        {
            if (_mod.TryGetValue(key, out var hit)) return hit;
            return _mod[key] = ReadMod(modRoot, bankPath);
        }
    }

    /// <see cref="Mod"/>, and this change forgets it: the caller changes its entries in place, or writes the file.
    public ModBank TakeMod(string modRoot, string bankPath)
    {
        string key = Key(modRoot, bankPath);
        lock (_gate)
        {
            if (_mod.Remove(key, out var hit)) return hit;
            return ReadMod(modRoot, bankPath);
        }
    }

    ModBank ReadMod(string modRoot, string bankPath)
    {
        if (ModdedRomfs.Override(modRoot, bankPath) is not { } f) return new ModBank(null, null, null);
        BankTally.Mod(bankPath);
        try { return new ModBank(f, AudioBars.Parse(Studio.ReadPlain(f, bankPath)), null); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException or IOException) { return new ModBank(f, null, e); }
    }
}

/// The game's banks, read for the sound-bank code: the one place that unpacks and parses one (counted), and the
/// source banks kept between changes (a sound is often picked from the same few banks). The kept banks were a fixed
/// six, whatever their size, which thrashed when picks came from more banks (speed note, 2026-11-25): now as many as
/// fit a share of the RAM (48 to 256 MB), least recently used out first, always at least the last one.
internal static class GameBanks
{
    static readonly long Budget = Workspace.Throttle.MemoryBudget(32, 48L << 20, 256L << 20);
    static readonly object Gate = new();
    static readonly Dictionary<string, LinkedListNode<(string Key, AudioBars Bars, long Bytes)>> ByKey = new(StringComparer.Ordinal);
    static readonly LinkedList<(string Key, AudioBars Bars, long Bytes)> Order = new();
    static long _bytes;

    /// The budget the kept source banks fit in, and how many are kept now (tests).
    internal static long SourceBudget => Budget;
    internal static int SourcesKept { get { lock (Gate) return Order.Count; } }

    /// Unpacks and parses the game's bank. Every read of a game bank by the sound-bank code comes through here.
    internal static (byte[] Plain, AudioBars Bars) Read(Studio studio, string bankPath)
    {
        var van = studio.Vanilla ?? throw new InvalidOperationException("Set the game dump in Settings first.");
        var plain = studio.Game.Decompress(van.Read(bankPath) ?? throw new FileNotFoundException(bankPath + " isn't in the game dump."), bankPath);
        BankTally.Game(bankPath);
        return (plain, AudioBars.Parse(plain));
    }

    internal static long SizeOf(AudioBars bars)
    {
        long n = 0;
        foreach (var e in bars.Entries) n += e.Amta.Length + (e.Bwav?.Length ?? 0);
        return n;
    }

    /// A bank sounds are taken from, parsed (read-only: its entries are shared).
    internal static AudioBars Source(Studio studio, string bankPath)
    {
        string key = studio.DumpKey + "|" + bankPath;
        lock (Gate)
            if (ByKey.TryGetValue(key, out var hit)) { Order.Remove(hit); Order.AddFirst(hit); return hit.Value.Bars; }
        var bars = Read(studio, bankPath).Bars;
        Keep(key, bars);
        return bars;
    }

    /// The kept bank, when it is kept (nothing is read).
    internal static AudioBars? Kept(Studio studio, string bankPath)
    {
        string key = studio.DumpKey + "|" + bankPath;
        lock (Gate)
        {
            if (!ByKey.TryGetValue(key, out var hit)) return null;
            Order.Remove(hit); Order.AddFirst(hit);
            return hit.Value.Bars;
        }
    }

    /// A bank a change parsed anyway is kept for the sources too (no second read when a pick comes from it).
    internal static void Offer(Studio studio, string bankPath, AudioBars bars) => Keep(studio.DumpKey + "|" + bankPath, bars);

    static void Keep(string key, AudioBars bars)
    {
        long size = SizeOf(bars);
        lock (Gate)
        {
            if (ByKey.TryGetValue(key, out var had)) { Order.Remove(had); _bytes -= had.Value.Bytes; }
            ByKey[key] = Order.AddFirst((key, bars, size));
            _bytes += size;
            while (_bytes > Budget && Order.Count > 1 && Order.Last is { } old)
            {
                Order.RemoveLast();
                ByKey.Remove(old.Value.Key);
                _bytes -= old.Value.Bytes;
            }
        }
    }
}

/// Counts what the sound-bank code reads and builds, for the tests that hold it to "one read of a bank per change"
/// and "only the banks that changed" (candidate 6). Off unless a test begins one; it follows the work it starts
/// (Task.Run included), so tests running at the same time don't count each other's.
internal sealed class BankTally
{
    static readonly AsyncLocal<BankTally?> Now = new();

    public static BankTally? Current => Now.Value;

    /// Starts counting on this flow of work (call <see cref="End"/> when done).
    public static BankTally Begin() { var t = new BankTally(); Now.Value = t; return t; }
    public static void End() => Now.Value = null;

    /// Times each of the game's banks was unpacked and parsed; and each of the mod's.
    public ConcurrentDictionary<string, int> GameReads { get; } = new(StringComparer.Ordinal);
    public ConcurrentDictionary<string, int> ModReads { get; } = new(StringComparer.Ordinal);
    /// The banks built (SoundBanks.Build), in order.
    public ConcurrentQueue<string> Built { get; } = new();
    int _packs, _encodes;
    /// Banks packed (each is also unpacked once to check it), and imported files made into the game's format.
    public int Packs => _packs;
    public int Encodes => _encodes;

    public int GameReadsOf(string bank) => GameReads.GetValueOrDefault(bank);
    public int ModReadsOf(string bank) => ModReads.GetValueOrDefault(bank);

    internal static void Game(string bank) => Current?.GameReads.AddOrUpdate(bank, 1, (_, n) => n + 1);
    internal static void Mod(string bank) => Current?.ModReads.AddOrUpdate(bank, 1, (_, n) => n + 1);
    internal static void Build(string bank) => Current?.Built.Enqueue(bank);
    internal static void Pack() { if (Current is { } t) Interlocked.Increment(ref t._packs); }
    internal static void Encode() { if (Current is { } t) Interlocked.Increment(ref t._encodes); }

    public override string ToString() =>
        $"game banks read: {string.Join(", ", GameReads.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{Path.GetFileName(kv.Key)} ×{kv.Value}"))}; "
        + $"mod banks read: {string.Join(", ", ModReads.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{Path.GetFileName(kv.Key)} ×{kv.Value}"))}; "
        + $"built: {string.Join(", ", Built.Select(Path.GetFileName))}; packs {Packs}; encodes {Encodes}";
}
