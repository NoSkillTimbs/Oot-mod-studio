using OotModStudio.Dialogue;
using OotModStudio.Mods;
using OotModStudio.Schedule;

namespace OotModStudio.Gui.Schedule;

/// The app's adapters for the Schedules tab's pending changes (<see cref="PendingChanges"/>, D3): the mod write runs in
/// the app's write session (installs and the install check wait for it; <see cref="WorkingModWrite.InSession{T}"/>), and
/// the window says why one can't start now (a swap is writing).
sealed class TabModWrite(Studio studio, Func<string?> refusal) : IModWriteSession
{
    public string? Refusal => refusal();

    public T Run<T>(ModTarget? mod, string what, Func<Action, T> write) =>
        WorkingModWrite.InSession(studio, mod, what, session => write(session.Fail));
}

/// The text layer's save is the Talk page's (it asks about lines that run off the box in its own row, and says what
/// came of it there); its result in the one set of words every saving place uses (<see cref="DialogueWriteResult.Sentence"/>).
sealed class TalkTextLayer(DialoguePanel talk) : ITextLayerSave
{
    public TextSaveOutcome Save()
    {
        var r = talk.SaveToLayer();
        var state = r switch
        {
            DialogueWriteResult.Written => TextSaveState.Saved,
            DialogueWriteResult.NeedsAnswer => TextSaveState.WaitsForAnswer,
            DialogueWriteResult.Refused => TextSaveState.Refused,
            _ => TextSaveState.Nothing,
        };
        return new TextSaveOutcome(state, r.Sentence);
    }
}
