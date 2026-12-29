namespace OotModStudio.Gui;

/// Says whether the model's own skirt or dress moves in the game (<see cref="Import.Physics.SkirtCloth"/>), and lets it be kept
/// stiff as in the file. One that wouldn't move well is said to stay still, before anything is saved.
public sealed partial class ImportScreen
{
    List<Control> SkirtNotice()
    {
        if (_session.Built?.SkirtNews is not { } news) return [];
        var text = new Label { Text = news.Text, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = news.Moves || news.Asked ? null : "warn", Margin = new Padding(3, Px(6), 3, 0) };
        if (!news.Moves && !news.Asked) { _checkTip.SetToolTip(text, news.ForTail ? "Both would need the same cloth of Link's." : "Moving, it would be pulled out of shape or let the legs through."); return [text]; }
        var row = new FlowLayoutPanel { BackColor = Color.Transparent, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        var moves = Button("Moving", async () => await PickSkirt(still: false)); var file = Button("Stiff", async () => await PickSkirt(still: true));
        _checkTip.SetToolTip(moves, "The skirt swings with Link's moves, as the game's own skirts do."); _checkTip.SetToolTip(file, "The skirt keeps the shape it has in the file and follows the body.");
        moves.MinimumSize = file.MinimumSize = new Size(Px(115), 0);   // one size for both, in every language
        (news.Moves ? moves : file).Tag = "accent";
        row.Controls.AddRange([moves, file]);
        return [text, row];
    }

    async Task PickSkirt(bool still)
    {
        if (_session.Built?.SkirtNews is not { } news || news.Asked == still) return;
        await Choose(s => s with { SkirtStill = still });
    }
}
