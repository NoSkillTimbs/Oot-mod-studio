using OotModStudio.Schedule;

namespace OotModStudio.Mods;

/// What one mod's copy of a game table changes against the game's: rows it adds, changes and takes out.
public sealed record RsdbChanges(string Mod, IReadOnlyList<string> Added, IReadOnlyList<string> Changed, IReadOnlyList<string> Removed)
{
    public int Count => Added.Count + Changed.Count + Removed.Count;
}

/// A game table merged from several mods' copies: the table's bytes (BYML, not compressed), what each mod changed,
/// and the rows a mod lost because a higher mod changed the same row differently.
public sealed record RsdbMerged(byte[] Plain, int Rows, IReadOnlyList<RsdbChanges> Changes, IReadOnlyList<PlanLoss> Losses);

/// The install's merge of a game table (RSDB/&lt;Name&gt;.Product.&lt;ver&gt;.rstbl.byml.zs) that more than one mod ships.
/// A table is a BYML list of rows, each a dictionary with its id in "__RowId" (<see cref="RsdbTable.IdKey"/>); the
/// game looks rows up by that id. The merge is three-way against the game's own table, per row:
///   - a row a mod adds, changes or takes out (its copy differs from the game's there) is that mod's change;
///   - changes are applied lowest mod first, so every mod's rows are in the result;
///   - a row two mods change differently is the higher mod's, and the lower mod's loss is recorded by row id
///     (two mods making the same change lose nothing).
/// Rows stay in the game's order (ordinal by id, as every table of the game is). A table that isn't a list of rows
/// with one id each can't be merged this way: <see cref="Merge"/> throws <see cref="InvalidDataException"/> and the
/// install falls back to the whole file of the highest mod.
public static class RsdbMerge
{
    public static bool IsTable(string romfsPath) =>
        romfsPath.StartsWith(RsdbTable.Folder, StringComparison.Ordinal) && romfsPath.EndsWith(RsdbTable.Suffix, StringComparison.OrdinalIgnoreCase);

    /// The table's rows by id, in the file's order. Throws when the file isn't a list of rows with one id each.
    static List<KeyValuePair<string, object?>> Rows(string rel, byte[] plain, string whose, out ushort version)
    {
        if (BymlDoc.Parse(plain, out version) is not List<object?> list) throw new InvalidDataException($"{whose} copy of {rel} is not a list of rows");
        var rows = new List<KeyValuePair<string, object?>>(list.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var r in list)
        {
            if (RsdbTable.IdOf(r) is not { } id) throw new InvalidDataException($"{whose} copy of {rel} has a row without {RsdbTable.IdKey}");
            if (!seen.Add(id)) throw new InvalidDataException($"{whose} copy of {rel} has the row {id} twice");
            rows.Add(new(id, r));
        }
        return rows;
    }

    /// Merges the mods' copies (<paramref name="modPlain"/>, load order, the highest first) with the game's table.
    /// All inputs are the BYML bytes, not compressed.
    public static RsdbMerged Merge(string rel, byte[] gamePlain, IReadOnlyList<byte[]> modPlain, IReadOnlyList<string> modNames)
    {
        var game = Rows(rel, gamePlain, "the game's", out ushort version);
        var gameSig = game.ToDictionary(r => r.Key, r => BymlDoc.Signature(r.Value), StringComparer.Ordinal);
        bool sorted = true;
        for (int i = 1; i < game.Count && sorted; i++) sorted = string.CompareOrdinal(game[i - 1].Key, game[i].Key) < 0;

        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (id, row) in game) result[id] = row;
        // who last changed each row, and to what (null: taken out)
        var touched = new Dictionary<string, (string Mod, string? Sig)>(StringComparer.Ordinal);
        var losses = new List<PlanLoss>();
        var changes = new RsdbChanges[modPlain.Count];
        var added = new List<string>();   // rows no game table has, in the order they came in

        for (int i = modPlain.Count - 1; i >= 0; i--)
        {
            var rows = Rows(rel, modPlain[i], modNames[i] + "'s", out _);
            var mine = new HashSet<string>(StringComparer.Ordinal);
            List<string> add = [], change = [], remove = [];
            foreach (var (id, row) in rows)
            {
                mine.Add(id);
                string sig = BymlDoc.Signature(row);
                bool inGame = gameSig.TryGetValue(id, out var g);
                if (inGame && g == sig) continue;   // the game's row, as it is
                (inGame ? change : add).Add(id);
                Touch(id, modNames[i], sig);
                if (!result.ContainsKey(id) && !inGame && !added.Contains(id)) added.Add(id);
                result[id] = row;
            }
            foreach (var (id, _) in game)
                if (!mine.Contains(id)) { remove.Add(id); Touch(id, modNames[i], null); result.Remove(id); }
            changes[i] = new RsdbChanges(modNames[i], add, change, remove);
        }

        List<object?> outRows;
        if (sorted) outRows = result.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => r.Value).ToList();
        else
        {
            // a table the game doesn't keep in id order: the game's order, the new rows after it (by id)
            outRows = game.Where(r => result.ContainsKey(r.Key)).Select(r => result[r.Key]).ToList();
            outRows.AddRange(added.Where(result.ContainsKey).Order(StringComparer.Ordinal).Select(id => result[id]));
        }
        return new RsdbMerged(BymlDoc.Write(outRows, version), outRows.Count, changes, losses);

        void Touch(string id, string mod, string? sig)
        {
            // applied lowest first, so the latest to touch a row is the one whose row is used
            if (touched.TryGetValue(id, out var prev) && prev.Mod != mod && prev.Sig != sig)
            {
                for (int k = 0; k < losses.Count; k++)
                    if (losses[k].What == id) losses[k] = losses[k] with { To = mod };
                losses.Add(new PlanLoss(prev.Mod, id, mod));
            }
            touched[id] = (mod, sig);
        }
    }
}
