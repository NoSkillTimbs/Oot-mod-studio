using System.Globalization;
using System.Numerics;
using System.Text.Json;
using OotModStudio.Catalog;
using OotModStudio.Mods;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Swap;

/// Where the equipment's attach bones sit on a swapped character, kept in the mod so making the swap again keeps them.
/// The equipment's own offsets (its WeaponParam/ShieldParam Sheath and Draw offsets) are shared with Link, so a shield
/// that floats above a taller character's head is fixed by moving the attach bone (Pod_A) in her model instead.
///
/// Each attach point of a swap has a state (FIT-C1, review 3 card 6): never set (the swap's own placement, Link's;
/// the swap's equipment fit may fill it), auto-fitted, set by hand, or reset by the user to Link's placement. Only a
/// point never set is ever fitted by a swap: a re-swap keeps what was fitted, set or reset (<see cref="Kept"/>).
///
/// Stored in &lt;mod&gt;/.equipment-offsets.json (beside .imports.json; outside romfs, so it is never installed):
/// <c>{ "format": 2, "swaps": { swap: { bone: { "state": "auto|hand|reset", "offset": [x, y, z], "rotation": [x, y, z] } } } }</c>, metres
/// in the character's model space (X left/right, Y up/down, Z front/back). "rotation" (1.5.4, optional: a point
/// without it isn't turned, as every older file reads) is degrees about the model's X, Y and Z axes, turned in that
/// order about the attach bone's own place; it is written only for a turned point. The swap is its new model's name
/// (Player_Malon_Child): one per player and source character, so another character swapped onto the same player in
/// the same mod starts from where its own swap places the equipment, not from the last one's moves.
/// The 1.5.2 file (<c>swap -> bone -> [x, y, z]</c>, only set-by-hand moves) is read as set by hand; the first save in
/// the new format keeps a copy of it as .equipment-offsets.v1.json.
public static class EquipmentOffsets
{
    public const string FileName = ".equipment-offsets.json";
    public const string OldCopyName = ".equipment-offsets.v1.json";

    public static string PathFor(string modRoot) => Path.Combine(modRoot, FileName);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// What set an attach point's position.
    public enum State
    {
        /// Never set: where the swap puts it (Link's placement); the swap's equipment fit may move it.
        Default,
        /// Moved by the equipment fit (a swap's, or Auto-fit); its offset may be zero (the fit left it where it was).
        AutoFitted,
        /// Moved by hand (Save on the Position section, or the command line).
        HandSet,
        /// Put back to Link's placement by the user (Reset and Save, or Undo of a fit): never fitted again by a swap.
        Reset,
    }

    /// An attach point's position and turn and what set it. The offset and turn are zero for <see cref="State.Reset"/>
    /// and <see cref="State.Default"/>. <see cref="Turn"/>: degrees about the model's X, Y and Z axes (BFRES Euler XYZ
    /// order: X first, then Y, then Z), about the attach bone's own place (1.5.4; a point without one has none).
    public readonly record struct Point(State State, Vector3 Offset, Vector3 Turn = default)
    {
        public static Point Auto(Vector3 d, Vector3 turn = default) => new(State.AutoFitted, d, IsZeroTurn(turn) ? Vector3.Zero : turn);
        /// Set by hand to <paramref name="d"/> and <paramref name="turn"/>: neither is Link's placement, so a reset.
        public static Point Hand(Vector3 d, Vector3 turn = default) => IsZero(d) && IsZeroTurn(turn) ? Cleared : new(State.HandSet, d, IsZeroTurn(turn) ? Vector3.Zero : turn);
        public static readonly Point Cleared = new(State.Reset, Vector3.Zero);
        /// The attach bone is moved or turned in the model.
        public bool Moves => (State is State.AutoFitted or State.HandSet) && (!IsZero(Offset) || !IsZeroTurn(Turn));
    }

    static string Word(State s) => s switch { State.AutoFitted => "auto", State.HandSet => "hand", State.Reset => "reset", _ => "default" };

    static State? FromWord(string? w) => w switch { "auto" => State.AutoFitted, "hand" => State.HandSet, "reset" => State.Reset, _ => null };

    // ------------------------------------------------------------------ reading

    /// What the mod's offsets file holds: every swap's attach points with their states, and whether it is still a
    /// 1.5.2 file (<see cref="OldCopyName"/>).
    public sealed record Stored(Dictionary<string, Dictionary<string, Point>> Swaps, bool OldFormat)
    {
        /// The equipment sizes per swap (GearSize): top-level "sizes" { swap: { "pieces": { actor: size }, "mode"? } }.
        public Dictionary<string, SizeSet> Sizes { get; init; } = new(StringComparer.Ordinal);
    }

    /// Reads the mod's offsets file through <see cref="LibraryFile"/> (EQ-N1): Found (its swaps), Missing (no swap
    /// has anything set) or Unreadable (locked, or not JSON: what it holds is not known, a copy of a broken file is
    /// kept as .equipment-offsets.json.unreadable, and <see cref="SavePoints(LibraryRead{Stored}, string, IReadOnlyDictionary{string, Point})"/>
    /// refuses). Pass the result to that SavePoints to save what was read. A null or blank mod reads as Missing.
    public static LibraryRead<Stored> Read(string? modRoot) =>
        LibraryFile.Read(string.IsNullOrWhiteSpace(modRoot) ? null : PathFor(modRoot), Parse, s => s.Swaps.Count == 0 && s.Sizes.Count == 0);

    /// Why the mod's offsets file couldn't be read, as a sentence for the user (<see cref="LibraryRead.Problem"/>);
    /// null when it read, or there is none.
    public static string? ReadProblem(string? modRoot) => Read(modRoot).Problem;

    /// Every swap's attach points in the mod, with their states: false, with why, when the file is there but
    /// couldn't be read (then <paramref name="all"/> is empty and means "not known", not "nothing set").
    public static bool TryLoadAllPoints(string? modRoot, out Dictionary<string, Dictionary<string, Point>> all, out string? problem)
    {
        var read = Read(modRoot);
        all = Swaps(read);
        problem = read.Problem;
        return !read.Unreadable;
    }

    /// Every swap's attach points in the mod, with their states (none when the file is missing or unreadable:
    /// to tell those apart use <see cref="TryLoadAllPoints"/> or <see cref="Read"/>).
    public static Dictionary<string, Dictionary<string, Point>> LoadAllPoints(string? modRoot) => Swaps(Read(modRoot));

    static Dictionary<string, Dictionary<string, Point>> Swaps(LibraryRead<Stored> read) =>
        read.Found && read.Value is { } stored ? stored.Swaps : new Dictionary<string, Dictionary<string, Point>>(StringComparer.Ordinal);

    /// The file's text as swaps. Text that isn't JSON, or whose root isn't an object, throws (JsonException,
    /// InvalidDataException): the file is unreadable. Inside a JSON object, an entry that makes no sense (an unknown
    /// state, a move without its offset) is left out, as before.
    static Stored Parse(string text)
    {
        bool oldFormat = false;
        var res = new Dictionary<string, Dictionary<string, Point>>(StringComparer.Ordinal);
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("it isn't a JSON object");
            if (doc.RootElement.TryGetProperty("format", out _))
            {
                if (!doc.RootElement.TryGetProperty("swaps", out var swaps) || swaps.ValueKind != JsonValueKind.Object) throw new InvalidDataException("it has a format but no swaps");
                foreach (var swap in swaps.EnumerateObject())
                {
                    if (swap.Value.ValueKind != JsonValueKind.Object) continue;
                    var d = new Dictionary<string, Point>(StringComparer.Ordinal);
                    foreach (var bone in swap.Value.EnumerateObject())
                    {
                        if (bone.Value.ValueKind != JsonValueKind.Object) continue;
                        var state = bone.Value.TryGetProperty("state", out var st) && st.ValueKind == JsonValueKind.String ? FromWord(st.GetString()) : null;
                        if (state == null) continue;
                        var off = Vector3.Zero;
                        if (bone.Value.TryGetProperty("offset", out var o) && Vec(o) is { } v) off = v;
                        else if (state is State.AutoFitted or State.HandSet) continue;   // a move without its offset: not kept
                        // 1.5.4: the turn (degrees); a file without one has none
                        var turn = bone.Value.TryGetProperty("rotation", out var r) && Vec(r) is { } rv ? rv : Vector3.Zero;
                        d[bone.Name] = state == State.Reset ? Point.Cleared : new Point(state.Value, off, IsZeroTurn(turn) ? Vector3.Zero : turn);
                    }
                    if (d.Count > 0) res[swap.Name] = d;
                }
                return new Stored(res, false) { Sizes = ParseSizes(doc.RootElement) };
            }
            // 1.5.2: swap -> bone -> [x, y, z], every move set by hand (the fit came with 1.5.3)
            oldFormat = true;
            foreach (var swap in doc.RootElement.EnumerateObject())
            {
                if (swap.Value.ValueKind != JsonValueKind.Object) continue;
                var d = new Dictionary<string, Point>(StringComparer.Ordinal);
                foreach (var bone in swap.Value.EnumerateObject())
                    if (Vec(bone.Value) is { } v && !IsZero(v)) d[bone.Name] = new Point(State.HandSet, v);
                if (d.Count > 0) res[swap.Name] = d;
            }
        }
        return new Stored(res, oldFormat);
    }

    static Vector3? Vec(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() != 3) return null;
        var f = new float[3];
        int i = 0;
        foreach (var x in e.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Number || !x.TryGetSingle(out var n) || !float.IsFinite(n)) return null;
            f[i++] = n;
        }
        return new Vector3(f[0], f[1], f[2]);
    }

    /// The attach points of one swap in the mod that have a state (a point not in it was never set).
    public static Dictionary<string, Point> Points(string? modRoot, string swap) =>
        LoadAllPoints(modRoot).GetValueOrDefault(swap) ?? new Dictionary<string, Point>(StringComparer.Ordinal);

    /// The moves of a set of points: the attach bones the model moves (auto-fitted and set by hand, not zero).
    public static Dictionary<string, Vector3> Moves(IReadOnlyDictionary<string, Point> points) =>
        points.Where(kv => kv.Value.Moves).ToDictionary(kv => kv.Key, kv => kv.Value.Offset, StringComparer.Ordinal);

    /// The turns of a set of points (degrees, see <see cref="Point.Turn"/>): the attach bones the model turns.
    public static Dictionary<string, Vector3> Turns(IReadOnlyDictionary<string, Point> points) =>
        points.Where(kv => kv.Value.Moves && !IsZeroTurn(kv.Value.Turn)).ToDictionary(kv => kv.Key, kv => kv.Value.Turn, StringComparer.Ordinal);

    /// The swap's moves in the mod (empty when it has none): what its model has the attach bones moved by.
    public static Dictionary<string, Vector3> Load(string? modRoot, string swap) => Moves(Points(modRoot, swap));

    // ------------------------------------------------------------------ writing

    /// Replaces the swap's attach points in the mod. A point left out (or <see cref="State.Default"/>) is never set
    /// again; a swap with none left is taken out, and the file when no swap is left. The first save over a 1.5.2
    /// file keeps a copy of it (<see cref="OldCopyName"/>).
    /// Refused (EQ-N1) when the mod's file is there but can't be read (locked by a sync tool, or not JSON): the
    /// other swaps' states in it aren't known, so writing would drop them. Throws <see cref="LibraryFileUnreadableException"/>
    /// (an IOException with a plain sentence: "Couldn't read .equipment-offsets.json (…) … try again"), and
    /// nothing is written. <see cref="TrySavePoints"/> is the same without the throw.
    public static void SavePoints(string modRoot, string swap, IReadOnlyDictionary<string, Point> points) =>
        SavePoints(Read(modRoot), swap, points);

    /// <see cref="SavePoints(string, string, IReadOnlyDictionary{string, Point})"/> without the throw: false, and
    /// why in a plain sentence, when the file couldn't be read (the save was refused) or couldn't be written.
    public static bool TrySavePoints(string modRoot, string swap, IReadOnlyDictionary<string, Point> points, out string? problem)
    {
        try { SavePoints(modRoot, swap, points); problem = null; return true; }
        catch (LibraryFileUnreadableException e) { problem = e.Message; return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { problem = $"Couldn't save {FileName} ({e.Message}); try again."; return false; }
    }

    /// Replaces the swap's attach points in the file <paramref name="read"/> was read from (<see cref="Read"/>),
    /// keeping every other swap as that read found it. Refused when the read was Unreadable (see above).
    public static void SavePoints(LibraryRead<Stored> read, string swap, IReadOnlyDictionary<string, Point> points)
    {
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        string file = read.Path;
        if (string.IsNullOrWhiteSpace(file)) throw new InvalidOperationException("Pick a working mod first: the equipment's positions are kept in it.");
        string modRoot = Path.GetDirectoryName(file)!;
        // a copy to change: the read's own value stays as the file was
        var all = Swaps(read).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        bool old = read.Found && read.Value!.OldFormat;
        var mine = points.Where(kv => kv.Value.State != State.Default)
                         .ToDictionary(kv => kv.Key, kv => kv.Value.State == State.Reset ? Point.Cleared : kv.Value, StringComparer.Ordinal);
        if (mine.Count > 0) all[swap] = mine; else all.Remove(swap);
        if (old && File.Exists(file))
        {
            string copy = Path.Combine(modRoot, OldCopyName);
            LibraryFile.KeepCopyOnce(file, copy);   // shared read, atomic write (was a raw File.Copy)
        }
        Write(read, all, read.Found && read.Value is { } st ? st.Sizes : new Dictionary<string, SizeSet>(StringComparer.Ordinal));
    }

    /// Writes the whole file: the swaps' points and (only when there are any) the sizes; deleted when neither is left.
    /// A file without sizes is written exactly as before sizes existed.
    static void Write(LibraryRead<Stored> read, Dictionary<string, Dictionary<string, Point>> all, Dictionary<string, SizeSet> sizes)
    {
        sizes = sizes.Where(kv => !kv.Value.Empty).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        if (all.Count == 0 && sizes.Count == 0) { LibraryFile.Delete(read); return; }
        var swaps = new SortedDictionary<string, SortedDictionary<string, Dictionary<string, object>>>(StringComparer.Ordinal);
        foreach (var (s, bones) in all)
        {
            var b = new SortedDictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            foreach (var (bone, p) in bones)
            {
                var o = new Dictionary<string, object> { ["state"] = Word(p.State) };
                if (p.State != State.Reset) o["offset"] = new[] { Round(p.Offset.X), Round(p.Offset.Y), Round(p.Offset.Z) };
                // only a turned point has one: a file without turns is written as before (format 2 either way)
                if (p.State != State.Reset && !IsZeroTurn(p.Turn)) o["rotation"] = new[] { RoundDeg(p.Turn.X), RoundDeg(p.Turn.Y), RoundDeg(p.Turn.Z) };
                b[bone] = o;
            }
            swaps[s] = b;
        }
        // written beside it and moved over it (LibraryFile): a crash never leaves half a file
        var root = new Dictionary<string, object> { ["format"] = 2, ["swaps"] = swaps };
        if (sizes.Count > 0)
        {
            var sz = new SortedDictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            foreach (var (s, set) in sizes)
            {
                var o = new Dictionary<string, object> { ["pieces"] = new SortedDictionary<string, float>(set.Pieces, StringComparer.Ordinal) };
                if (set.Mode == GearSize.Mode.Replace) o["mode"] = "replace";
                if (set.Auto.Count > 0) o["auto"] = new SortedDictionary<string, float>(set.Auto.ToDictionary(), StringComparer.Ordinal);
                if (set.Back is { } at) { o["back"] = new[] { at.Offset.X, at.Offset.Y, at.Offset.Z }; o["backTurn"] = new[] { at.Turn.X, at.Turn.Y, at.Turn.Z }; }
                sz[s] = o;
            }
            root["sizes"] = sz;
        }
        LibraryFile.Save(read, JsonSerializer.Serialize(root, Json));
    }

    /// Keeps moves given as a whole set (the command line, a test): see <see cref="HandSet"/>.
    public static void Save(string modRoot, string swap, IReadOnlyDictionary<string, Vector3> offsets) =>
        SavePoints(modRoot, swap, HandSet(Points(modRoot, swap), offsets));

    /// The points after moves given as a whole set (<see cref="Apply(Studio, ModTarget, string, IReadOnlyDictionary{string, Vector3})"/>,
    /// the command line): a given move that is the same as the point's keeps its state (an auto-fit stays one), any
    /// other move is set by hand, and a point the swap had that is now left out or zero is reset.
    /// <paramref name="turns"/>: the turns given with the moves (degrees); null: the turns the points had are kept.
    public static Dictionary<string, Point> HandSet(IReadOnlyDictionary<string, Point> had, IReadOnlyDictionary<string, Vector3> offsets, IReadOnlyDictionary<string, Vector3>? turns = null)
    {
        var res = new Dictionary<string, Point>(StringComparer.Ordinal);
        foreach (var bone in had.Keys.Concat(offsets.Keys).Concat(turns?.Keys ?? []).Distinct(StringComparer.Ordinal))
        {
            var d = offsets.GetValueOrDefault(bone);
            bool kept = had.TryGetValue(bone, out var was) && was.State != State.Default;
            var r = turns != null ? turns.GetValueOrDefault(bone) : kept ? was.Turn : Vector3.Zero;
            if (kept && Vector3.Distance(was.Offset, d) < 0.0001f && SameTurn(was.Turn, r)) res[bone] = was.State == State.Reset ? Point.Cleared : was;
            else if (!IsZero(d) || !IsZeroTurn(r)) res[bone] = Point.Hand(d, r);
            else if (kept) res[bone] = Point.Cleared;
        }
        return res;
    }

    /// What a swap made again keeps and what it fits: the points the mod has for the swap stay as they are (fitted,
    /// set by hand or reset), and only the attach points never set are filled by the fit's moves (FIT-C1).
    /// <paramref name="fitted"/>: the attach points the fit looked at, each with its move (zero: left where it was).
    /// <paramref name="fittedTurns"/>: the turns the fit gave (the mask's face point), by attach point.
    public static Dictionary<string, Point> Kept(IReadOnlyDictionary<string, Point> had, IReadOnlyDictionary<string, Vector3>? fitted, IReadOnlyDictionary<string, Vector3>? fittedTurns = null)
    {
        var res = had.Where(kv => kv.Value.State != State.Default).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var (bone, d) in fitted ?? new Dictionary<string, Vector3>())
            if (!res.ContainsKey(bone)) res[bone] = Point.Auto(IsZero(d) ? Vector3.Zero : d, fittedTurns?.GetValueOrDefault(bone) ?? Vector3.Zero);
        return res;
    }

    /// The points to go back to on Undo: the ones before, with each point the undone change set that was never set
    /// before reset instead (the user went back to Link's placement on purpose, so a re-swap doesn't fit it again).
    public static Dictionary<string, Point> UndoTo(IReadOnlyDictionary<string, Point> before, IReadOnlyDictionary<string, Point> undone)
    {
        var res = before.Where(kv => kv.Value.State != State.Default).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        foreach (var (bone, p) in undone)
            if (!res.ContainsKey(bone) && p.State != State.Default) res[bone] = Point.Cleared;
        return res;
    }

    /// A state in plain words, for the Position section.
    public static string Words(State s) => s switch
    {
        State.AutoFitted => "Auto-fitted",
        State.HandSet => "Set by hand",
        State.Reset => "Reset to Link's place",
        _ => "Where the swap puts it",
    };

    /// Below a tenth of a millimetre: no move.
    public static bool IsZero(Vector3 v) => v.LengthSquared() < 1e-8f;

    /// The attach points whose turn holds in game. The game puts each of Link's clip rotations on the player's bone of
    /// that name as its local rotation, which would put Link's turn back over a turn written into the model. Link's
    /// clips never turn Pod_B and turn Head_2 only while a mask goes on or off (at most 20°; on a swapped character
    /// Head_2 carries only the mask, her face hangs from Head), so a player swap leaves their tracks out of its
    /// animation sets (ModelSwap) and the model's turn holds. Pod_A and the hands are turned by the clips themselves
    /// (the weapons flip on ladders, the back swings in attacks): their turn shows in the preview, and in game only
    /// their move holds.
    public static readonly IReadOnlySet<string> TurnHeld = new HashSet<string>(["Head_2", "Pod_B", OcarinaHold.Point], StringComparer.Ordinal);

    /// Below a hundredth of a degree on every axis: no turn.
    public static bool IsZeroTurn(Vector3 degrees) => MathF.Abs(degrees.X) < 0.01f && MathF.Abs(degrees.Y) < 0.01f && MathF.Abs(degrees.Z) < 0.01f;

    /// The same turn (to a hundredth of a degree).
    public static bool SameTurn(Vector3 a, Vector3 b) => IsZeroTurn(a - b);

    /// The model-space turn of <see cref="Point.Turn"/> (degrees, X then Y then Z, as BFRES Euler XYZ), as a matrix
    /// for row vectors (v * M).
    public static Matrix4x4 TurnMatrix(Vector3 degrees)
    {
        const float k = MathF.PI / 180;
        return Matrix4x4.CreateRotationX(degrees.X * k) * Matrix4x4.CreateRotationY(degrees.Y * k) * Matrix4x4.CreateRotationZ(degrees.Z * k);
    }

    /// The attach bone's rest world after a move <paramref name="d"/> and a turn <paramref name="degrees"/> in model
    /// space: turned about its own place, then moved. <paramref name="world"/>: its rest world before them.
    public static Matrix4x4 Placed(Matrix4x4 world, Vector3 d, Vector3 degrees)
    {
        if (IsZeroTurn(degrees)) return world * Matrix4x4.CreateTranslation(d);
        var p = world.Translation;
        return world * Matrix4x4.CreateTranslation(-p) * TurnMatrix(degrees) * Matrix4x4.CreateTranslation(p + d);
    }

    /// The rest world before <see cref="Placed"/>.
    public static Matrix4x4 Unplaced(Matrix4x4 world, Vector3 d, Vector3 degrees)
    {
        var p = world.Translation;
        return world * Matrix4x4.CreateTranslation(-p) * Matrix4x4.Transpose(TurnMatrix(degrees)) * Matrix4x4.CreateTranslation(p - d);
    }

    /// "turned x +10, y 0, z −5°".
    public static string Deg(Vector3 v)
    {
        static string C(float d) => d.ToString("+0.#;−0.#;0", CultureInfo.InvariantCulture);
        return $"x {C(v.X)}, y {C(v.Y)}, z {C(v.Z)}°";
    }

    static float Round(float metres) => MathF.Round(metres, 5);

    static float RoundDeg(float degrees) => MathF.Round(degrees, 3);

    /// "Back (Pod_A)", "Left hand (Weapon_L)": an attach bone in plain words, its name after it.
    public static string PlainName(string bone) => bone == OcarinaHold.Point ? "Ocarina, while playing" : (bone switch
    {
        "Pod_A" => "Back",
        "Pod_B" => "Lower back",
        "Weapon_L" => "Left hand",
        "Weapon_R" => "Right hand",
        "Head" => "Head",
        "Head_2" => "Face, masks",
        _ => null,
    }) is { } plain ? $"{plain} ({bone})" : bone;

    /// "on her back", "in her left hand": where an attach bone is, for a sentence about <paramref name="who"/>.
    public static string Where(string bone, string who) => bone switch
    {
        "Pod_A" => $"on {who} back",
        "Pod_B" => $"on {who} lower back",
        "Weapon_L" => $"in {who} left hand",
        "Weapon_R" => $"in {who} right hand",
        "Head_2" => $"on {who} face",
        OcarinaHold.Point => $"at {who} mouth",
        _ => $"on {who} {bone}",
    };

    /// "x −1.5, y +4, z 0 cm": a move in the model's own axes.
    public static string Cm(Vector3 v)
    {
        static string C(float m) => (m * 100).ToString("+0.#;−0.#;0", CultureInfo.InvariantCulture);
        return $"x {C(v.X)}, y {C(v.Y)}, z {C(v.Z)} cm";
    }

    /// The player swap the mod holds for <paramref name="player"/>, read from its pack's ModelInfo (no planning):
    /// the player shows Player_&lt;Name&gt;_&lt;Kind&gt; in another character's model project, or a model imported onto him
    /// (<see cref="SwappedPlayer.Imported"/>). Null: neither (<see cref="SwapFacts.Body"/>).
    public static SwappedPlayer? FindPlayerSwap(Studio studio, string modRoot, string player) => SwapFacts.Body(studio, modRoot, player);

    /// The game character a player swap in a mod was made from (the plain actor showing a model of its project).
    public static string? SourceOf(Studio studio, SwappedPlayer swap) => SwapFacts.SourceOf(studio, swap);

    /// The equipment fit (<see cref="EquipmentFit"/>) for the mod's swap onto <paramref name="player"/>, whatever
    /// offsets the mod keeps: the swap's model made again as built without any, the equipment hung on it in Link's
    /// poses. Nothing is written (<see cref="Apply(Studio, ModTarget, string, IReadOnlyDictionary{string, Point})"/>
    /// writes <see cref="FitPoints"/>). A move of an attach bone with skinned vertices is left out with a note, as the
    /// swap's own fit does (moving it would move the mesh, and the model would leave it out anyway: FIT-B2).
    public static EquipmentFit.Result AutoFit(Studio studio, ModTarget target, string player, CancellationToken cancel = default)
    {
        var swap = FindPlayerSwap(studio, target.Root, player) ?? throw new InvalidOperationException($"“{target.Name}” has no swap onto {player}.");
        if (swap.Imported) return ImportEquipment.AutoFit(studio, target, swap, cancel);
        var source = SourceOf(studio, swap) ?? throw new InvalidOperationException($"No game character uses the {swap.ModelProject} model project, so the swap in “{target.Name}” can't be made again.");
        var plan = SwapFrames.PlanAsBuilt(studio, player, source, target.Root,
            new SwapOptions { Cutscenes = false, FitEquipment = false, AttachOffsets = new Dictionary<string, Vector3>(StringComparer.Ordinal) });
        var model = Preview.PreviewModelLoader.Load(ModelSwap.NewModel(studio, plan, out _));
        var gear = EquipmentFit.Load(player, p => ModdedRomfs.Read(studio, p, target.Root)?.Plain, p => ModdedRomfs.ReadGame(studio, p)?.Plain)
                   ?? throw new InvalidOperationException("The game's equipment or Link's model isn't in the game dump.");
        var fit = EquipmentFit.Fit(model, gear, plan.AnimSets.SelectMany(s => s.DroppedTracks).ToHashSet(StringComparer.Ordinal), cancel: cancel);
        foreach (var bone in fit.Offsets.Keys.Concat(fit.Turns.Keys).Distinct().Where(b => EquipmentFit.Skinned(model, b)).ToList())
        {
            fit.Offsets.Remove(bone); fit.Turns.Remove(bone);
            fit.Notes.Add($"equipment fit: {PlainName(bone)} left as it is: it has skinned vertices, so moving it would move the mesh");
        }
        return fit;
    }

    /// The fit's result as attach points: every point it looked at, auto-fitted (zero when it left it in place).
    public static Dictionary<string, Point> FitPoints(EquipmentFit.Result fit) =>
        fit.Looked.ToDictionary(b => b, b => Point.Auto(fit.Offsets.GetValueOrDefault(b), fit.Turns.GetValueOrDefault(b)), StringComparer.Ordinal);

    /// Moves the attach bones of the mod's swap onto <paramref name="player"/> as <paramref name="points"/> say (all of
    /// them: a point left out goes back to where the swap places it, and is never set) and writes only the model files
    /// (<see cref="ModelSwap.WriteModel"/>); the points, with their states, are kept in the mod. The swap is planned the
    /// way the mod has it (<see cref="SwapFrames.PlanAsBuilt"/>): a mod made without the bone axis turns gets its model
    /// without them, so the model still agrees with the pack's helper bone settings and the cloth this doesn't rewrite.
    /// What that check found is in the result's notes and warnings ("bone axes: …").
    public static SwapResult Apply(Studio studio, ModTarget target, string player, IReadOnlyDictionary<string, Point> points) => Apply(studio, target, player, points, null);

    /// <param name="policy">the operation's fit policy (<see cref="PlayerFinish"/>; null: the app's settings)</param>
    public static SwapResult Apply(Studio studio, ModTarget target, string player, IReadOnlyDictionary<string, Point> points, FitPolicy? policy)
    {
        // before the model is written: with the offsets file unreadable the points couldn't be kept afterwards (EQ-N1)
        if (Read(target.Root) is { Unreadable: true } unreadable) throw new LibraryFileUnreadableException(unreadable);
        var swap = FindPlayerSwap(studio, target.Root, player) ?? throw new InvalidOperationException($"“{target.Name}” has no swap onto {player}.");
        if (swap.Imported) return ImportEquipment.Apply(studio, target, swap, points);
        var source = SourceOf(studio, swap) ?? throw new InvalidOperationException($"No game character uses the {swap.ModelProject} model project, so the swap in “{target.Name}” can't be made again.");
        var plan = SwapFrames.PlanAsBuilt(studio, player, source, target.Root,
            new SwapOptions { Cutscenes = false, AttachOffsets = Moves(points), AttachTurns = Turns(points), Fit = policy ?? FitPolicy.From(studio.Config) });
        var res = ModelSwap.WriteModel(studio, plan, target);
        // a mod swapped before 1.5.4 still has Link's Head_2 / Pod_B tracks in its animation sets, which would put his
        // turn back over a turned point in game: those sets are written again (only when such a point is turned)
        var held = Turns(points).Keys.Where(TurnHeld.Contains).ToList();
        if (held.Count > 0 && plan.AnimSets.FirstOrDefault() is { } set && ModdedRomfs.Read(studio, set.Archive, target.Root)?.Plain is { } have && Binds(have, held))
        {
            var sets = ModelSwap.WriteAnimSets(studio, plan, target);
            res.Written.AddRange(sets.Written);
            res.Notes.Add($"animation sets written again with Link's {string.Join(", ", held)} tracks left out, so the turn holds in game ({sets.Written.Count} archives)");
        }
        // the ocarina's place is in the clips it is played in: the sets, and the scenes it is played in for someone
        var was = Points(target.Root, plan.Fmdb).GetValueOrDefault(OcarinaHold.Point); var now = points.GetValueOrDefault(OcarinaHold.Point);
        if (!IsZero(now.Offset - was.Offset) || !SameTurn(now.Turn, was.Turn))
        {
            res.Written.AddRange(ModelSwap.WriteAnimSets(studio, plan, target).Written);
            foreach (var path in studio.Vanilla?.Paths.Where(p => p.StartsWith("Model/", StringComparison.Ordinal) && p.Contains("BlewOcarina", StringComparison.Ordinal) && p.EndsWith($"_{player}.anim.bfres.zs", StringComparison.Ordinal)).ToList() ?? [])
                if (ModdedRomfs.Read(studio, path, target.Root) is { FromMod: true, Plain: var scene })
                    res.Written.Add(ModWrites.Write(studio, target, path, OcarinaHold.Nudge(scene, player, now, p => ModdedRomfs.ReadGame(studio, p)?.Plain, was)));
        }
        SavePoints(target.Root, plan.Fmdb, points);   // the states as given (WriteModel kept the moves as set by hand)
        res.Notes.InsertRange(0, plan.Notes.Where(SwapFrames.IsAxesMessage));
        res.Warnings.InsertRange(0, plan.Warnings.Where(SwapFrames.IsAxesMessage));
        // a move the model leaves out (the bone is missing or skinned) is a warning, not a note: it didn't happen (FIT-B2)
        res.Warnings.AddRange(plan.Notes.Where(n => n.StartsWith("equipment offset for", StringComparison.Ordinal)));
        // a turn the game's animations put back (a point not in TurnHeld): said, so the toast's Details has it
        res.Warnings.AddRange(plan.Warnings.Where(w => w.StartsWith("equipment: ", StringComparison.Ordinal)));
        return res;
    }

    // ------------------------------------------------------------------ sizes (GearSize)

    /// The sizes of one swap's pieces (actor -> size, 100 % left out) and how they reach the game.
    public sealed record SizeSet(Dictionary<string, float> Pieces, GearSize.Mode Mode)
    {
        public static SizeSet None => new(new Dictionary<string, float>(StringComparer.Ordinal), GearSize.Mode.Repoint);
        /// The sizes an import's build gave (100 % too, where it gave the others one): a piece kept at another size was set by the
        /// user, and a rebuild leaves it. Empty when a save doesn't know them: the kept ones stay.
        public IReadOnlyDictionary<string, float> Auto { get; init; } = new Dictionary<string, float>();
        /// Where that build put the back's attach point (from Link's placement): Auto-fit starts from there again.
        public Point? Back { get; init; }
        internal bool Empty => Pieces.Count == 0 && Auto.Count == 0 && Back == null;

        /// The sizes for a build that would give <paramref name="auto"/>: the user's own where they set one.
        internal Dictionary<string, float> Over(IReadOnlyDictionary<string, float> auto) => auto.ToDictionary(a => a.Key, a =>
        {
            float kept = Pieces.GetValueOrDefault(a.Key, 1f);
            return Auto.TryGetValue(a.Key, out var was) ? MathF.Abs(was - kept) < 0.005f ? a.Value : kept : Pieces.ContainsKey(a.Key) ? kept : a.Value;
        }, StringComparer.Ordinal);
    }

    static Dictionary<string, SizeSet> ParseSizes(JsonElement root)
    {
        var res = new Dictionary<string, SizeSet>(StringComparer.Ordinal);
        if (!root.TryGetProperty("sizes", out var sizes) || sizes.ValueKind != JsonValueKind.Object) return res;
        foreach (var swap in sizes.EnumerateObject())
        {
            if (swap.Value.ValueKind != JsonValueKind.Object || !swap.Value.TryGetProperty("pieces", out var pieces) || pieces.ValueKind != JsonValueKind.Object) continue;
            var d = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var p in pieces.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetSingle(out var s) && float.IsFinite(s) && !GearSize.IsOne(GearSize.Clamp(s))) d[p.Name] = GearSize.Clamp(s);
            var mode = swap.Value.TryGetProperty("mode", out var m) && m.ValueKind == JsonValueKind.String && m.GetString() == "replace" ? GearSize.Mode.Replace : GearSize.Mode.Repoint;
            var auto = new Dictionary<string, float>(StringComparer.Ordinal);
            if (swap.Value.TryGetProperty("auto", out var given) && given.ValueKind == JsonValueKind.Object)
                foreach (var p in given.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetSingle(out var s) && float.IsFinite(s)) auto[p.Name] = GearSize.Clamp(s);
            Vector3? Three(string key) => swap.Value.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array && a.GetArrayLength() == 3 && a.EnumerateArray().All(x => x.ValueKind == JsonValueKind.Number) ? new(a[0].GetSingle(), a[1].GetSingle(), a[2].GetSingle()) : null;
            var set = new SizeSet(d, mode) { Auto = auto, Back = Three("back") is { } at ? Point.Auto(at, Three("backTurn") ?? Vector3.Zero) : null };
            if (!set.Empty) res[swap.Name] = set;
        }
        return res;
    }

    /// The sizes the mod keeps for <paramref name="swap"/> (none when the file is missing or unreadable).
    public static SizeSet LoadSizes(string? modRoot, string swap) =>
        Read(modRoot) is { Found: true, Value: { } st } && st.Sizes.GetValueOrDefault(swap) is { } s ? s : SizeSet.None;

    /// Replaces the sizes of <paramref name="swap"/> in the mod (each kept inside 50-200 %, 100 % left out), keeping
    /// every position and every other swap's sizes. Refused, like a position save, when the file can't be read.
    public static void SaveSizes(string modRoot, string swap, SizeSet sizes)
    {
        var read = Read(modRoot);
        if (read.Unreadable) throw new LibraryFileUnreadableException(read);
        var all = Swaps(read).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var kept = read.Found && read.Value is { } st ? new Dictionary<string, SizeSet>(st.Sizes, StringComparer.Ordinal) : new Dictionary<string, SizeSet>(StringComparer.Ordinal);
        var pieces = sizes.Pieces.Select(kv => (kv.Key, S: GearSize.Clamp(kv.Value))).Where(x => !GearSize.IsOne(x.S)).ToDictionary(x => x.Key, x => x.S, StringComparer.Ordinal);
        var had = kept.GetValueOrDefault(swap);
        var next = new SizeSet(pieces, sizes.Mode) { Auto = sizes.Auto.Count > 0 ? sizes.Auto : had?.Auto ?? sizes.Auto, Back = sizes.Back ?? had?.Back };
        if (!next.Empty) kept[swap] = next; else kept.Remove(swap);
        Write(read, all, kept);
    }

    /// Writes the sizes of the mod's swap onto <paramref name="player"/> (adult only): each piece's scaled copy and its
    /// pack (<see cref="GearSize.Write"/>; a piece no longer sized has them taken back out), then keeps them in the mod.
    public static GearSize.Result ApplySizes(Studio studio, ModTarget target, string player, SizeSet sizes)
    {
        if (player != "Player_Adult") throw new InvalidOperationException("The equipment size is for adult characters only.");
        if (Read(target.Root) is { Unreadable: true } unreadable) throw new LibraryFileUnreadableException(unreadable);
        var swap = FindPlayerSwap(studio, target.Root, player) ?? throw new InvalidOperationException($"“{target.Name}” has no swap onto {player}.");
        var had = LoadSizes(target.Root, swap.Fmdb);
        var res = GearSize.Write(studio, target, swap.ModelProject, swap.Fmdb, sizes.Pieces, sizes.Mode, (had.Pieces, had.Mode));
        // a piece that couldn't be sized isn't kept as sized
        var pieces = sizes.Pieces.Where(kv => !res.Failed.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        SaveSizes(target.Root, swap.Fmdb, new SizeSet(pieces, sizes.Mode));
        return res;
    }

    /// "Restore the game's model" of a swap: the size copies of <paramref name="swaps"/> (the swap's names) and their
    /// pack changes taken out of the mod (the kept sizes go with the restore's own merge of this file). The writes, in
    /// order, for the restore's Undo.
    public static List<ModWrite> TakeOutSizes(Studio studio, ModTarget target, IEnumerable<string> swaps)
    {
        var res = new List<ModWrite>();
        foreach (var swap in swaps)
        {
            var had = LoadSizes(target.Root, swap);
            string? project = GearSize.ProjectOfCopies(studio, target.Root, swap);
            if (project == null && had.Pieces.Count == 0) continue;
            var r = GearSize.Write(studio, target, project ?? "", swap, new Dictionary<string, float>(), GearSize.Mode.Repoint, (had.Pieces, had.Mode));
            res.AddRange(r.Written);
            res.AddRange(r.RemovedWrites);
        }
        return res;
    }

    /// An animation archive has a track bound to one of <paramref name="bones"/> (a track left out is renamed).
    static bool Binds(byte[] plainArchive, IReadOnlyCollection<string> bones)
    {
        try { return Preview.Animation.AnimationArchive.Load(plainArchive).Skeletal.Any(c => c.BoneNames.Any(bones.Contains)); }
        catch (Exception e) when (e is InvalidDataException or IOException or ArgumentException or IndexOutOfRangeException or NullReferenceException) { return false; }
    }

    /// <see cref="Apply(Studio, ModTarget, string, IReadOnlyDictionary{string, Point})"/> with moves given as a whole
    /// set (the command line): see <see cref="HandSet"/>.
    public static SwapResult Apply(Studio studio, ModTarget target, string player, IReadOnlyDictionary<string, Vector3> offsets) => Apply(studio, target, player, offsets, null);

    public static SwapResult Apply(Studio studio, ModTarget target, string player, IReadOnlyDictionary<string, Vector3> offsets, FitPolicy? policy)
    {
        var swap = FindPlayerSwap(studio, target.Root, player) ?? throw new InvalidOperationException($"“{target.Name}” has no swap onto {player}.");
        return Apply(studio, target, player, HandSet(Points(target.Root, swap.Fmdb), offsets), policy);
    }

    /// <c>Keep</c>, saying why when the points couldn't be kept: false and a sentence for the user when the
    /// mod's offsets file is unreadable (the save was refused; the swap's model is written, its points are not
    /// recorded). Any other failure to write comes out as before (IOException, UnauthorizedAccessException).
    public static bool TryKeep(string modRoot, SwapPlan plan, out string? problem)
    {
        problem = null;
        try
        {
            var read = Read(modRoot);
            if (plan.Options.AttachOffsets is { } given)
                SavePoints(read, plan.Fmdb, HandSet(Swaps(read).GetValueOrDefault(plan.Fmdb) ?? new Dictionary<string, Point>(StringComparer.Ordinal), given,
                                                    plan.Options.AttachTurns ?? new Dictionary<string, Vector3>(StringComparer.Ordinal)));
            else if (plan.EquipmentFitted is { } fit && fit.Looked.Count > 0)
                SavePoints(read, plan.Fmdb, Kept(plan.KeptAttach, plan.FittedAttach, plan.FittedTurns));
            return true;
        }
        catch (LibraryFileUnreadableException e)
        {
            problem = $"The equipment's positions for this swap weren't kept in the mod. {e.Message}";
            return false;
        }
    }
}
