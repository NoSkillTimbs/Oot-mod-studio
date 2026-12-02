using OotModStudio.Import;
using OotModStudio.Import.Source.N64;

namespace OotModStudio.Export.N64;

/// Import -> N64: fits a model onto Link's N64 skeleton, reduces it to the N64 budget and builds its display lists.
/// The result is written as a .zobj (<see cref="ZobjWriter"/>) or as Ship of Harkinian resources (Export/Otr).
public static class N64Export
{
    public sealed class Prepared
    {
        public required N64Program Program { get; init; }
        public required N64Fit.Result Fit { get; init; }
        public List<string> Warnings { get; } = [];
        public List<string> Notes { get; } = [];
    }

    public static Prepared Prepare(SourceModel src, N64ExportOptions opt, IProgress<(double, string)>? progress = null)
    {
        var fit = N64Fit.Fit(src, opt.Character, opt.TargetTriangles, progress);
        progress?.Report((0.75, "building display lists"));
        var prog = N64ProgramBuilder.Build(fit.Fitted, opt);
        var p = new Prepared { Program = prog, Fit = fit };
        p.Notes.AddRange(fit.Notes);
        p.Notes.AddRange(prog.Notes);
        p.Warnings.AddRange(src.Warnings.Select(w => "source: " + w));
        p.Warnings.AddRange(fit.Mapping.Warnings);
        p.Warnings.AddRange(fit.Fitted.Warnings);
        p.Warnings.AddRange(prog.Warnings);
        progress?.Report((1, $"{prog.Triangles:N0} triangles"));
        return p;
    }

    /// What every entry point of the N64 play-as (.zobj) export says: it is off, and its fixed layout data is removed.
    public const string PlayAsTurnedOff = "Exporting to N64 (play-as) is turned off until further notice.";
}
