using OotModStudio.Gui.Shell2;
using OotModStudio.Import.Source.N64;

namespace OotModStudio.Gui;

/// ModLoader64 .pak files dropped or opened: the play-as model inside is unpacked (the user picks one when there are
/// several) and goes through the import like a .zobj.
public sealed partial class MainForm
{
    /// The .zobj unpacked from <paramref name="pak"/>; null when the user cancelled or it holds nothing to import (said).
    async Task<string?> UnpackPakModel(string pak)
    {
        string name = Path.GetFileName(pak);
        Ml64Pak p;
        try { p = await Task.Run(() => Ml64Pak.Open(pak)); }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { Log($"Couldn't read {name}: {e.Message}"); Toast(Tone.Bad, $"Couldn't read {name}: {e.Message}"); return null; }
        if (p.Models.Count == 0)
        {
            string why = p.Entries.Any(e => e.Extension == ".bin") ? " (its .bin files are emote animations)" : "";
            Log($"{name} holds no model (.zobj) to import{why}.");
            Toast(Tone.Warn, $"{name} holds no model to import{why}.");
            return null;
        }
        var pick = PakModelPicker.Pick(this, p);
        if (pick == null) return null;
        try
        {
            string file = await Task.Run(() => p.Extract(pick, Ml64Pak.CacheFolder(pak)));
            Log($"Unpacked {pick.Inner} from {name}{(p.Models.Count > 1 ? $" (1 of its {p.Models.Count} models)" : "")}.");
            return file;
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        { Log($"Couldn't unpack {pick.Inner} from {name}: {e.Message}"); Toast(Tone.Bad, $"Couldn't unpack {pick.Inner} from {name}: {e.Message}"); return null; }
    }
}
