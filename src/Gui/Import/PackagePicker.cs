using OotModStudio.Gui.Shell2;
using OotModStudio.Import;

namespace OotModStudio.Gui;

/// What to import from a package that holds more than one thing: another body, motions beside the model, or more archives.
/// The model the app would take by itself is selected, so Enter imports it. Nothing is asked when there is no choice.
public static class PackagePicker
{
    public static ModelPackage.Part? Pick(IWin32Window? owner, string file, ModelPackage p)
    {
        if (!p.Ask) return p.All.FirstOrDefault();
        using var d = Build(file, p, out var list);
        return d.ShowDialog(owner) == DialogResult.OK && list.SelectedItem is Row r ? r.Part : null;
    }

    public sealed record Row(ModelPackage.Part Part, string Kind) { public override string ToString() => $"{Kind}: {Part.Label}"; }

    /// The question, built but not shown (tests).
    public static FooterDialog Build(string file, ModelPackage p, out ListBox list)
    {
        var d = new FooterDialog { Text = $"Import from {Path.GetFileName(file)}" }; int motions = p.Motions.SelectMany(m => m.Inner).Distinct().Count();
        var holds = new[] { (p.Bodies.Count, "character model"), (motions, "motion"), (p.Others.Count, "other model"), (p.Archives.Count, "archive") }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1:N0} {x.Item2}{(x.Item1 == 1 ? "" : "s")}");
        var text = new Label { Text = $"{Path.GetFileName(file)} holds {string.Join(", ", holds)}. What do you want to import?", AutoSize = false, UseMnemonic = false };
        list = new ListBox { IntegralHeight = false };
        list.Items.AddRange([.. p.Bodies.Select(x => new Row(x, "Model")).Concat(p.Motions.Select(x => new Row(x, x.Inner.Count > 1 ? "Motions" : "Motion"))).Concat(p.Others.Select(x => new Row(x, "Other model"))).Concat(p.Archives.Select(x => new Row(x, "Archive")))]);
        list.SelectedIndex = 0;
        d.Stack(46, (text, 0), (list, Math.Min(14, list.Items.Count + 1) * 1.3));
        var ok = d.AddButton("Import", primary: true); ok.DialogResult = DialogResult.OK;
        var cancel = d.AddButton("Cancel"); cancel.DialogResult = DialogResult.Cancel; d.AcceptButton = ok; d.CancelButton = cancel;
        list.DoubleClick += (_, _) => { d.DialogResult = DialogResult.OK; d.Close(); };
        return d;
    }
}
