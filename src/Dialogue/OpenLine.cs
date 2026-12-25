namespace OotModStudio.Dialogue;

/// The line being edited: the one place that says which it is. The editor, the Lines list and the day's conversation
/// cards read it from here and hear when it changes, so none of them keeps a copy that could name another line.
public sealed class OpenLine
{
    public DialogueLine? Line { get; private set; }
    public event Action? Changed;

    /// Opens another line; null: none.
    public void Set(DialogueLine? line)
    {
        if (ReferenceEquals(line, Line)) return;
        Line = line;
        Changed?.Invoke();
    }

    /// The reference ("file:label") by which these conversations name the open line; null: they don't have it.
    /// <param name="find">the line a reference names</param>
    public string? In(IEnumerable<TalkCard> cards, Func<string, DialogueLine?> find) =>
        Line is not { } open ? null : cards.SelectMany(c => c.Talk.Rows).Select(r => r.Reference).FirstOrDefault(r => r != null && ReferenceEquals(find(r), open));
}
