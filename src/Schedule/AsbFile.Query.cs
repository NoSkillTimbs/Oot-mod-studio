namespace OotModStudio.Schedule;

/// How a sequence reaches a clip.
public enum AsbClipRole
{
    /// On the sequence's own path: what plays when the sequence is asked for and nothing special was playing
    /// before (at a previous-tag selector only the "anything else" branch is followed). Listed in play order.
    Main,
    /// Only in a branch chosen by what was playing before (a way into the sequence from another one).
    Entry,
    /// Behind a "next" link of one of the sequence's nodes: played after it (an ending, usually). When the link
    /// fires is not known; its key is kept as stored.
    After,
}

/// One clip of a sequence. <paramref name="When"/> is the nearest condition on the way to it ("Emotion = 2",
/// "after cmd_Rest", "random"); <paramref name="FromParameter"/>: the name is not in the file, <paramref name="Clip"/>
/// then names the blackboard parameter the game takes it from.
public sealed record AsbSequenceClip(string Clip, AsbClipRole Role, int Node, string? When, uint? LinkKey, bool FromParameter);

public sealed partial class AsbFile
{
    readonly Dictionary<string, IReadOnlyList<AsbSequenceClip>> _clipsOf = new(StringComparer.Ordinal);
    Dictionary<string, List<(string Sequence, AsbClipRole Role)>>? _players;
    readonly object _queryLock = new();

    public IEnumerable<string> SequenceNames => Commands.Select(c => c.Name);

    /// Every clip name a skeletal-animation node of the file plays.
    public IEnumerable<string> ClipNames => Nodes.Where(n => n.Animation != null).Select(n => n.Animation!).Distinct(StringComparer.Ordinal);

    /// The clips a sequence plays: its own path first (in play order), then the ways in from other sequences, then
    /// what its "next" links lead to. Each clip once, in its strongest role. Empty when there is no such sequence.
    public IReadOnlyList<AsbSequenceClip> ClipsOf(string sequence)
    {
        lock (_queryLock)
        {
            if (_clipsOf.TryGetValue(sequence, out var known)) return known;
            IReadOnlyList<AsbSequenceClip> res = Command(sequence) is { } c && c.Root < Nodes.Count ? Collect(c.Root) : [];
            return _clipsOf[sequence] = res;
        }
    }

    List<AsbSequenceClip> Collect(int root)
    {
        var res = new List<AsbSequenceClip>();
        var named = new HashSet<string>(StringComparer.Ordinal);
        void Add(AsbNode n, AsbClipRole role, string? when, uint? key)
        {
            if (n.Type != AsbNodeType.SkeletalAnimation) return;
            string? name = n.Animation ?? n.AnimationParameter;
            if (name == null || !named.Add((n.Animation == null ? "\u0001" : "") + name)) return;
            res.Add(new AsbSequenceClip(name, role, n.Index, when, key, n.Animation == null));
        }

        // children only; at a previous-tag selector either just its "anything else" branch or every branch
        void Walk(int start, bool defaultOnly, HashSet<int> seen, AsbClipRole role, string? when0, uint? key)
        {
            var stack = new Stack<(int Node, string? When)>();
            stack.Push((start, when0));
            while (stack.Count > 0)
            {
                var (i, when) = stack.Pop();
                if (!seen.Add(i)) continue;
                var n = Nodes[i];
                Add(n, role, when, key);
                var links = n.ChildLinks;
                bool onlyDefault = defaultOnly && links.Any(l => IsDefaultBranch(n, l));
                for (int k = links.Count - 1; k >= 0; k--)   // pushed backwards, so the first child is walked first
                {
                    if (onlyDefault && !IsDefaultBranch(n, links[k])) continue;
                    stack.Push((links[k].Node, Condition(n, links[k]) ?? when));
                }
            }
        }

        var main = new HashSet<int>();
        Walk(root, defaultOnly: true, main, AsbClipRole.Main, null, null);
        var all = new HashSet<int>();
        Walk(root, defaultOnly: false, all, AsbClipRole.Entry, null, null);   // clips already named as Main stay Main
        var after = new HashSet<int>();
        foreach (int i in all.OrderBy(x => main.Contains(x) ? 0 : 1).ThenBy(x => x).ToList())
            foreach (var next in Nodes[i].NextLinks)
                Walk(next.Node, defaultOnly: true, after, AsbClipRole.After, null, next.Condition.Length > 0 ? next.Condition[0] : null);
        return res;
    }

    /// The nodes on a sequence's own path (children only; at a previous-tag selector just its "anything else"
    /// branch), root first. Empty when there is no such sequence.
    public IReadOnlyList<AsbNode> OwnPath(string sequence)
    {
        var res = new List<AsbNode>();
        if (Command(sequence) is not { } c || c.Root >= Nodes.Count) return res;
        var seen = new HashSet<int>();
        var stack = new Stack<int>();
        stack.Push(c.Root);
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            if (!seen.Add(i)) continue;
            var n = Nodes[i];
            res.Add(n);
            bool onlyDefault = n.ChildLinks.Any(l => IsDefaultBranch(n, l));
            for (int k = n.ChildLinks.Count - 1; k >= 0; k--)
                if (!onlyDefault || IsDefaultBranch(n, n.ChildLinks[k])) stack.Push(n.ChildLinks[k].Node);
        }
        return res;
    }

    /// The sequences that play a clip, with the role it has in each (own path first). Empty = no sequence of this
    /// file names the clip, so nothing that asks for a sequence can play it.
    public IReadOnlyList<(string Sequence, AsbClipRole Role)> PlayersOf(string clip)
    {
        lock (_queryLock)
        {
            if (_players == null)
            {
                var map = new Dictionary<string, List<(string, AsbClipRole)>>(StringComparer.Ordinal);
                foreach (var c in Commands)
                    foreach (var sc in ClipsOf(c.Name))
                    {
                        if (sc.FromParameter) continue;
                        if (!map.TryGetValue(sc.Clip, out var l)) map[sc.Clip] = l = [];
                        if (!l.Any(x => x.Item1 == c.Name)) l.Add((c.Name, sc.Role));
                    }
                foreach (var l in map.Values) l.Sort((a, b) => a.Item2 != b.Item2 ? a.Item2.CompareTo(b.Item2) : string.CompareOrdinal(a.Item1, b.Item1));
                _players = map;
            }
            return _players.TryGetValue(clip, out var res) ? res : [];
        }
    }

    public IReadOnlyList<string> SequencesPlaying(string clip) => PlayersOf(clip).Select(p => p.Sequence).ToList();

    /// Frames of one pass along the sequence's own path: a sequential node adds its children up, every other node
    /// takes its longest child. Null when the sequence or its clips' lengths aren't known.
    public int? PassFrames(string sequence, Func<string, int?> framesOf)
    {
        if (Command(sequence) is not { } c || c.Root >= Nodes.Count) return null;
        var memo = new Dictionary<int, int>();
        var open = new HashSet<int>();
        // the game's trees are a dozen nodes deep; a damaged file's chain of thousands must not run the stack out
        const int MaxDepth = 256;
        int Frames(int i)
        {
            if (memo.TryGetValue(i, out int m)) return m;
            if (open.Count >= MaxDepth || !open.Add(i)) return 0;
            var n = Nodes[i];
            int res = n.Animation != null ? framesOf(n.Animation) ?? 0 : 0;
            bool onlyDefault = n.ChildLinks.Any(l => IsDefaultBranch(n, l));
            int sum = 0, max = 0;
            foreach (var l in n.ChildLinks)
            {
                if (onlyDefault && !IsDefaultBranch(n, l)) continue;
                int f = Frames(l.Node);
                sum += f; max = Math.Max(max, f);
            }
            res += n.Type == AsbNodeType.Sequential ? sum : max;
            open.Remove(i);
            return memo[i] = res;
        }
        int total = Frames(c.Root);
        return total > 0 ? total : null;
    }
}
