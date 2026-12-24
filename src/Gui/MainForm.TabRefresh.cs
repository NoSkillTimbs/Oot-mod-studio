using OotModStudio.Gui.Shell2;

namespace OotModStudio.Gui;

// OWNER: main window shell (UI refresh)
/// The top bar's Refresh pill, at the left end, before the where-you-are line. Shown on every tab
/// but Files (whose Models and Workshop pages have their own Refresh buttons); F5 does the same on the same tabs. Each
/// tab reloads what it shows from disk: <see cref="RefreshTipFor"/> says what.
public sealed partial class MainForm
{
    StatusPill? _refreshPill;

    /// The tabs refreshed, in order (tests count them; a few entries a session, from clicks and F5 only).
    internal readonly List<string> TabRefreshesForTests = [];

    /// What Refresh reloads on <paramref name="tab"/> (its tooltip); null: that tab has no Refresh (Files).
    internal static string? RefreshTipFor(string? tab) => tab switch
    {
        "Mods" => "Reload the mod list from disk (F5)",
        "Models" => "Reload the mod library and the model list from disk; a changed game dump is read again (F5)",
        "Characters" => "Reload the mod library and the character list from disk; a changed game dump is read again (F5)",
        "Items" => "Reload the mod library and the item list from disk; a changed game dump is read again (F5)",
        "Audio" => "Reload the working mod's sounds from disk (F5)",
        "Schedules" => "Read the schedules and the in-game text again for the working mod (unsaved edits are kept) (F5)",
        "Settings" => "Check the game dump, emulators, install folders and tools again (F5)",
        _ => null,
    };

    /// Makes the Refresh pill and puts it at the left end of <paramref name="bar"/>: a pill like the others (1.75 lines,
    /// the Info tone's gold rim).
    internal static StatusPill AddRefreshPill(ContextBar bar, Font font)
    {
        var pill = new StatusPill { Font = font, AutoSize = true, Tone = Tone.Info, Text = "↻ Refresh" };
        pill.AccessibleName = "Refresh";   // (after Text: the pill names itself after its text)
        bar.AddLeftFirst(pill);
        return pill;
    }

    /// Called once the header's tabs exist (InitNav): the pill follows the tab shown, F5 refreshes.
    void InitTabRefresh(HeadlessTabs tabs)
    {
        if (_refreshPill != null) return;
        var pill = _refreshPill = AddRefreshPill(_contextBar, Font);
        pill.Click += (_, _) => RefreshShownTab();
        tabs.SelectedIndexChanged += (_, _) => SyncRefreshPill();
        tabs.HandleCreated += (_, _) => SyncRefreshPill();
        AddShortcut(Keys.F5, RefreshShownTab);
        OnTheme(pill.Invalidate);
        InitFreshness(tabs);   // and each tab follows changes by itself (MainForm.Freshness.cs)
        SyncRefreshPill();
    }

    /// The tab shown. Before the tabs' handle exists TabControl says none is selected (-1) though the first one shows,
    /// and it raises no SelectedIndexChanged when that becomes 0: the first page counts then.
    string? ShownTabName => _tabs is not { } t ? null : (t.SelectedTab ?? (t.TabPages.Count > 0 ? t.TabPages[0] : null))?.Text;

    /// Shown, with this tab's tooltip, on every tab but Files. The bar lays out the shown controls only, so on Files
    /// the breadcrumb starts the row (no gap); the right-hand pills never move.
    void SyncRefreshPill()
    {
        if (_refreshPill is not { IsDisposed: false } pill) return;
        string? tip = RefreshTipFor(ShownTabName);
        pill.Visible = tip != null;
        if (tip != null) { Ui.Tip(pill, tip); pill.AccessibleDescription = tip; }
        _contextBar.PerformLayout();
    }

    /// Refresh / F5: the shown tab's own reload. Nothing on Files.
    void RefreshShownTab()
    {
        string? tab = ShownTabName;
        if (IsDisposed || RefreshTipFor(tab) == null) return;
        TabRefreshesForTests.Add(tab!);
        switch (tab)
        {
            case "Mods": RefreshLibraryFromDisk(); break;
            case "Models": _ = RefreshCatalogTab(_modelsTab.Shown ?? _charsView); break;
            case "Characters": _ = RefreshCatalogTab(_charsView); break;
            case "Items": _ = RefreshCatalogTab(_itemsView); break;
            case "Audio": _ = RefreshAudioTab(); break;
            case "Schedules": RefreshSchedulesTab(); break;
            case "Settings": RefreshSettingsTab(); break;
        }
    }

    /// Characters / Items: the library read again (mods changed outside: the gold "changed by" marks and the swap
    /// sources follow), the catalog read again when the dump changed (or retried after a failed read), and the list
    /// filled again keeping the group, the search and the selection.
    async Task RefreshCatalogTab(CatalogView? view)
    {
        try { _studio.Library.Reload(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log("Refresh: the mod library couldn't be read: " + e.Message); }
        RefreshMods();
        await EnsureCatalog();
        if (IsDisposed || _catalog == null || view == null) return;
        FillCatalogList(view);
        Log($"Models: refreshed ({_studio.Library.Mods.Count} mods)");
    }

    /// Audio: the working mod's sound choices read again from its folder (the game's sound catalog stays: it is the
    /// dump's, read again when the dump changes). Unsaved picks are never dropped.
    async Task RefreshAudioTab()
    {
        if (AudioModel is { Dirty: true })
        {
            Toast(Tone.Info, "You have sound changes that aren't applied: apply or undo them, then Refresh reads the mod again.");
            await LoadAudio();
            return;
        }
        if (AudioModel != null) SetAudioModel(null, "Reading the sounds again…");
        await LoadAudio();
    }

    /// Schedules: read when not read yet; otherwise the schedules follow the working mod (unsaved edits kept) and the
    /// Lines page's "in the game" text is read again.
    void RefreshSchedulesTab()
    {
        if (_schedules is not { IsDisposed: false } p) return;
        if (!p.Session.Loaded) { _ = p.LoadAll(); return; }
        p.WorkingModChanged();
        p.DialoguePage.TextChangedOutside(null, null);
    }

    /// Settings: the dump, the emulator targets, the other games' install folders and the readiness checklist looked
    /// at again (no drive walk: that is "Look for emulators and PC ports again").
    void RefreshSettingsTab()
    {
        RefreshSettings();
        RefreshTargets();
        RefreshModeTargets();
        RefreshReadiness(force: true);
        SetInstallStatus(InstallStatusNow());
    }
}
