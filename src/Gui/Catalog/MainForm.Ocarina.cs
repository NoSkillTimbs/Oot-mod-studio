using System.Numerics;
using OotModStudio.Catalog;
using OotModStudio.Import.Swap;
using OotModStudio.Mods;
using OotModStudio.Preview;

namespace OotModStudio.Gui;

/// Characters › Equipment › Ocarina: the ocarina as it is held while it is played. Picking one plays Link's playing clip
/// on the shown character with the ocarina in the grip, and the Position section moves and turns it there
/// (<see cref="OcarinaHold.Point"/>): only the clips it is played in change, so the sword's grip on the same hand stays.
public sealed partial class MainForm
{
    static readonly (string Actor, string Words)[] Ocarinas = [("Item_Ocarina_Fairy", "Fairy Ocarina"), ("Item_Ocarina_Time", "Ocarina of Time")];

    static void FillOcarina(CatalogView v)
    {
        var had = (v.Ocarina.SelectedItem as EquipItem)?.Id;
        v.Ocarina.Items.Clear();
        v.Ocarina.Items.Add(new EquipItem("", "None"));
        foreach (var (actor, words) in Ocarinas) v.Ocarina.Items.Add(new EquipItem(actor, words + " (playing)"));
        v.Ocarina.SelectedItem = v.Ocarina.Items.Cast<EquipItem>().FirstOrDefault(x => x.Id == had) ?? v.Ocarina.Items[0];
    }

    static bool OcarinaPicked(CatalogView v) => v.Ocarina.SelectedItem is EquipItem { Id.Length: > 0 };

    /// Plays the clip the ocarina is held in, unless one of them plays already. The list can't pick it while a search or
    /// the stretch filter hides it, or before its page was ever opened: it is played without the list then.
    async Task ShowOcarinaClip(CatalogView v)
    {
        if (!OcarinaPicked(v) || _catalog == null || v.Selected == null || IsOcarinaClip(v.Player.Current?.Clip.Name)) return;
        if (_catalog.ArchivesFor(v.Selected).SelectMany(a => a.Clips.Select(c => new ClipRef(a, c))).FirstOrDefault(c => OcarinaHold.IsPlayed(c.Clip.Name)) is not { } clip) return;
        v.Clips.Select(c => c == clip);
        if (v.Clips.Selected != clip) await v.Player.Play(clip, v.UseMods);
    }

    static bool IsOcarinaClip(string? name) => name?.StartsWith("Ocarina_", StringComparison.Ordinal) == true;

    /// The picked ocarina in the grip, as the clips have it; null: none picked, or it can't be shown (said in the notes).
    async Task<LiveAttachment?> OcarinaAttached(CatalogView v, PreviewModel target, string user, List<string> notes)
    {
        if ((v.Ocarina.SelectedItem as EquipItem)?.Id is not { Length: > 0 } id) return null;
        if (target.Bone(OcarinaHold.Grip) < 0) { notes.Add("This character has no hand grip to hold an ocarina."); return null; }
        var loaded = await Task.Run(() =>
        {
            byte[]? Game(string p) => ModdedRomfs.ReadGame(_studio, p)?.Plain;
            return (Model: Game(ResourcePaths.Model(id, id)) is { } b ? PreviewModelLoader.Load(b, id) : null, Hold: OcarinaHold.PlayedGrip(user, Game));
        });
        if (loaded.Model == null || loaded.Hold is not { } hold) { notes.Add("The ocarina isn't in the game dump."); return null; }
        // a mod's clips have the saved place already: it is taken back off, so the edit isn't added to it
        var p = Pos(v); var had = Matrix4x4.Identity;
        if (v.UseMods && EquipHolder(v, user) != null) Matrix4x4.Invert(OcarinaHold.Shift(p.Saved.GetValueOrDefault(OcarinaHold.Point), p.SavedTurns.GetValueOrDefault(OcarinaHold.Point), hold.Grip), out had);
        if (!IsOcarinaClip(v.Player.Current?.Clip.Name)) notes.Add("The ocarina's place shows in the animations it is played in (search Ocarina).");
        return new LiveAttachment(new Attachment { Model = loaded.Model, TargetBone = OcarinaHold.Grip, Offset = Matrix4x4.Identity }, Matrix4x4.Identity, had, hold.Grip, OcarinaHold.Point);
    }

    /// The ocarina's place in the grip with the edit: Pre takes off what the shown clips have, Inv is the grip while playing.
    static Matrix4x4 OcarinaOffset(LiveAttachment l, Vector3 move, Vector3 turn) => OcarinaHold.Shift(move, turn, l.Inv) * l.Pre;
}
