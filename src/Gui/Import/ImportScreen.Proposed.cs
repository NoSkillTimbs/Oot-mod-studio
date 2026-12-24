using OotModStudio.Import;
using OotModStudio.Import.Check;
using OotModStudio.Import.Mesh;

namespace OotModStudio.Gui;

// A change that a finding of the gameplay viewer proposes: the screen opens with the settings the installed
// model was made with, and the change is then made like one the user makes: it shows in the preview, and "Undo" takes it
// back. Nothing is saved until the user saves.
public sealed partial class ImportScreen
{
    /// <param name="Settings">What the installed model was made with (its mod's record).</param>
    /// <param name="Find">The part and its fix on the fitted model; null: it can't be applied here.</param>
    /// <param name="Says">What it is for, in a line.</param>
    /// <param name="NewMod">The name offered for a new test mod.</param>
    public sealed record Proposal(ImportSettings Settings, Func<ImportPlan, ImportSettings, (string Part, PartFix Fix)?> Find, string Says, string NewMod);

    Proposal? _proposal;
    /// The change that was made on the opened model; null until it is, or when it couldn't be.
    internal (string Part, PartFix Fix)? Proposed { get; private set; }

    /// Before the screen is shown.
    internal void Propose(Proposal p)
    {
        _proposal = p;
        _session.Recall(p.Settings);
        _remembered.Visible = false;   // it isn't what the user last saved this file with
        ShowChoices();
        // the first fit has to be there: which part and which materials there are is known only then
        var wait = new System.Windows.Forms.Timer { Interval = 150 };
        wait.Tick += async (_, _) =>
        {
            if (IsDisposed || !_unfitted && _session.Plan != null) wait.Stop();
            if (IsDisposed || _unfitted || _session.Plan is not { } plan) return;
            await MakeProposed(p, plan);
        };
        Shown += (_, _) => wait.Start();
        Disposed += (_, _) => wait.Dispose();
    }

    async Task MakeProposed(Proposal p, ImportPlan plan)
    {
        if (p.Find(plan, _session.Settings) is not { } found)
        {
            _host.Log($"{p.Says} The change can't be made on this model by itself: click the part to choose.");
            return;
        }
        Proposed = found;
        if (_session.Settings.PartFixes.GetValueOrDefault(found.Part) == found.Fix) _host.Log($"{p.Says} The file is already fixed this way here.");
        else
        {
            await Choose(s => s with { PartFixes = new Dictionary<string, PartFix>(s.PartFixes, StringComparer.Ordinal) { [found.Part] = found.Fix } });
            _host.Log($"{p.Says} The change is made here and not saved yet.");
        }
        if (!IsDisposed && _session.Plan is { } now) await OpenPart(found.Part, now);
    }
}
