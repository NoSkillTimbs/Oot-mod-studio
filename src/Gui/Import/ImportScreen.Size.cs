using OotModStudio.Import;
using OotModStudio.Import.Check;
using OotModStudio.Import.Rig;

namespace OotModStudio.Gui;

/// Says when the model's size or build doesn't suit the character it replaces, and offers the two sizes. The buttons are
/// the "Keep its own height" switch in another place: both always show the same.
public sealed partial class ImportScreen
{
    string? _sizeAnsweredFor;   // the character a kept or saved choice was made for: not asked again
    Button? _sizeFitted, _sizeOwn;

    List<Control> SizeNotice()
    {
        _sizeFitted = _sizeOwn = null;
        var r = new List<Control>();
        if (_session.Plan?.SizeReading is not { } reading || Target is not { } target) return r;
        string who = target.DisplayName;
        Label Line(string text, string? tag) => new() { Text = text, AutoSize = true, MaximumSize = new Size(Px(320), 0), UseMnemonic = false, Tag = tag, Margin = new Padding(3, Px(6), 3, 0) };
        if (SizeFit.HeightDiffers(reading) && !string.Equals(_sizeAnsweredFor, _session.Settings.Target, StringComparison.OrdinalIgnoreCase))
        {
            r.Add(Line(SizeFit.HeightText(reading, who), "warn"));
            if (SizeFit.OtherAge(reading, _session.Plan.TargetName) is { } other && _catalog.Get(other) is { } age) r.Add(Line($"{age.DisplayName} suits its height better.", null));
            var buttons = new FlowLayoutPanel { BackColor = Color.Transparent, AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            _sizeFitted = Button("Fitted", async () => await PickSize(false));
            _sizeOwn = Button("Own height", async () => await PickSize(true));
            _sizeFitted.MinimumSize = _sizeOwn.MinimumSize = new Size(Px(115), 0);   // one size for both, in every language
            buttons.Controls.AddRange([_sizeFitted, _sizeOwn]);
            r.Add(buttons);
            MarkSize();
        }
        // a label each: two sentences in one text are matched as one by the translation, and stay half English
        foreach (var build in SizeFit.BuildTexts(reading, who)) r.Add(Line(build, null));
        return r;
    }

    /// The chosen size's button stands out.
    void MarkSize()
    {
        if (_sizeFitted is not { IsDisposed: false } fitted || _sizeOwn is not { IsDisposed: false } own) return;
        fitted.Tag = _realHeight.Checked ? null : "accent"; own.Tag = _realHeight.Checked ? "accent" : null;
        if (fitted.Parent is { } row) Theme.Apply(row);
    }

    async Task PickSize(bool own)
    {
        if (_realHeight.Checked == own) return;
        _realHeight.Checked = own; MarkSize();   // setting it raises nothing
        await Choose(s => s with { Size = own ? SizeRule.RealHeight : SizeRule.ExactHeight, SizeChosen = true });
    }
}
