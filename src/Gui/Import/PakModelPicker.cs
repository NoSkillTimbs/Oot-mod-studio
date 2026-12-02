using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Source.N64;

namespace OotModStudio.Gui;

/// Which model of a ModLoader64 .pak to import, when it holds more than one (an adult and a child Link, tunic
/// variants): a list of its .zobj files with the Link each one replaces. A pak with one model needs no question.
public static class PakModelPicker
{
    /// The picked model, or null when cancelled. Shows nothing for a pak with a single model.
    public static Ml64Pak.Entry? Pick(IWin32Window? owner, Ml64Pak pak)
    {
        var models = pak.Models;
        if (models.Count <= 1) return models.FirstOrDefault();
        using var d = Build(pak, out var list);
        return d.ShowDialog(owner) == DialogResult.OK && list.SelectedIndex >= 0 ? models[list.SelectedIndex] : null;
    }

    /// The question, built but not shown (tests): the list starts on the first model.
    public static FooterDialog Build(Ml64Pak pak, out ListBox list)
    {
        var models = pak.Models;
        var d = new FooterDialog { Text = $"Import from {Path.GetFileName(pak.File)}" };
        var text = new Label { Text = $"{Path.GetFileName(pak.File)} holds {models.Count} models. Which one do you want to import?", AutoSize = false, UseMnemonic = false };
        list = new ListBox { IntegralHeight = false };
        foreach (var m in models) list.Items.Add(pak.Describe(m));
        list.SelectedIndex = 0;
        d.Stack(40, (text, 0), (list, Math.Min(12, models.Count + 1) * 1.3));
        var ok = d.AddButton("Import", primary: true);
        ok.DialogResult = DialogResult.OK;
        var cancel = d.AddButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        d.AcceptButton = ok;
        d.CancelButton = cancel;
        list.DoubleClick += (_, _) => { d.DialogResult = DialogResult.OK; d.Close(); };
        return d;
    }
}
