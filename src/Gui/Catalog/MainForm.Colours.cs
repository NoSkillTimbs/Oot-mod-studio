using OotModStudio.Catalog;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;
using Choice = OotModStudio.Import.Swap.ModelColours.Choice;

namespace OotModStudio.Gui;

/// Characters › Equipment › Colours: the preview follows the sliders without writing; Save writes the colours
/// into the mod the character is shown from, else the working mod (<see cref="ModelColours"/>). Only for the game's own
/// models, swapped or not.
public sealed partial class MainForm
{
    internal sealed class ColourState
    {
        public readonly ColourPanel Panel = new() { Dock = DockStyle.Top, Visible = false };
        /// The character on screen, its model and where that came from.
        public (CatalogEntry Entry, PreviewModel Model, string Path, ModTarget? Mod)? Shown;
        public ModelColours.Native? Native;
        public ModelColours.Sheet? Sheet;
        /// The model's materials as loaded, put back before it is shown again (the model is cached).
        public ModelColours.Look? Before;
        public Choice Saved = new();
        public readonly Stack<Choice> History = new();
        public Choice Last = new();
        public long LastChange;
        public int Turn, Load, Reading;
        public Control? Page;
        public bool Painting, Again;
    }

    readonly Dictionary<CatalogView, ColourState> _colours = [];

    ColourState Colour(CatalogView v)
    {
        if (!_colours.TryGetValue(v, out var c)) _colours[v] = c = new ColourState();
        return c;
    }

    /// The Colours section, wired to the view.
    Control BuildColours(CatalogView v, Control page)
    {
        var c = Colour(v);
        var panel = c.Panel;
        c.Page = page;
        // read only when the page is looked at: it decodes every picture of the character
        page.VisibleChanged += async (_, _) => await ReadColours(v);
        panel.Changed += () =>
        {
            // one Undo step per drag, not per tick
            if (Environment.TickCount64 - c.LastChange > 700) c.History.Push(c.Last.Copy());
            c.LastChange = Environment.TickCount64;
            c.Last = panel.Choice.Copy();
            ColourButtons(c);
            _ = PaintColours(v);
        };
        panel.PartChanged += () => ColourNote(c);
        panel.Undo.Click += (_, _) =>
        {
            if (!c.History.TryPop(out var was)) return;
            c.LastChange = Environment.TickCount64;
            c.Last = was.Copy();
            panel.Restore(was);
            // (Restore raised Changed, which pushed nothing: the step is taken back)
            ColourButtons(c);
        };
        panel.SaveButton.Click += async (_, _) => await SaveColours(v);
        Ui.Tip(panel.ResetPart, "This part back to the game's own colour");
        Ui.Tip(panel.SaveButton, "Write the colours into the mod");
        return panel;
    }

    static void ColourButtons(ColourState c)
    {
        c.Panel.Undo.Enabled = c.History.Count > 0;
        c.Panel.SaveButton.Enabled = c.Sheet != null && !c.Panel.Choice.Same(c.Saved);
    }

    void ColourNote(ColourState c)
    {
        if (c.Sheet is not { } s || c.Native is not { } n) return;
        var notes = new List<string>();
        foreach (var (k, file) in s.Driven) notes.Add($"{(k == ModelColours.Eyes ? "Eyes" : "Hair")} can't be changed: the game animates that colour.");
        if (c.Panel.Picked?.Key is { } key)
        {
            if (key == ModelColours.Hair && s.HairNote() is { } brows) notes.Add(brows);
            if (s.IsGrey(key)) notes.Add("This part is nearly grey, so saturation and hue change little.");
            if (n.Copies.Count > 0 && key is not (ModelColours.Eyes or ModelColours.Hair or ModelColours.Skin)) notes.Add("Outfit colours change the Kokiri tunic only. Goron and Zora tunics keep their colour.");
        }
        c.Panel.NoteText = string.Join(" ", notes);
    }

    /// Another model (or the same one, read again) is on screen.
    async Task ShowColours(CatalogView v, CatalogEntry e, PreviewModel? model, string path, ModTarget? mod)
    {
        var c = Colour(v);
        if (c.Shown is { } old && c.Before != null) ModelColours.Show(old.Model, c.Before);
        c.Load++;
        c.Turn++;
        c.Sheet = null; c.Native = null; c.Before = null;
        c.Shown = model == null ? null : (e, model, path, mod);
        c.Panel.Visible = false;
        await ReadColours(v);
    }

    async Task ReadColours(CatalogView v)
    {
        var c = Colour(v);
        if (c.Shown is not ({ } e, { } model, { } path, var mod) || c.Sheet != null || c.Reading == c.Load || c.Page is not { Visible: true }) return;
        int load = c.Reading = c.Load;
        var studio = _studio;
        try
        {
            var read = await Task.Run(() =>
            {
                var native = ModelColours.Trace(studio, mod?.Root, path, out _);
                if (native == null) return default;
                var sheet = ModelColours.Open(studio, mod?.Root, native);
                return (native, sheet, kept: mod == null ? null : ModelColours.Load(mod.Root).GetValueOrDefault(path));
            });
            if (load != c.Load || IsDisposed || read.sheet == null) return;
            c.Native = read.native; c.Sheet = read.sheet;
            c.Before = new(new(), [.. model.Materials.Select(m => (m.Name, new Dictionary<string, string>(m.Textures, StringComparer.Ordinal), m.EyeLook, m.ParamColor0))]);
            c.Saved = read.kept?.Choice.Copy() ?? new Choice();
            c.Last = c.Saved.Copy();
            c.History.Clear(); c.LastChange = 0;
            var groups = read.sheet.Groups().Select(g => new ColourPanel.Group(g.Key, g.Words)).ToList();
            c.Panel.Show(groups, c.Saved);
            c.Panel.Visible = groups.Count > 0;
            ColourButtons(c);
            ColourNote(c);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Log($"Colours of {e.DisplayName} couldn't be read: {ex.Message}");
        }
    }

    /// The preview with the panel's choice on it. Painted off the window's thread; while one is being painted, further
    /// slider ticks only ask for one more, with the newest choice.
    async Task PaintColours(CatalogView v)
    {
        var c = Colour(v);
        if (c.Painting) { c.Again = true; return; }
        c.Painting = true;
        try
        {
            do
            {
                c.Again = false;
                if (c.Sheet is not { } sheet || c.Shown is not { } shown) break;
                int load = c.Load, turn = ++c.Turn;
                var choice = c.Panel.Choice.Copy();
                var look = await Task.Run(() => ModelColours.Preview(sheet, choice, turn));
                if (load != c.Load || IsDisposed || v.Viewport is not { } vp) continue;
                if (vp.Model != shown.Model) { c.Panel.NoteText = "Set \"Play on\" back to this character to see the colours."; break; }
                if (vp.Textures is not ModelColours.Textures painted) vp.Textures = painted = new ModelColours.Textures(vp.Textures);
                painted.Painted = look.Pictures;
                ModelColours.Show(shown.Model, look);
                vp.ForgetTextures(n => n.Contains(ModelColours.PreviewMark, StringComparison.Ordinal));
            }
            while (c.Again);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            Log($"The colour preview failed: {ex.Message}");
        }
        finally { c.Painting = false; }
    }

    async Task SaveColours(CatalogView v)
    {
        var c = Colour(v);
        if (c.Shown is not { } shown || c.Native == null) return;
        var into = shown.Mod ?? await WorkingModOrAsk("Save colours", $"{shown.Entry.DisplayName} colours");
        if (into == null) return;
        await WriteColours(v, shown.Path, into, c.Panel.Choice.Copy(), c.Saved.Copy(), shown.Entry);
    }

    async Task WriteColours(CatalogView v, string path, ModTarget into, Choice choice, Choice before, CatalogEntry e)
    {
        var studio = _studio;
        ModelColours.Result? result = null;
        bool ok = await RunModWriteJob(into, "Save colours", "Saving colours", (cancel, progress, session) =>
        {
            // asked again of the mod written into: it may hold another model at this path
            if (ModelColours.Trace(studio, into.Root, path, out var why) is not { } native) { UI(() => Toast(Tone.Warn, why)); return false; }
            result = ModelColours.Write(studio, into, native, choice);
            return true;
        });
        if (!ok || result == null) return;
        ModFilesChanged();
        foreach (var note in result.Notes) Log(note);
        string added = result.Added.Count == 0 ? "" : " (" + string.Join(", ", result.Added.Select(a => $"{a.Key} {a.Value / 1048576.0:0.0} MB")) + ")";
        Toast(Tone.Good, $"Colours of {e.DisplayName} saved into {into.Name}{added} in {result.Seconds:0.0} s", [new ToastAction("Undo", () => _ = WriteColours(v, path, into, before, choice, e))]);
        if (v.Selected == e) await AfterWrite(() => ReloadShown(v), "reloading the preview", Log);
    }
}
