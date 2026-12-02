namespace OotModStudio.Dialogue.TextBox;

/// Everything in the text box preview that is NOT read from the game's files. The layout, textures, font, colours
/// and animation curves are decoded; the values here are stand-ins for what lives in the game's code (or in data
/// this app does not read), kept in one place so they are easy to find and replace.
public static class TextBoxApprox
{
    /// Layout animations count frames; the frame rate they play at is not in the layout. Assumed 60 per second.
    public const float FramesPerSecond = 60f;

    /// The dialogue text box carries the user value "LetterAnimOn" = 64. Taken to be letters per second; the unit
    /// is a guess. Used only when the layout has no such value.
    public const float FallbackLettersPerSecond = 64f;

    /// Seconds a {pause} / {pause:1} / {pause:2} tag waits. The tags only say short / medium / long.
    public static float PauseSeconds(int kind) => kind switch { 0 => 0.20f, 1 => 0.40f, _ => 0.80f };

    /// Colour of a {color:N} tag (linear RGB). The game's colour table is not in the dump's data files. 0 marks
    /// important words (drawn in a warm red here, like the original game); 1 is used by the lines heard through
    /// the Mask of Truth and is drawn in the Truth window's own text colour, taken from the layout; other
    /// numbers keep the box's text colour.
    public static BuilColor MarkupColor(int index, BuilColor normal, BuilColor truthText) => index switch
    {
        0 => new BuilColor(1f, 0.16f, 0.12f, normal.A),
        1 => truthText with { A = normal.A },
        _ => normal,
    };

    /// Layout colours are treated as linear light and converted to sRGB for the screen. (Several of them are the
    /// exact linear values of 8-bit sRGB colours, which is why; the game's blending itself is not reproduced:
    /// panes are blended in sRGB by GDI+.)
    public static byte ToSrgb(float linear)
    {
        if (!(linear > 0)) return 0;
        if (linear >= 1) return 255;
        float s = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
        return (byte)(s * 255f + 0.5f);
    }

    /// The window style ("Type" animation frame of MessageDialog_00). The frames were read from the layout; which
    /// number the game picks for which situation is in its code, so the names are descriptions of what the frame
    /// shows: 0 = talk window with a name plate, 1 = without, 10 / 11 = the Truth window with / without a name.
    public static int WindowType(bool truth, bool hasName) => truth ? (hasName ? 10 : 11) : (hasName ? 0 : 1);

    /// Distance between two lines of text: the font size plus the text box's line spacing (the engine's line
    /// feed rule is not in the layout). Text is centred vertically in its box (see <see cref="CentreBlock"/>).
    public static float LinePitch(float fontSize, float lineSpace) => fontSize + lineSpace;

    /// The game does not wrap a line that is too long: it draws it as written, over the window's edges. The lines
    /// of a page start at the same left edge, and the block they make sits in the middle of the text pane, both ways.
    /// Decoded: the text pane (T_Message_00 of MessageDialog_00) is 2150 x 300 with its origin at its centre, and its
    /// centre is the window's. Inferred: the centring itself. Evidence: two in-game screenshots (a one-line edit that
    /// ran out 310 px on either side; a two-line page starting 85 px into the window). Measured against them
    /// (TextFitTests), centring the block predicts -285 px and 75 px; starting at the pane's left edge predicts 70 px
    /// and 45 px — centring is the one that matches. The text flags word (BuilText.Flags) has bit 0x100 set on every
    /// message pane of the layout (0x4B23, 0x4B22, 0x4B20) and clear on the name plates and the left-set captions
    /// (0x4A23, 0x4A22, 0x4A21): consistent with "centre the block", but no layout file states it, so it is not used.
    public const bool CentreBlock = true;

    /// Colour (linear RGB) the preview gives the part of a line that runs out of the text box. The game draws it
    /// like any text; the mark is the preview's own.
    public static readonly BuilColor Overflow = new(1f, 0.33f, 0.04f, 1f);

    /// Name plates stretch around the name (decoded "fit" rule). How the plate's texture is stretched is not
    /// decoded: the two ends keep their shape and the middle is stretched.
    public const float PlateCapFraction = 0.42f;

    /// A material with two or more textures multiplies them (a picture and its mask). The real combine and blend
    /// modes of a render state are not decoded; nothing is drawn additively.
    public const bool MultiplyTextures = true;

    /// True for lines heard through the Mask of Truth. In the game's text those lines are written in colour 1 at
    /// size 80 ({color:1}{size:80}); they sit under the mask-reaction labels (Mask_05, Mask_05_01 ...) and the
    /// Gossip Stone labels. That they use the Truth window is an inference: nothing in the message files names
    /// a window.
    public static bool IsTruthText(string markup) => markup.Contains("{color:1}", StringComparison.Ordinal);
}
