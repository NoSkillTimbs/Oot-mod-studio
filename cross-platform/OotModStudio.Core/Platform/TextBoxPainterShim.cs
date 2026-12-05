namespace OotModStudio.Dialogue.TextBox;

/// Cross-platform subset of TextBoxPainter needed by TextFit (measures the talk-window text box without GDI+).
public static class TextBoxPainter
{
    public const string MessagePane = "T_Message_00";

    public readonly record struct MessageBox(float Width, float Height, float FontSize, float CharSpace, float LineSpace, float CentreX = 0);

    public static MessageBox MessageArea(TextBoxAssets a, bool truth = false)
    {
        var pane = a.Dialog.Find(MessagePane) ?? throw new InvalidDataException("The talk window has no message text.");
        float w = pane.Width, h = pane.Height;
        float fontH = pane.Text?.SizeH ?? 42f;
        float charSpace = pane.Text?.CharSpace ?? 0f;
        float lineSpace = pane.Text?.LineSpace ?? 0f;
        float x = 0;
        for (int i = pane.Index, guard = 0; i >= 0 && i < a.Dialog.Panes.Count && guard < 64; i = a.Dialog.Panes[i].Parent, guard++)
            x += a.Dialog.Panes[i].X;
        x += pane.OriginX switch { 0 => w / 2f, 2 => -w / 2f, _ => 0f };
        return new MessageBox(w, h, fontH, charSpace, lineSpace, x);
    }

    public static float FallbackAdvance(char c) => c switch
    {
        ' ' or '\u00A0' => 0.28f,
        'i' or 'l' or 'I' or '!' or '.' or ',' or ':' or ';' or '\'' => 0.26f,
        'm' or 'M' or 'w' or 'W' => 0.78f,
        _ when c >= 0x2E80 => 1.0f,
        _ => 0.54f,
    };
}
