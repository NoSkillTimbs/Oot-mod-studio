using OotModStudio.Import.Rig;

namespace OotModStudio.Gui;

/// Says when the model has a band or a tail that sticks straight out or hangs straight down (<see cref="HangingParts"/>), and
/// offers the two poses: the one it would rest in, and the file's.
public sealed partial class ImportScreen
{
    List<Control> HangingNotice()
    {
        if (_session.Plan?.Hanging is not { } found) return [];
        var text = new Label { Text = HangingParts.Text(found), AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = found.Hung ? null : "warn", Margin = new Padding(3, Px(6), 3, 0) };
        var row = new FlowLayoutPanel { BackColor = Color.Transparent, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
        var natural = Button("Natural pose", async () => await PickHanging(true));
        var file = Button("As in file", async () => await PickHanging(false));
        natural.MinimumSize = file.MinimumSize = new Size(Px(115), 0);   // one size for both, in every language
        (found.Hung ? natural : file).Tag = "accent";
        row.Controls.AddRange([natural, file]);
        return [text, row];
    }

    async Task PickHanging(bool natural)
    {
        if (_session.Plan?.Hanging is not { } found || found.Hung == natural) return;
        await Choose(s => s with { Hang = natural });   // the new fit lists the checks again
    }
}
