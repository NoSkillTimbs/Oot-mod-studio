using System.Text.Json;
using System.Text.Json.Serialization;
using OotModStudio.Import;
using OotModStudio.Import.Materials;
using OotModStudio.Import.Mesh;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gameplay;

public enum Certainty { Sure, Likely, LookAtThis }

/// Open: to be looked at. Corrected: the fix is applied and saved. Fixed: the new build was seen in the game without the
/// fault. StillThere: it was seen with it. Ignored: the user doesn't want to hear of it.
public enum FindingState { Open, Corrected, Fixed, StillThere, Ignored }

/// The change of the import's settings that would fix a finding: a second side for a part the game shows holes in, or a
/// plain material for one that borrowed skin (whose shader reddens it). Neither touches the model's shape.
public enum FindingFix { None, BothSides, PlainMaterial }

/// One thing that looked wrong in the game.
public sealed record Finding
{
    public required string Id { get; init; }
    public required PictureInstance Of { get; init; }
    public required FindingKind Kind { get; init; }
    /// The model file's romfs path ("Model/Player_Adult.…"): which of the mod's models it is about.
    public required string Model { get; init; }
    /// The part's name in the model file, or the joint's.
    public required string Part { get; init; }
    public string Where { get; init; } = "";
    public required string Text { get; init; }
    /// What it rests on ("in 6 of 6 pictures", "1.4 times as long for half a second").
    public string Measured { get; init; } = "";
    public Certainty Certainty { get; init; }
    public FindingFix Fix { get; init; }
    public FindingState State { get; init; }
    public DateTime Found { get; init; }
    /// The mod the corrected model was saved into: once it is in the game, the finding is checked again there.
    public string? SavedInto { get; init; }

    /// A part's own name: what follows "__" is the material the build gave it, which a correction may change.
    internal static string Name(string part) => part.Split("__")[0];
    /// The same fault of the same model, whichever build it is seen in. (A wrong colour is the whole part's.)
    [JsonIgnore] public string Key => $"{Kind}|{Model}|{Name(Part)}|{(Kind == FindingKind.WrongColour ? "" : Where)}";
    /// Something the user can still act on.
    [JsonIgnore] public bool Active => State is FindingState.Open or FindingState.StillThere;

    [JsonIgnore] public string Says => State switch
    {
        FindingState.Corrected => "Corrected, not checked in the game yet: ",
        FindingState.Fixed => "Fixed: ",
        FindingState.StillThere => "Still there: ",
        _ => Certainty switch { Certainty.Sure => "Sure: ", Certainty.Likely => "Likely: ", _ => "Look at this: " },
    } + Text;
}

/// The findings, kept in one small file beside the pictures. This is the only place that ends a finding, and with it its
/// pictures: once a correction is made (applied and saved) or the finding is ignored, and at no other time.
public sealed class GameplayFindings
{
    const int Most = 200;
    readonly GameplayPictures _pictures;
    readonly InspectionMode _mode;
    readonly string _file;
    readonly object _gate = new();
    readonly List<Finding> _all;
    /// The file each picture still in memory was kept in.
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameFrame, KeptPicture> _kept = [];
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public GameplayFindings(InspectionMode mode, GameplayPictures pictures)
    {
        (_mode, _pictures, _file) = (mode, pictures, Path.Combine(pictures.Root, "findings.json"));
        _all = Read();
    }

    /// Something changed; raised on the thread that changed it.
    public event Action? Changed;

    List<Finding> Read()
    {
        try { return File.Exists(_file) ? JsonSerializer.Deserialize<List<Finding>>(File.ReadAllText(_file), Json)?.Where(f => f is { Id: not null, Of: not null }).ToList() ?? [] : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    void Write()
    {
        try
        {
            Directory.CreateDirectory(_pictures.Root);
            string tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_all, Json));
            File.Move(tmp, _file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }   // still there until the app closes
    }

    /// The newest first; ignored ones aren't shown again.
    public IReadOnlyList<Finding> All { get { lock (_gate) return _all.Where(f => f.State != FindingState.Ignored).Reverse().ToList(); } }
    public Finding? Get(string id) { lock (_gate) return _all.Find(f => f.Id == id); }

    /// A fault was seen, with the picture that shows it. Nothing happens while inspection mode is off, and nothing twice:
    /// a fault that is known for this build, or was ignored for this model, isn't noted again. Returns the finding when it is new.
    internal Finding? Add(Finding found, GameFrame? evidence)
    {
        Finding? now;
        lock (_gate)
        {
            if (!_mode.On) return null;
            if (_all.Any(f => f.Key == found.Key && (f.Of == found.Of && f.State != FindingState.Fixed || f.Of.ModelId == found.Of.ModelId && f.State == FindingState.Ignored))) return null;
            // the build a correction was saved into still has it, or a newer build of the same model does: that finding goes on, with new pictures
            int was = _all.FindIndex(f => f.Key == found.Key && (f.State == FindingState.Corrected && Follows(f, found.Of) || f.Active && f.Of.ModelId == found.Of.ModelId));
            now = was < 0 ? found : _all[was] with { State = _all[was].State == FindingState.Corrected ? FindingState.StillThere : _all[was].State, Of = found.Of, Measured = found.Measured, Found = found.Found };
            if (was >= 0) _all[was] = now; else _all.Add(now);
            // one picture may show two faults: it is kept once and stays until neither needs it
            if (evidence != null)
            {
                if (_kept.TryGetValue(evidence, out var there) && _pictures.For(found.Of).Any(p => p.File == there.File)) _pictures.Need(found.Of, there.File, now.Id);
                else if (_pictures.Keep(found.Of, evidence, now.Id) is { } kept) _kept.AddOrUpdate(evidence, kept);
            }
            while (_all.Count > Most && _all.FindIndex(f => !f.Active && f.State != FindingState.Corrected) is var old and >= 0) _all.RemoveAt(old);
            Write();
        }
        Changed?.Invoke();
        return now;
    }

    /// This instance is a new build made to correct the finding.
    static bool Follows(Finding f, PictureInstance now) => f.SavedInto == now.ModelName && f.Of.ModelHash != now.ModelHash;

    /// The findings to look at again in this instance.
    internal IReadOnlyList<Finding> ToCheck(PictureInstance now) { lock (_gate) return _all.Where(f => f.State == FindingState.Corrected && Follows(f, now)).ToList(); }

    /// The new build was watched long enough and the fault didn't show.
    internal void Gone(string id) { if (_mode.On) Set(id, f => f.State == FindingState.Corrected ? f with { State = FindingState.Fixed } : f); }

    /// The import that tried a fix is closed. The finding is corrected only when a save went through and that mod's own record
    /// has the fix: closing, undoing, cancelling or a save that failed leaves the finding and its pictures as they are.
    /// <param name="saved">The mod saved into; null: nothing was saved.</param>
    public bool Tried(string id, ModTarget? saved, (string Part, PartFix Fix)? made)
    {
        if (saved == null || made is not { } m || !IsSaved(saved.Root, m.Part, m.Fix)) return false;
        Corrected(id, ModLibrary.SafeName(saved.Name));   // as the installed folder is named
        return true;
    }

    /// The fix is applied and saved into <paramref name="mod"/>: the pictures have done their work.
    public void Corrected(string id, string mod) => End(id, FindingState.Corrected, mod);

    public void Ignore(string id) => End(id, FindingState.Ignored, null);

    void End(string id, FindingState state, string? mod)
    {
        if (!Set(id, f => f with { State = state, SavedInto = mod ?? f.SavedInto })) return;
        _pictures.DeleteFor(id);
        Changed?.Invoke();
    }

    bool Set(string id, Func<Finding, Finding> change)
    {
        lock (_gate)
        {
            int i = _all.FindIndex(f => f.Id == id);
            if (i < 0) return false;
            _all[i] = change(_all[i]);
            Write();
        }
        Changed?.Invoke();
        return true;
    }

    /// The pictures that show a finding: only its own instance is ever asked.
    public IReadOnlyList<KeptPicture> PicturesOf(Finding f) => _pictures.For(f.Of).Where(p => p.Findings.Contains(f.Id)).ToList();

    // ------------------------------------------------------------------ the fix

    /// The fitted part a part of the built model file came from: the build names it "&lt;part&gt;__&lt;material&gt;", with
    /// "_Under…" on a piece it splits off. Null when no fitted part has that name.
    public static string? PartOf(string built, IEnumerable<string> fitted)
    {
        string Plain(string n) => new([.. n.Select(c => char.IsLetterOrDigit(c) ? c : '_')]);
        string name = Plain(built);
        return fitted.Where(f => f.Length > 0 && Plain(f) is var p && (name == p || name.StartsWith(p + "_", StringComparison.Ordinal))).MaxBy(f => f.Length);
    }

    /// What the fix sets for its part on this import; null when it can't be applied (the part isn't there, or no plain
    /// material of the character can be used on it). <paramref name="part"/>: the fitted part.
    public static PartFix? Propose(FindingFix fix, ImportPlan plan, ImportSettings now, string part)
    {
        int i = plan.Fitted.Meshes.FindIndex(m => m.Name == part);
        if (i < 0) return null;
        var had = now.PartFixes.GetValueOrDefault(part) ?? new PartFix();
        if (fix == FindingFix.BothSides) return had with { Surface = SurfaceMode.BothSides };
        if (fix != FindingFix.PlainMaterial) return null;
        var (mesh, uses) = (plan.Fitted.Meshes[i], plan.Materials.For(i));
        var plain = plan.TargetMaterials.Where(t => t.Name != uses.Borrowed && MaterialResolver.RoleOf(t.Name) is MaterialResolver.Role.Cloth or MaterialResolver.Role.Leather
            && MaterialResolver.Unsafe(t, mesh, uses.Name, uses.MadeFromMaterial) == null)
            // the one the model's other parts have already, if any: that is known to look right on it
            .OrderByDescending(t => Enumerable.Range(0, plan.Fitted.Meshes.Count).Count(m => m != i && plan.Materials.For(m).Borrowed == t.Name)).ThenBy(t => MaterialResolver.RoleOf(t.Name)).ThenBy(t => t.Name, StringComparer.Ordinal).FirstOrDefault();
        return plain == null ? null : had with { Material = plain.Name };
    }

    /// Whether a mod's own record says its model was built with the fix: what counts as "applied and saved".
    public static bool IsSaved(string modFolder, string part, PartFix fix) =>
        BuildRecords.ForMod(modFolder).Values.Any(e => e.Build?.PartFixes?.GetValueOrDefault(part) == fix);

    // ------------------------------------------------------------------ in words

    internal static Finding From(MotionIssue i, PictureInstance of, string model) => New(of, i.Kind, model, i.Part, i.Where, i.Kind switch
    {
        FindingKind.StretchedJoint => $"The {i.Where} is {MathF.Abs(i.Amount - 1) * 100:0}% {(i.Amount > 1 ? "longer" : "shorter")} in the game than in the model.",
        FindingKind.StretchedHanging => $"The {i.Where} stays stretched to {i.Amount:0.0} times its length.",
        _ => $"The {i.Where} goes deep into the body.",
    } + (i.Where == "hair" && i.Kind != FindingKind.StretchedJoint ? " Near the shield or sword, see \"Fit long hair over equipment\" in the mod's menu." : ""),
        $"for {MotionCheck.Held:0.0} s or longer at {i.Part}", i.Kind == FindingKind.StretchedJoint ? Certainty.Sure : Certainty.LookAtThis, FindingFix.None);

    internal static Finding From(PictureIssue i, PreviewModel m, PictureInstance of, string model, int seen, int judged)
    {
        var mesh = m.Meshes[i.Mesh];
        string part = Finding.Name(mesh.Name), body = i.Where.Length > 0 ? i.Where : "model";
        var role = MaterialResolver.RoleOf(m.Materials[mesh.Material].RuleName);
        bool skin = role is MaterialResolver.Role.Skin or MaterialResolver.Role.Face;
        return New(of, i.Kind, model, mesh.Name, i.Where, i.Kind == FindingKind.MissingArea
                ? $"Part of the {body} is missing in the game: what is behind it shows (\u201c{part}\u201d)."
                : $"\u201c{part}\u201d on the {body} is {i.Colour} in the game than in the model.",
            $"in {seen} of {judged} pictures",
            // never more than "look at this", however many pictures agree: the comparison has only been tried on pictures the
            // app made itself, not yet on the real game's light, fog and effects
            Certainty.LookAtThis,
            i.Kind == FindingKind.MissingArea ? FindingFix.BothSides : skin && i.Redder ? FindingFix.PlainMaterial : FindingFix.None);
    }

    static Finding New(PictureInstance of, FindingKind kind, string model, string part, string where, string text, string measured, Certainty sure, FindingFix fix) => new()
    {
        Id = Guid.NewGuid().ToString("N")[..12], Of = of, Kind = kind, Model = model, Part = part, Where = where, Text = text, Measured = measured, Certainty = sure, Fix = fix, Found = DateTime.UtcNow,
    };
}
