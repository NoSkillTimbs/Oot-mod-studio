using System.Globalization;
using System.Text;
using OotModStudio.Mods;

namespace OotModStudio.Import.Swap;

/// What a player swap (adult) does for the Goron and Zora tunics (<see cref="PlayerTunics"/>): which parts of the
/// character take the worn tunic's colour, and which colour. One value, kept in the swap's build record
/// (<see cref="SwapChoices.Tunics"/>, as <see cref="Text"/>) so a re-swap, a Rebuild and a restore keep it.
///
///  * <see cref="Off"/>: no tunic copies; all three tunics show her own look (the tunics' ModelInfo still name her model,
///    so Link's tunic isn't drawn over her).
///  * <see cref="Materials"/>: the materials whose albedo textures take the colour; null = automatic (her clothing,
///    mainly torso and skirt: shoes and trousers only when named here).
///  * <see cref="Accent"/>: the "accent" (the saturated, not skin-toned markings of her body and fins: Ruto's blue) takes
///    the colour; null = automatic (on when she has almost no clothing, and on every Zora).
///  * <see cref="Eyes"/>: her irises take the colour too (off by default).
///  * <see cref="KokiriTint"/>: the Kokiri tunic turns her clothes green too; null = automatic (only when they are
///    already the Goron or Zora tunic's colour, so the three looks tell apart); off, she keeps her own look in it.
///  * <see cref="GoronHue"/> / <see cref="ZoraHue"/> / <see cref="KokiriHue"/>: the tunic colours (degrees); null = Link's
///    own tunic texture's colour from the game.
public sealed record TunicChoice
{
    public bool Off { get; init; }
    public IReadOnlyList<string>? Materials { get; init; }
    public bool? Accent { get; init; }
    public bool Eyes { get; init; }
    public bool? KokiriTint { get; init; }
    public double? GoronHue { get; init; }
    public double? ZoraHue { get; init; }
    public double? KokiriHue { get; init; }

    public static TunicChoice Default { get; } = new();
    public bool IsDefault => Equals(Default);

    public double? HueFor(string variant) => variant switch { "Goron" => GoronHue, "Zora" => ZoraHue, "Kokiri" => KokiriHue, _ => null };

    /// value-equality with the material list compared by content
    public bool Equals(TunicChoice? o) => o is not null && Off == o.Off && Accent == o.Accent && Eyes == o.Eyes && KokiriTint == o.KokiriTint
        && GoronHue == o.GoronHue && ZoraHue == o.ZoraHue && KokiriHue == o.KokiriHue
        && (Materials == null ? o.Materials == null : o.Materials != null && Materials.SequenceEqual(o.Materials, StringComparer.Ordinal));
    public override int GetHashCode() => HashCode.Combine(Off, Accent, Eyes, KokiriTint, GoronHue, ZoraHue, KokiriHue, Materials == null ? 0 : string.Join(",", Materials).GetHashCode());

    /// The choice as one line ("auto" for the default): the record's and the plan memory's form.
    public string Text
    {
        get
        {
            if (Off) return "off";
            var parts = new List<string>();
            if (Materials != null) parts.Add("materials=" + string.Join(",", Materials));
            if (Accent != null) parts.Add("accent=" + (Accent.Value ? "on" : "off"));
            if (Eyes) parts.Add("eyes=on");
            if (KokiriTint != null) parts.Add("kokiri=" + (KokiriTint.Value ? "on" : "off"));
            foreach (var (v, h) in new[] { ("goron", GoronHue), ("zora", ZoraHue), ("kokiri-hue", KokiriHue) })
                if (h is { } x) parts.Add($"{v}={x.ToString("0.#", CultureInfo.InvariantCulture)}");
            return parts.Count == 0 ? "auto" : string.Join(";", parts);
        }
    }

    /// <see cref="Text"/> read back (unknown parts are ignored; null or empty: the default).
    public static TunicChoice Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim() == "auto") return Default;
        if (text.Trim() == "off") return new TunicChoice { Off = true };
        var c = new TunicChoice();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.IndexOf('=');
            if (eq <= 0) continue;
            string k = part[..eq].Trim().ToLowerInvariant(), v = part[(eq + 1)..].Trim();
            static bool On(string s) => s.ToLowerInvariant() is "on" or "true" or "yes" or "1";
            static double? Hue(string s) => double.TryParse(s.TrimStart('#'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? ((d % 360) + 360) % 360 : null;
            c = k switch
            {
                "materials" => c with { Materials = v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() },
                "accent" => c with { Accent = v.ToLowerInvariant() == "auto" ? null : On(v) },
                "eyes" => c with { Eyes = On(v) },
                "kokiri" => c with { KokiriTint = v.ToLowerInvariant() == "auto" ? null : On(v) },
                "goron" => c with { GoronHue = Hue(v) },
                "zora" => c with { ZoraHue = Hue(v) },
                "kokiri-hue" => c with { KokiriHue = Hue(v) },
                _ => c,
            };
        }
        return c;
    }

    /// The command line's tunic flags (each one found is removed from <paramref name="args"/>); null when none was given
    /// (the swap then keeps what the mod's record says, else the default).
    ///   --tunic-off                      no tunic colours (all tunics show her own look)
    ///   --tunic-materials Mt_Cloth,Mt_Pants   these materials take the colour (instead of the automatic choice)
    ///   --tunic-accent on|off|auto       the body/fin accent takes the colour (auto: when she has almost no clothing, and on every Zora)
    ///   --tunic-eyes                     her irises take the colour too
    ///   --tunic-kokiri-tint              the Kokiri tunic tints her too (green), whatever her colours
    ///   --tunic-kokiri-own               she keeps her own look in the Kokiri tunic, whatever her colours
    ///   --tunic-hue goron=12,zora=230,kokiri=120   the tunic colours in degrees
    ///   --tunic "<Text>"                 the whole choice in the record's form
    public static TunicChoice? FromArgs(IList<string> args)
    {
        TunicChoice? c = null;
        TunicChoice C() => c ??= new TunicChoice();
        string? Value(string flag)
        {
            int i = args.IndexOf(flag);
            if (i < 0) return null;
            string? v = i + 1 < args.Count ? args[i + 1] : null;
            args.RemoveAt(i);
            if (v != null) args.RemoveAt(i);
            return v ?? "";
        }
        if (Value("--tunic") is { } whole) c = Parse(whole);
        if (args.Remove("--tunic-off")) c = C() with { Off = true };
        if (Value("--tunic-materials") is { } m) c = C() with { Materials = m.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() };
        if (Value("--tunic-accent") is { } a) c = C() with { Accent = a.ToLowerInvariant() switch { "on" => true, "off" => false, _ => null } };
        if (args.Remove("--tunic-eyes")) c = C() with { Eyes = true };
        if (args.Remove("--tunic-kokiri-tint")) c = C() with { KokiriTint = true };
        if (args.Remove("--tunic-kokiri-own")) c = C() with { KokiriTint = false };
        if (Value("--tunic-hue") is { } h)
        {
            var p = Parse(string.Join(";", h.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().StartsWith("kokiri=", StringComparison.OrdinalIgnoreCase) ? "kokiri-hue=" + x.Trim()[7..] : x)));
            c = C() with { GoronHue = p.GoronHue ?? C().GoronHue, ZoraHue = p.ZoraHue ?? C().ZoraHue, KokiriHue = p.KokiriHue ?? C().KokiriHue };
        }
        return c;
    }

    public const string Help = "[--tunic-off] [--tunic-materials <material,...>] [--tunic-accent on|off|auto] [--tunic-eyes] [--tunic-kokiri-tint|--tunic-kokiri-own] [--tunic-hue goron=<deg>,zora=<deg>,kokiri=<deg>]";

    /// The choice the mod's build record keeps for the swap of <paramref name="sourceActor"/> onto
    /// <paramref name="targetActor"/> (null: none recorded).
    public static TunicChoice? Recorded(string? modRoot, string targetActor, string sourceActor)
    {
        if (modRoot == null || !ModelSwap.IsPlayer(targetActor)) return null;
        try
        {
            foreach (var (model, entry) in BuildRecords.ForMod(modRoot))
                if (entry.Build is { Fit: SwapBuild.FitWord, Swap: { } w } && w.SourceActor == sourceActor && SwapBuild.TargetOf(model) == targetActor && w.Tunics != null)
                    return Parse(w.Tunics);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { }
        return null;
    }
}
