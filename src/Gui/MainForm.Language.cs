namespace OotModStudio.Gui;

// The language setting (1.5.4): a button right of the brand in the banner lists every language the game was released
// in; picking one translates the app (Loc.cs) and is saved. The title "OoT Mod Studio" is never translated.
public sealed partial class MainForm
{
    LanguageButton? _languageButton;

    void InitLanguage(HeaderTabs header)
    {
        var button = _languageButton = new LanguageButton { Font = Theme.UiFont(9f) };
        button.Fit();
        button.LanguagePicked += code =>
        {
            Loc.Set(code);
            _cfg.Language = code == "en" ? null : code;
            _cfg.Save();
        };
        // the sections' names change width with the language: the banner lays them out again
        Loc.Changed += () => { header.PerformLayout(); header.Invalidate(); };
        header.Language = button;
    }
}
