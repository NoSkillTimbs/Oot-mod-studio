using OotModStudio.Catalog;
using OotModStudio.Gui.Audio;
using OotModStudio.Gui.Guide;
using OotModStudio.Gui.Schedule;
using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Swap;
using OotModStudio.Sound.Audio;

namespace OotModStudio.Gui;

// The guide's lessons. A step is its words, the control it lights up, what puts the app there, and what the user does.
// "{mod}" in a step's words is the lesson's own mod.
public sealed partial class MainForm
{
    internal const string GuideLink = "Player_Adult", GuideDampe = "Npc_Hylia_MU_Dampe", GuideRuto = "Npc_Zora_ZU_Ruto_Adult",
                          GuideSword = "Weapon_Sword_Master", GuideShovel = "Npc_Equipment_011",
                          GuideMido = "Npc_Kokiri_Mido_Child", GuideMalon = "Npc_Hylia_Malon_Adult", GuideMidoLine = "Talk_03", GuideMalonModel = "Npc_Hylia_WN_Malon_Adult";

    internal IReadOnlyList<GuideLesson> LessonsFor(string tab) => tab switch
    {
        "Mods" => [ModsLesson(), InspectionLesson(fromTheWindow: false)],
        "Models" => [DampeLesson(), RutoLesson(), ItemsLesson(), ColourLesson()],
        "Characters" => [DampeLesson(), RutoLesson()],   // the old tab names (a lesson asked for by them)
        "Items" => [ItemsLesson()],
        "Audio" => [AudioLesson()],
        "Schedules" => [TourLesson(), MidoLesson(), DayLesson(), TradeLesson(), AnimLesson()],
        _ => [],
    };

    const string DumpMissing = "Your game dump isn’t set up yet. Choose it in Settings, then run this again.";

    string? CatalogMissing() => _studio.Vanilla == null ? DumpMissing : _catalog == null ? "The app is still reading the game’s characters. Run this again in a few seconds." : null;
    string? SchedulesMissing() => _studio.Vanilla == null ? DumpMissing : ScheduleEditsPending || _schedules?.Session.Pending.Count > 0 ? "You have changes here that aren’t saved. Save or undo them, then run this again." : null;

    // ------------------------------------------------------------------ Mods

    GuideLesson ModsLesson()
    {
        GuideSpot? Tiles(int n, bool power)
        {
            if (_modListView is not { } list) return null;
            var tiles = list.ShownRows.Take(n).ToList();
            if (tiles.Count == 0) return GuideSpot.Of(list);
            var column = tiles[0].Column;
            if (!power) return new(list, tiles.Select(t => t.Bounds).Aggregate(Rectangle.Union));
            var at = column.PointOf(tiles[0], ModTileColumn.TilePart.Power);
            int r = Metrics.L(column) * 3 / 4;
            return new(column, new Rectangle(at.X - r, at.Y - r, 2 * r, 2 * r));
        }
        void Mods() => ShowTab("Mods");
        int mods = 0, on = 0;
        return new("Mods", "Add and install a mod", "Power buttons, load order and the timer", "It shows how to add mods, turn them on and install them.",
        [
            new("Add your first mod", "Press **Add mod** and choose a mod you downloaded. It starts switched off.", () => GuideSpot.Of(_addModButton))
                { Enter = () => { Mods(); mods = _studio.Library.Mods.Count; }, Done = () => _studio.Library.Mods.Count > mods, Width = 440 },
            new("The power button", "Click it to turn a mod on or off. Lit tiles are on, dark tiles are off. Turning a mod off doesn’t delete it.", () => Tiles(1, true))
                { Enter = () => { Mods(); on = _studio.Library.Mods.Count(m => m.Enabled); }, Done = () => _studio.Library.Mods.Count(m => m.Enabled) != on },
            new("Two mods on at once", "Most mods work together. If two change the same file, they are combined when possible. If not, both show **⚠** and the lower number wins. Change that in **Load order**.", () => Tiles(2, false)) { Enter = Mods, Width = 470 },
            new("Why there’s a timer", "After you turn a mod on or off, the app waits 7 seconds before installing. Each click restarts the wait, so you can change several mods and install only once. The seconds count down in the **Install** button. Click it to install at once, or its **×** to stop the wait.",
                () => GuideSpot.Of(_installPill)) { Enter = Mods, Width = 470 },
            new("Install", "This button puts your changes in the game. The number is how many are waiting. When it says **✓ Up to date**, start the game.", () => GuideSpot.Of(_installPill)) { Enter = Mods },
        ])
        { Missing = () => _cfg.Targets.Any(t => t.Enabled) ? null : "No emulator is set up yet. Add one in Settings, then run this again." };
    }

    // ------------------------------------------------------------------ Characters and Items

    GuideSpot? RowOf(CatalogView v, string id) =>
        _catalog?.Get(id) is { } e && v.List.RectOf(e) is { } r ? new(v.List, r) : GuideSpot.Of(v.List);

    /// Shows the list with the entry in it.
    void Find(CatalogView v, string id, bool select)
    {
        ShowTab(v.Characters ? "Characters" : "Items");
        if (_catalog?.Get(id) is not { } e) return;
        // picking it and letting go opens its headings; a search finds it when a filter hides it
        if (!select && v.Selected?.Id != id) { v.List.SelectedTag = e; v.List.SelectedTag = null; }
        RevealInModels(e);
        FillModelsList();
        if (v.List.RectOf(e) == null) v.Search.Text = e.DisplayName;
        if (!select || v.Selected?.Id == id) return;
        _modelsTab.Filling = true;
        try { v.List.SelectedTag = e; } finally { _modelsTab.Filling = false; }
        _ = PickModel(e);
    }

    /// The swap page for that character or item, with the list instead of an old result.
    void SwapList(CatalogView v, string id)
    {
        Find(v, id, select: true);
        if (v.Characters) ShowCharactersSub("Swap model"); else ShowItemsSub("Swap model");
        if (v.Swap is { HasCard: true } p) p.BackToList();
    }

    /// The "make the swap" step: the source is picked for whoever skipped the step before, once the list has been read.
    GuideStep SwapStep(CatalogView v, string target, string source, string body)
    {
        bool pick = false;
        GuideSpot? Button()
        {
            if (v.Swap is not { } p) return null;
            if (pick && p.Sources.Items.FirstOrDefault(s => s.Entry.Id == source) is { } s) { pick = false; if (p.Sources.Selected == null) p.Sources.Selected = s; }
            return GuideSpot.Of(p.Primary);
        }
        return new("Make the swap", body, Button) { Enter = () => { SwapList(v, target); pick = true; }, Done = () => v.Swap?.HasCard == true, Width = 430 };
    }

    GuideStep TurnOnStep(CatalogView v) =>
        new("Turn it on", "Press **Turn on & install** to see it in game. The mod is called **{mod}**. To remove it, right-click it in **Mods** and choose **Delete**.",
            () => v.Swap is { HasCard: true } p ? GuideSpot.Of(p.CardHost) : null) { Instead = () => v.Swap?.HasCard == true ? null : NothingMade };

    const string NothingMade = "Nothing was made, because that step was skipped. Run this lesson again whenever you like.";

    GuideLesson DampeLesson() => new("Models", "Put Dampé on adult Link", "Your first model swap", "It puts Dampé on adult Link, in a test mod.",
    [
        new("Pick adult Link", "Click **Adult Link**. He is the one who changes.", () => RowOf(_chars, GuideLink))
            { Enter = () => Find(_chars, GuideLink, select: false), Done = () => _chars.Selected?.Id == GuideLink },
        new("Open Swap model", "Click **Swap model**. It lists everyone who can take his place.", () => GuideSpot.Of(_chars.RightTabs))
            { Enter = () => Find(_chars, GuideLink, select: true), Done = () => _chars.RightTabs?.Selected == 1 },
        new("Choose Dampé", "Turn off **Only good fits**: Dampé is shorter than Link. Then open **Graveyard** and click **Dampé**.", () => GuideSpot.Around(_chars.Swap?.OnlyGood, _chars.Swap?.Sources))
            { Enter = () => SwapList(_chars, GuideLink), Done = () => _chars.Swap?.Sources.Selected?.Entry.Id == GuideDampe, Width = 420 },
        SwapStep(_chars, GuideLink, GuideDampe, "Press this button. It builds Dampé into a new mod, which takes two to four minutes."),
        TurnOnStep(_chars),
    ])
    { Missing = CatalogMissing, Begin = () => NewGuideMod("Dampé") };

    GuideLesson ItemsLesson() => new("Models", "Turn the Master Sword into a shovel", "Your first item swap", "It turns the Master Sword into a shovel, in a test mod.",
    [
        new("Pick the Master Sword", "Click **Master Sword**. Next, you’ll choose **Dampé’s Shovel** on the right.", () => RowOf(_items, GuideSword))
            { Enter = () => Find(_items, GuideSword, select: false), Done = () => _items.Selected?.Id == GuideSword, Width = 430 },
        new("Choose the shovel", "Turn off **Only the same kind**: a shovel isn’t a sword. Then open **Item · NPC gear** and click **Dampé’s Shovel**.", () => GuideSpot.Around(_items.Swap?.OnlyGood, _items.Swap?.Sources))
            { Enter = () => SwapList(_items, GuideSword), Done = () => _items.Swap?.Sources.Selected?.Entry.Id == GuideShovel, Width = 430 },
        SwapStep(_items, GuideSword, GuideShovel, "Press this button. Only the looks change: it still hits like the Master Sword."),
        TurnOnStep(_items),
    ])
    { Missing = CatalogMissing, Begin = () => NewGuideMod("Shovel") };

    GuideLesson ColourLesson()
    {
        ColourPanel? Panel() => _charsView is { } v ? Colour(v).Panel : null;
        GuideSpot? On(Func<ColourPanel, GuideSpot?> what) => Panel() is { Visible: true } p ? what(p) : null;
        ModelColours.Choice? before = null;
        // the section is under the equipment: scrolled into sight once its colours have been read
        void Open()
        {
            Find(_chars, GuideMalonModel, select: true);
            ShowCharactersSub("Equipment");
            if (Panel() is { } p) for (Control? c = p.Parent; c != null; c = c.Parent) if (c is ScrollableControl { AutoScroll: true } page) { page.ScrollControlIntoView(p); break; }
        }
        const string saves = "**Save** writes the colours into **{mod}**, switched off. If one of your mods already changes Malon, they go into that one. What you don’t save is put back now.";
        return new("Models", "Change a character’s colours", "Eyes, hair, skin and clothes", "It shows how to recolour adult Malon with the sliders.",
        [
            new("Pick adult Malon", "Click **Adult Malon**. You can colour any of the game’s own characters.", () => RowOf(_chars, GuideMalonModel))
                { Enter = () => Find(_chars, GuideMalonModel, select: false), Done = () => _chars.Selected?.Id == GuideMalonModel },
            new("Open Equipment", "Click **Equipment**. The colours are at the bottom of it.", () => GuideSpot.Of(_chars.RightTabs))
                { Enter = () => Find(_chars, GuideMalonModel, select: true), Done = () => _chars.RightTabs?.Selected == 2 },
            new("Choose what to colour", "Pick a part here: eyes, hair, skin or a piece of clothing. The list has only what this character has. It takes a few seconds to appear.", () => On(p => GuideSpot.Of(p.Pick))) { Enter = Open, Width = 430 },
            new("Move a slider", "**Hue** changes the colour, **Saturation** how strong it is, **Brightness** how light. Skin has a slider of its own, with these under **More**. The preview follows, and you can type a number too.", () => On(p => p.SlidersSpot))
                { Enter = () => { Open(); before = Panel()?.Choice.Copy(); }, Done = () => before != null && Panel() is { } p && !p.Choice.Same(before), Width = 460 },
            new("Take it back", "**Undo** takes back the last change. **Reset part** gives this part the game’s own colour again, and the button beside it does so for all parts.", () => On(p => GuideSpot.Around(p.ResetPart, p.ResetAll, p.Undo))) { Enter = Open, Width = 440 },
            new("Save it", saves, () => On(p => GuideSpot.Of(p.SaveButton))) { Enter = Open, Width = 440 },
        ])
        {
            Missing = CatalogMissing, Begin = () => NewGuideMod("Colours"),
            End = () => { if (_charsView is { } v && Colour(v) is { Panel.Visible: true } c) c.Panel.Restore(c.Saved); },
        };
    }

    // ------------------------------------------------------------------ inspection mode

    /// The Gameplay window, while it is open.
    Form? GuideGameplay => _gameplayView is { IsDisposed: false } v ? v : null;

    /// <paramref name="fromTheWindow"/>: started in the Gameplay window, so it is open already.
    GuideLesson InspectionLesson(bool fromTheWindow)
    {
        const string again = "Click **Inspection** at the top to open the window again.";
        GuideStep In(string title, string body, GameplayView.Part part) => new(title, body, () => _gameplayView?.Spot(part)) { Window = () => GuideGameplay, Where = again, Width = 450 };
        List<GuideStep> steps =
        [
            In("Turn it on", "Click this switch. While it’s on, the app looks at the picture of your game and compares it with your mods. It never changes anything in the game.", GameplayView.Part.Switch) with
                { Done = () => _inspection.On },
            In("Play your game", "Start the game from its emulator and play as usual. On the left is the live picture. On the right is the same model in the preview, moving along when the app can follow it.", GameplayView.Part.Pictures),
            In("What looks wrong", "What the app finds is listed here, such as a stretched part. Pick one to read about it. **Try this fix** opens the import with a correction, **Show picture** opens the picture it was seen in, **Ignore** hides it.", GameplayView.Part.Found),
            In("Keep a picture", "Press **Keep this picture** to save what’s on screen. It’s listed under the model it shows, so you can compare it after a change.", GameplayView.Part.Keep),
            In("Turn it off", "Turn it off here when you’re done. The sign at the top of the app always says whether it’s on.", GameplayView.Part.Switch),
        ];
        if (!fromTheWindow)
            steps.Insert(0, new("Open the Gameplay window", "Click **Inspection**. It opens a window that watches your game while you play.", () => GuideSpot.Of(_inspectPill)) { Done = () => _gameplayView is { IsDisposed: false }, Width = 420 });
        return new("Mods", "Check your mods while you play", "Inspection mode", "It shows how the app watches your game for models that look wrong.", steps);
    }

    // ------------------------------------------------------------------ Blender and the import window

    /// An import window that isn't on screen (tests).
    [ThreadStatic] internal static ImportScreen? ImportScreenForTests;

    GuideLesson RutoLesson()
    {
        static ImportScreen? Screen() => ImportScreenForTests ?? Application.OpenForms.OfType<ImportScreen>().FirstOrDefault();
        const string again = "Press **From a 3D file…** and choose the file you exported.";
        string? exported = null;
        GuideStep Setting(string title, string body, ImportScreen.Part part) =>
            new(title, body, () => Screen()?.Spot(part))
            {
                Part = "Setting", Window = Screen, Where = again, Width = 480, Clear = () => Screen()?.Column,
                Enter = () => Screen()?.Reveal(part), When = () => Screen()?.Has(part) ?? true,
            };
        return new("Models", "Export and re-import adult Ruto", "Blender files and the import menu", "It exports adult Ruto for Blender and brings her back, in a test mod.",
        [
            new("Find adult Ruto", "Type **Ruto** here. Right-click adult Ruto and choose **Export to Blender (.glb)**…", () => GuideSpot.Of(_chars.Search))
                { Enter = () => { ShowTab("Characters"); exported = _lastGlb; }, Done = () => _lastGlb != exported },
            new("Bring her back", "You could change the file in Blender first. Press **From a 3D file…** and choose the file you just exported.", () => GuideSpot.Of(_chars.Swap?.FromFile))
                { Enter = () => SwapList(_chars, GuideRuto), Done = () => Screen() != null },
            new("The import window", "It fits your file onto a game character. Across the top: your file, who gets it, and the mod. The options are on the left. Next, I’ll explain each setting.", () => null)
                { Window = Screen, Where = again, Clear = () => Screen()?.Column },
            Setting("Who does it replace?", "The character in the game who gets this model. Change it to put the model on someone else. Leave it on Ruto here.", ImportScreen.Part.Replaces),
            Setting("Borrow materials and voice from", "The game character your file was made from. The model keeps that character’s textures and colour settings. Pick **Nothing** for a model made from scratch. Leave it on Ruto here.", ImportScreen.Part.MadeFrom),
            Setting("Quality", "How detailed the model is. Models are made of triangles: more look smoother, but are more work for the game. Pick a size here; **More options** has a slider for an exact number. Leave it on **Game-like** here: that’s as detailed as the game’s own Ruto.", ImportScreen.Part.Quality),
            Setting("Keep its own height", "On: a tall character stands taller than Link and a short one shorter. Off: it is exactly as tall as the character it replaces, ears and hats not counted. Leave it off here.", ImportScreen.Part.Height),
            Setting("Keep the game’s head", "Uses your model’s body but the game’s own face, so eyes and mouth still move. Turn it on if your file has no working face. Leave it off here: Ruto’s file already has one.", ImportScreen.Part.Head),
            Setting("Use the game’s skin weights", "Makes your model bend the way the game’s own one does, hair and cloth too. The app turns it on when your file is an edit of this character. Turn it off if you moved the model’s weights yourself. Leave it on here.", ImportScreen.Part.Weights),
            Setting("Keep the file’s vertex colours", "Colours painted straight onto the model. The game uses them to shade skin and hair, not as paint. Turn it on only if you painted that shading yourself. Leave it off here.", ImportScreen.Part.Colours),
            Setting("Nintendo 64 options", "Only for characters made for the Nintendo 64 game. The first uses the tunic colours their mod chose, instead of green, red and blue. The second stretches them to Link’s exact size, which changes how they look. Leave both off here.", ImportScreen.Part.N64),
            Setting("Replace Link’s voice", "Gives Link this character’s voice as well as the looks. Turn it off to keep his own.", ImportScreen.Part.Voice),
            Setting("Tunics", "For Link only. Picks what he wears in the Goron and Zora tunics, when your model came with other outfits or colours. **Show large** puts one in the preview.", ImportScreen.Part.Tunics),
            Setting("Watch the file", "With this on, the preview updates each time you save the file in Blender. **Rebuild** also updates the mod on each save, once you have built it. Leave both as they are here.", ImportScreen.Part.Watch),
            Setting("Parts", "The pieces of the model. Untick one to leave it out, like a hat. Pieces hidden in Blender start unticked. Leave them as they are here.", ImportScreen.Part.Parts),
            Setting("Materials", "Says where each piece gets its colours. **⚠** means none were found and it will be grey. **Use flat detail maps** removes the game’s fine surface pattern: try it if that pattern looks smeared. Leave it as it is here.", ImportScreen.Part.Materials),
            Setting("Bones", "Shows which bone of your file moves which part in game. There’s nothing to change here. If an arm or leg moves wrongly, look for it in this list, give its bone the game’s name in Blender, and save the file again.", ImportScreen.Part.Bones),
            Setting("Move a joint", "You can fix the skeleton here: drag a joint in the preview. The model keeps its shape, and every move bends from the new spot. **Undo** puts it back.", ImportScreen.Part.Joints),
            Setting("Checks", "Lists problems in the file, then plays the character’s moves and looks for stretching and parts poking through. **Show** points at one, **Try to correct** fixes it, **Ignore** hides it. You can build either way.", ImportScreen.Part.Checks),
            Setting("Test animation", "Pick a move and the model in the preview plays it. Drag the preview to turn the model. Try a few before you build.", ImportScreen.Part.Animation),
            Setting("Show the game’s own", "Switches the preview between your model and the character it replaces, to compare size and pose.", ImportScreen.Part.Compare),
            Setting("Undo", "Takes back your last change here: a switch, a part, a correction or a moved joint. **Ctrl+Z** does the same.", ImportScreen.Part.Undo),
            new("Build it", "Press **Save**. That’s a new mod for this lesson, switched off. If it’s grey, wait a moment: the model is still being fitted.", () => Screen()?.Spot(ImportScreen.Part.Build))
                { Window = Screen, Done = () => Screen()?.Result != null, Where = again, Clear = () => Screen()?.Column },
            new("Where it is", "Ruto is in **{mod}**, switched off. Close the import window, then turn the mod on in **Mods** to see her in game. To remove it, right-click it there and choose **Delete**.", () => null) { Window = Screen, Clear = () => Screen()?.Column, Instead = () => Screen()?.Result != null ? null : NothingMade },
        ])
        { Missing = CatalogMissing, Begin = () => NewGuideMod("Ruto") };
    }

    // ------------------------------------------------------------------ the animation import window

    /// An animation window that isn't on screen (tests).
    [ThreadStatic] internal static AnimImportForm? AnimScreenForTests;

    GuideLesson AnimLesson()
    {
        static AnimImportForm? Screen() => AnimScreenForTests ?? Application.OpenForms.OfType<AnimImportForm>().FirstOrDefault();
        const string again = "Press **Import animation…** to open the window again.";
        GuideStep In(string title, string body, AnimImportForm.Part part) =>
            new(title, body, () => Screen()?.Spot(part)) { Window = Screen, Where = again, Width = 470, Clear = () => Screen()?.Column };
        return new("Schedules", "Import an animation", "The animation window", "It gives adult Malon a move taken from a character, in a test mod.",
        [
            FindInSchedules("adult Malon", GuideMalon),
            new("Open the animation window", "Press **Import animation…**. It takes moves from a file made in another tool, or from a game character.", () => _schedules?.GuideImport)
                { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => Screen() != null },
            In("Across the top", "The animation, who it is for, what it plays instead of, and the mod it saves into. Click one to change it.", AnimImportForm.Part.Top),
            In("Pick an animation", "**Open a file…** takes FBX, glTF, DAE, Blender or .hkx. For this lesson, press **Take one from a game character…**, pick someone, then one of their moves.", AnimImportForm.Part.Column) with
                { Done = () => Screen()?.Now is AnimImportForm.Step.Move or AnimImportForm.Step.Options },
            In("What it replaces", "Choose the move of Malon’s that yours plays instead of. Or press **Add it as a new animation instead**.", AnimImportForm.Part.Column) with
                { Done = () => Screen()?.Now == AnimImportForm.Step.Options },
            In("Options", "**Repeat** plays it over and over. **Stay on the spot** stops it walking away. **Fix twisted arms and legs** helps when limbs look wrong.", AnimImportForm.Part.Column),
            In("Watch it", "The preview plays the result. Use **Pause** and the slider under it to look at one frame.", AnimImportForm.Part.Preview),
            In("Save it", "Press **Save**. It goes into **{mod}**, which stays switched off. Turn it on in **Mods** to see it in game.", AnimImportForm.Part.Save),
        ])
        { Missing = CatalogMissing, Begin = () => NewGuideMod("Animation") };
    }

    // ------------------------------------------------------------------ Audio

    GuideLesson AudioLesson()
    {
        AudioList? List() => _tabAudio?.Panel.List;
        int Row(Func<AudioList.Row, bool> which)
        {
            var rows = List()?.Rows;
            for (int i = 0; i < (rows?.Count ?? 0); i++) if (which(rows![i])) return i;
            return -1;
        }
        int First(AudioList.Kind kind) => Row(r => r.Kind == kind && r.Category == AudioCategory.Music);
        GuideSpot? Spot(AudioList.Kind kind, AudioList.Hit hit) => First(kind) is >= 0 and var i ? new(List()!, List()!.RectOf(i, hit)) : GuideSpot.Of(List());
        // Music open, with its first group
        void Open()
        {
            ShowTab("Audio");
            if (List() is not { } l || First(AudioList.Kind.Sound) >= 0 || First(AudioList.Kind.Category) < 0) return;
            if (First(AudioList.Kind.Group) < 0) l.Toggle(nameof(AudioCategory.Music));
            if (First(AudioList.Kind.Sound) < 0 && First(AudioList.Kind.Group) is >= 0 and var g) l.Toggle(l.Rows[g].Key);
        }
        return new("Audio", "Replace a piece of music", "Hear it, then pick another", "It plays another tune in place of one of the game’s, in a test mod.",
        [
            new("Open Music", "Click **Music**, then the first sound under it. Press ▶ to hear it, then pick another from its drop-down.", () => Spot(AudioList.Kind.Category, AudioList.Hit.Header))
                { Enter = () => ShowTab("Audio"), Done = () => List()?.Selected?.Category == AudioCategory.Music, Width = 440 },
            new("Hear it", "Press ▶ to hear the game’s own sound. The second ▶ plays what you put in its place.", () => Spot(AudioList.Kind.Sound, AudioList.Hit.None)) { Enter = Open, Width = 440 },
            new("Pick another", "Open this drop-down and choose another sound.", () => Spot(AudioList.Kind.Sound, AudioList.Hit.PickBox)) { Enter = Open, Done = () => AudioModel is { Dirty: true }, Width = 440 },
            new("Save it", "Press **Save**. That mod is switched off. Turn it on in **Mods** to hear it in game, or right-click it there and choose **Delete**.", () => GuideSpot.Of(_tabAudio?.Panel.ApplyNow)) { Enter = () => ShowTab("Audio"), Width = 440 },
        ])
        {
            Missing = () => _studio.Vanilla == null ? DumpMissing : AudioModel is { Dirty: true } ? "You have sound changes that aren’t saved. Save or reset them, then run this again." : null,
            Begin = () => NewGuideMod("Music"),
        };
    }

    // ------------------------------------------------------------------ Schedules

    /// Shows a character's Day (0) or Lines (1) page, reading the schedules first when they haven't been.
    async void ShowSchedule(string name, int page)
    {
        ShowTab("Schedules");
        if (_schedules is not { } p) return;
        if (p.GuideShown?.Name != name && !await p.ShowCharacter(name) || IsDisposed) return;
        if (p.GuidePage != SchedulePanel.SubPages[page]) p.ShowPage(page);
    }

    GuideStep FindInSchedules(string who, string name) =>
        new($"Find {who}", $"This list has everyone with a place in the game. I opened **{who}** for you.", () => _schedules?.GuideList) { Enter = () => ShowSchedule(name, 0) };

    GuideLesson TourLesson() => new("Schedules", "See what’s on this tab", "Timeline, conversations and lines", "It shows where everything is on this tab.",
    [
        FindInSchedules("adult Malon", GuideMalon),
        new("The timeline", "Each row is a day, and each piece on it is a step: where she is and what she does then. Some rows are for a later part of the story. Click a piece.", () => _schedules?.GuideTimeline)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.TimelineControl.SelectedKey != null, Width = 440 },
        new("What she says then", "Each card is a conversation, its lines in the order they are spoken. What she says the first time comes first, and mask talk has a part of its own. A flag with a **1** means a line plays only once in the whole game.", () => _schedules?.GuideCards)
            { Enter = () => ShowSchedule(GuideMalon, 0), Width = 460 },
        new("Change a line", "Click a line on a card and it opens here. Type over it: the box shows how it looks in the game.", () => _schedules?.GuideEditor) { Enter = () => ShowSchedule(GuideMalon, 0), Width = 430 },
        new("Every line at once", "**Lines** lists everything she says, sorted into everyday talk, quest steps, masks and more. Click it.", () => _schedules?.GuideTabs)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.GuidePage == "Lines" },
        new("Where she goes", "**Mapping** draws her day on the game’s own map. The numbers are the order she goes in, and the gold one is where she is now. Click it.", () => _schedules?.GuideTabs)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.GuidePage == "Mapping", Width = 440 },
        new("Storage", "Moves a step to another time or row, or keeps a copy of it for later. **New Location** puts the character somewhere else in the game.", () => _schedules?.GuideStorage)
            { Enter = () => ShowSchedule(GuideMalon, 0), Width = 430 },
        SaveStep(),
    ])
    { Missing = SchedulesMissing, Begin = () => NewGuideMod("Schedules") };

    GuideLesson MidoLesson()
    {
        bool pick = false;
        // the line is picked once the page has read the game's text
        GuideSpot? Editor()
        {
            if (_schedules is not { } p) return null;
            if (pick && p.DialoguePage.Loaded && p.DialoguePage.SelectLabel(GuideMidoLine)) pick = false;
            return GuideSpot.Around(p.DialoguePage.EditorBox, p.DialoguePage.BoxPreview);
        }
        bool Saved() => _guideMod is { } m && Directory.Exists(Path.Combine(m.Folder, "romfs")) && Directory.EnumerateFiles(Path.Combine(m.Folder, "romfs"), "*", SearchOption.AllDirectories).Any();
        return new("Schedules", "Change what Mido says", "Dialogue text", "",
        [
            FindInSchedules("Mido", GuideMido),
            new("Open his lines", "Click **Lines** to see everything he says.", () => _schedules?.GuideTabs)
                { Enter = () => ShowSchedule(GuideMido, 0), Done = () => _schedules?.GuidePage == "Lines" },
            new("Change what Mido says", "This is Mido blocking the way until you have a sword and shield. Type something new and watch it appear below, then press **Save** at the top.", Editor)
                { Enter = () => { pick = true; ShowSchedule(GuideMido, 1); }, Done = Saved, Width = 430 },
            new("Where it is", "Your words are in **{mod}**, switched off. Turn it on in **Mods** to read them in game. To remove it, right-click it there and choose **Delete**.", () => Saved() ? _schedules?.GuideTabs : null) { Width = 430, Instead = () => Saved() ? null : NothingMade },
        ])
        {
            Missing = SchedulesMissing,
            Begin = () => { NewGuideMod("Mido"); if (_schedules is { } p && _guideMod is { } m) p.DialoguePage.SaveInstead = m.Folder; },
        };
    }

    GuideStep SaveStep() =>
        new("Save", "When you have changes to keep, **Save** puts them into **{mod}**, switched off. Turn that on in **Mods** to see it in game, or right-click it there and choose **Delete**. What you don’t save is undone now.", () => _schedules?.GuideSave)
            { Enter = () => ShowSchedule(GuideMalon, 0), Width = 470 };

    GuideLesson DayLesson() => new("Schedules", "Edit the timeline", "Where someone is, and when", "",
    [
        FindInSchedules("adult Malon", GuideMalon),
        new("Move a piece of Malon’s day", "Drag this piece to another time. To undo it, press **Undo**.", () => _schedules?.GuidePiece)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.Session.Pending.Count > 0 },
        new("Undo", "Press **Undo** and the piece goes back.", () => _schedules?.GuideUndo)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.Session.Pending.Count == 0 },
        new("Add a step", "Double-click the timeline where the step should start, or click its **+**. Choose what plays and until when, then press **Add step**.", () => _schedules?.GuidePiece)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.Session.Pending.Count > 0, Width = 430 },
        new("Pick a step", "Click a piece to see what it does.", () => _schedules?.GuidePiece)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.TimelineControl.SelectedKey != null },
        new("Change what she does", "**Change animation…** picks something else to play in this step, or imports one. **Change place…** shows where she stands and moves her.", () => _schedules?.GuideStep)
            { Enter = () => ShowSchedule(GuideMalon, 0), Width = 430 },
        SaveStep(),
    ])
    { Missing = SchedulesMissing, Begin = () => NewGuideMod("Malon’s day") };

    GuideLesson TradeLesson() => new("Schedules", "Swap two characters", "They trade places and days", "",
    [
        FindInSchedules("adult Malon", GuideMalon),
        new("Trade places", "Press **Swap schedule…** and choose who Malon trades with. Each goes where the other would be.", () => _schedules?.GuideSwap)
            { Enter = () => ShowSchedule(GuideMalon, 0), Done = () => _schedules?.Session.Pending.Count > 0 },
        new("See both days", "The other one’s day shows under Malon’s. Press **Undo** to trade back.", () => _schedules?.GuideUndo) { Enter = () => ShowSchedule(GuideMalon, 0) },
        SaveStep(),
    ])
    { Missing = SchedulesMissing, Begin = () => NewGuideMod("Trade") };
}
