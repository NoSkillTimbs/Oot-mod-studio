using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

/// "Which game model does this file replace?": a game model file whose name isn't one of the game's is placed by
/// picking the model from a list (with a filter box), instead of asking the user to rename the file.
public static class GameModelPicker
{
    public const string Question = "Which game model does this file replace?";

    /// The game's model files (Model/*.bfres.zs, not animation archives), shortest-first within the same name.
    public static List<string> Models(IEnumerable<string> gamePaths) => gamePaths
        .Where(p => p.StartsWith("Model/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".bfres.zs", StringComparison.OrdinalIgnoreCase)
                    && !p.Contains(".anim.", StringComparison.OrdinalIgnoreCase))
        .Order(StringComparer.OrdinalIgnoreCase).ToList();

    /// The picked game path, or null when cancelled.
    public static string? Pick(IWin32Window? owner, string fileName, IReadOnlyList<string> models, string? suggest)
    {
        using var d = Build(fileName, models, suggest, out var list);
        return d.ShowDialog(owner) == DialogResult.OK && list.SelectedItem is string s ? s : null;
    }

    /// Built but not shown (tests).
    public static FooterDialog Build(string fileName, IReadOnlyList<string> models, string? suggest, out ListBox list)
    {
        var d = new FooterDialog { Text = Question };
        var text = new Label { Text = $"{fileName} isn't named like any of the game's models. {Question}", AutoSize = false, UseMnemonic = false };
        var filter = new TextBox { PlaceholderText = "Type part of a name to filter (e.g. Sword)" };
        var box = list = new ListBox { IntegralHeight = false };
        void Fill()
        {
            string f = filter.Text.Trim();
            box.BeginUpdate();
            box.Items.Clear();
            foreach (var m in models.Where(m => f.Length == 0 || m.Contains(f, StringComparison.OrdinalIgnoreCase))) box.Items.Add(m);
            box.EndUpdate();
            if (box.Items.Count > 0) box.SelectedIndex = 0;
        }
        Fill();
        if (suggest != null && box.Items.IndexOf(suggest) is int at and >= 0) box.SelectedIndex = at;
        filter.TextChanged += (_, _) => Fill();
        d.Stack(44, (text, 0), (filter, 0), (box, 12));
        var ok = d.AddButton("Use this model", primary: true);
        ok.DialogResult = DialogResult.OK;
        var cancel = d.AddButton("Cancel");
        cancel.DialogResult = DialogResult.Cancel;
        d.AcceptButton = ok; d.CancelButton = cancel;
        box.DoubleClick += (_, _) => { d.DialogResult = DialogResult.OK; d.Close(); };
        return d;
    }
}
