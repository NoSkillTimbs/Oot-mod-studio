using System.Text.RegularExpressions;

namespace OotModStudio.Dialogue;

/// A flow made by <see cref="EventFlowWriter"/>: its name, the plain (uncompressed) BFEVFL bytes, and the
/// flows it calls as subflows — what its row of RSDB/GameAnalyzedEventInfo lists as "SubFlowList".
public sealed record GeneratedFlow(string Name, byte[] Plain, IReadOnlyList<string> SubFlowList);

public static partial class EventFlowWriter
{

    /// The actor that stands for whoever started the event (the NPC the player talked to).
    public const string EventStarter = "Npc_EventStarter";

    /// The SubFlowList of a flow whose talk starts with InitTalk:InitTalk and calls nothing else: InitTalk itself and
    /// what it calls in turn. The game's rows for such talks (Npc_Hylia_Talon_Child_SecondTime_D_T, Npc_Talk_Base,
    /// OnPlayerTalkBase, Npc_Zora_Ruto_Child_001_DC0_TT) list exactly this.
    public static readonly IReadOnlyList<string> InitTalkSubFlows = ["Common_Camera_Pln", "InitTalk", "NaviEventCommon"];

    static readonly Regex MessageIdPattern = new("^[A-Za-z]+Msg/[A-Za-z0-9_]+:[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);
    static readonly Regex NamePattern = new("^[A-Za-z0-9_]+$", RegexOptions.CultureInvariant);

    /// The EventTalk parameters the game uses most, in its most common order, saying <paramref name="messageId"/>.
    static Dictionary<string, object?> TalkParams(string messageId) => new(StringComparer.Ordinal)
    {
        ["IsWaitEnd"] = true, ["IsCloseDialog"] = true, ["EndDialogOption"] = 0, ["ASName"] = "", ["IsAnimeDriven"] = false,
        ["IsPlayASAllSlot"] = false, ["ChoiceNumber"] = 0, ["ChoiceLabel1"] = 0, ["ChoiceLabel2"] = 0, ["ChoiceLabel3"] = 0,
        ["ChoiceLabel4"] = 0, ["ChoiceDefaultNo"] = 0, ["ChoiceCancelNo"] = 0, ["IsNotBecomeSpeaker"] = false,
        ["ChangeMstxtForActor"] = false, ["IsAnonymous"] = false, ["NotPlayLipSyncAnim"] = false, ["IsOverrideStyle"] = false,
        ["OverrideStyle"] = 0, ["IsNotOpenIfSkipedMostRecent"] = false, ["MessageId"] = messageId, ["MaintainPerformanceState"] = 0,
    };

    const string NotUsed = "使用しない";       // "not used": the game's value for the event model / AS settings

    static Dictionary<string, object?> NpcParams() => new(StringComparer.Ordinal)
    {
        ["EventMemberCreateMethod"] = 0, ["IsBindNearestActor"] = false, ["IsGrounding"] = false, ["IsWorld"] = false,
        ["UseEventModelAnime"] = NotUsed, ["UseEventAS"] = NotUsed,
    };

    static Dictionary<string, object?> StarterParams()
    {
        var p = NpcParams();
        p["ExceptionalBindType"] = 1;
        return p;
    }
}
