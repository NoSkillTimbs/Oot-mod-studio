using OotModStudio.Workspace;

namespace OotModStudio.Gui.Guide;

/// What the guide remembers in the app's settings: the tabs it offered its lessons on, those a lesson was run on, and
/// those whose pill skips its question.
public sealed class GuideMemory(StudioConfig cfg)
{
    /// The tabs with lessons. Files and Settings have none.
    public static readonly string[] Tabs = ["Mods", "Characters", "Items", "Audio", "Schedules"];

    public static bool Has(string? tab) => tab != null && Tabs.Contains(tab);

    /// The first visit's offer is still to come on this tab.
    public bool ShouldOffer(string? tab) => Has(tab) && !cfg.GuideAsked.Contains(tab!);

    /// Offered once, whatever the answer.
    public void Offered(string tab) => Add(cfg.GuideAsked, tab);

    public bool WasRun(string tab) => cfg.GuideRun.Contains(tab);
    public void Ran(string tab) => Add(cfg.GuideRun, tab);

    /// The pill asks before it runs the guide.
    public bool Asks(string tab) => !cfg.GuideNoQuestion.Contains(tab);

    /// The question's answer: its tick counts only with "Run it".
    public void Answered(string tab, bool run, bool ticked) { if (run && ticked) Add(cfg.GuideNoQuestion, tab); }

    /// Settings: every question again.
    public void AskAgain()
    {
        cfg.GuideNoQuestion.Clear();
        cfg.Save();
    }

    void Add(List<string> list, string tab)
    {
        if (list.Contains(tab)) return;
        list.Add(tab);
        cfg.Save();
    }
}
