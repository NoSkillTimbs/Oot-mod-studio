using OotModStudio.Import.Check;

namespace OotModStudio.Gui;

/// Says when moving hair would have left the shape the file gives it (<see cref="HairSag"/>): what is held in it, and what stays
/// stiff as nothing could hold it.
public sealed partial class ImportScreen
{
    List<Control> HairNotice()
    {
        if (_session.Built?.HairSag is not { } sag) return [];
        Label Line(string text, string? tag) => new() { Text = text, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = tag, Margin = new Padding(3, Px(6), 3, 0) };
        List<Control> r = [];
        if (sag.HeldText is { } held) r.Add(Line("Fixed: " + held, null));
        if (sag.StiffText is { } stiff) r.Add(Line("Look at this: " + stiff, "warn"));
        return r;
    }
}
