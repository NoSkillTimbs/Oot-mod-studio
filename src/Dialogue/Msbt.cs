using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace OotModStudio.Dialogue;

/// One labelled message of an MSBT: its label, its index in the text table and its bytes (without the terminator).
public sealed record MsbtEntry(string Label, int Index, byte[] Bytes, bool Added);

/// A lossless reader/writer for the game's message files (MSBT, "MsgStdBn").
///
/// Layout (Ocarina of Time, Switch 2): 0x20-byte header (magic, BOM FFFE, encoding byte @12 = 0 UTF-8, version 3,
/// u16 section count @14, u32 file size @0x12), then sections: magic, u32 size, 8 zero bytes, data padded to 16 bytes
/// with 0xAB. LBL1: u32 group count, per group (u32 label count, u32 offset), labels = u8 length + name + u32 text
/// index, hashed into groups with h = h * 0x492 + c. TXT2: u32 count, u32 offsets, strings (each ends with a 0 byte;
/// a string runs to the next offset because tag payloads may contain zero bytes).
/// Writing an unmodified parse gives the original bytes. Sections other than LBL1/TXT2 are kept as they are.
public sealed class MsbtFile
{
    sealed class Label { public string Name = ""; public int Index; public bool Added; }
    sealed class Section { public string Magic = ""; public byte[]? Raw; }

    byte[] _header = new byte[0x20];
    readonly List<Section> _sections = [];
    readonly List<List<Label>> _groups = [];
    readonly List<byte[]> _texts = [];          // whole extents, terminator included
    readonly Dictionary<string, Label> _byName = new(StringComparer.Ordinal);

    public const int DefaultGroupCount = 101;

    public int GroupCount => _groups.Count;
    public int LabelCount => _byName.Count;

    /// An empty UTF-8 file (for tests and for building files from scratch).
    internal static MsbtFile Create(int groupCount = DefaultGroupCount)
    {
        if (groupCount < 1) throw new ArgumentOutOfRangeException(nameof(groupCount));
        var f = new MsbtFile();
        "MsgStdBn"u8.CopyTo(f._header);
        f._header[8] = 0xFF; f._header[9] = 0xFE;
        f._header[12] = 0; f._header[13] = 3;
        f._sections.Add(new Section { Magic = "LBL1" });
        f._sections.Add(new Section { Magic = "TXT2" });
        for (int i = 0; i < groupCount; i++) f._groups.Add([]);
        return f;
    }

    public static bool IsMsbt(ReadOnlySpan<byte> b) => b.Length >= 0x20 && b[..8].SequenceEqual("MsgStdBn"u8);

    /// Reads a message file. A damaged, cut-off or otherwise unreadable file is an <see cref="InvalidDataException"/>
    /// (a kind this reader does not support: <see cref="NotSupportedException"/>); nothing else is thrown and no
    /// count in the file is trusted further than the file is long.
    public static MsbtFile Parse(byte[] data)
    {
        try { return ParseChecked(data); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("The message file is damaged (" + e.Message + ")", e);
        }
    }

    static MsbtFile ParseChecked(byte[] data)
    {
        if (!IsMsbt(data)) throw new InvalidDataException("Not a message file (no MsgStdBn header).");
        if (data[8] != 0xFF || data[9] != 0xFE) throw new NotSupportedException("Big-endian message files are not supported.");
        if (data[12] != 0) throw new NotSupportedException($"Only UTF-8 message files are supported (this one has encoding {data[12]}: {(data[12] == 1 ? "UTF-16" : data[12] == 2 ? "UTF-32" : "unknown")}).");
        var f = new MsbtFile { _header = data[..0x20] };
        int count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(14));
        int pos = 0x20;
        bool lbl = false, txt = false;
        for (int s = 0; s < count; s++)
        {
            if (pos + 16 > data.Length) throw new InvalidDataException($"Message file cut short: section {s} starts at 0x{pos:X} past the end.");
            string magic = Encoding.ASCII.GetString(data, pos, 4);
            int size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(pos + 4)));
            if (size < 0 || (long)pos + 16 + size > data.Length) throw new InvalidDataException($"Message file cut short: section {magic} needs {size} bytes.");
            var body = data.AsSpan(pos + 16, size);
            if (magic == "LBL1" && !lbl) { f.ReadLabels(body); lbl = true; f._sections.Add(new Section { Magic = magic }); }
            else if (magic == "TXT2" && !txt) { f.ReadTexts(body); txt = true; f._sections.Add(new Section { Magic = magic }); }
            else f._sections.Add(new Section { Magic = magic, Raw = body.ToArray() });
            pos += 16 + ((size + 15) & ~15);
        }
        if (!txt) throw new InvalidDataException("Message file has no TXT2 section.");
        if (!lbl) throw new InvalidDataException("Message file has no LBL1 section (labels).");
        foreach (var g in f._groups)
            foreach (var l in g)
            {
                if (l.Index < 0 || l.Index >= f._texts.Count) throw new InvalidDataException($"Label {l.Name} points at text {l.Index}, but there are only {f._texts.Count}.");
                f._byName.TryAdd(l.Name, l);
            }
        return f;
    }

    void ReadLabels(ReadOnlySpan<byte> d)
    {
        int n = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d));
        if (n < 1 || 4 + 8L * n > d.Length) throw new InvalidDataException("Bad label table.");
        for (int g = 0; g < n; g++)
        {
            int cnt = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d[(4 + g * 8)..]));
            int off = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d[(8 + g * 8)..]));
            // a label takes at least 5 bytes: a count the section cannot hold is a damaged file, not a reason to allocate
            if (cnt < 0 || off < 0 || 5L * cnt > d.Length - Math.Min(off, d.Length)) throw new InvalidDataException($"Bad label table: group {g} claims {cnt} labels at 0x{off:X}.");
            var list = new List<Label>(cnt);
            for (int i = 0; i < cnt; i++)
            {
                if (off >= d.Length) throw new InvalidDataException($"Bad label table: group {g} runs past the section.");
                int len = d[off];
                if (off + 5L + len > d.Length) throw new InvalidDataException($"Bad label table: a label of group {g} runs past the section.");
                string name = Encoding.Latin1.GetString(d.Slice(off + 1, len));
                int index = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d[(off + 1 + len)..]));
                list.Add(new Label { Name = name, Index = index });
                off += 5 + len;
            }
            _groups.Add(list);
        }
    }

    void ReadTexts(ReadOnlySpan<byte> d)
    {
        int n = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d));
        if (n < 0 || 4 + 4L * n > d.Length) throw new InvalidDataException("Bad text table.");
        var offs = new int[n];
        for (int i = 0; i < n; i++) offs[i] = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d[(4 + i * 4)..]));
        var sorted = offs.Distinct().Order().ToArray();
        for (int i = 0; i < n; i++)
        {
            int k = Array.BinarySearch(sorted, offs[i]);
            int end = k + 1 < sorted.Length ? sorted[k + 1] : d.Length;
            if (offs[i] < 0 || offs[i] > d.Length || end > d.Length) throw new InvalidDataException($"Text {i} lies outside the text section.");
            _texts.Add(d[offs[i]..end].ToArray());
        }
    }

    public byte[] Write()
    {
        var ms = new MemoryStream();
        ms.Write(_header);
        Span<byte> hdr = stackalloc byte[16];
        foreach (var s in _sections)
        {
            byte[] body = s.Raw ?? (s.Magic == "LBL1" ? WriteLabels() : WriteTexts());
            hdr.Clear();
            Encoding.ASCII.GetBytes(s.Magic, hdr);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr[4..], (uint)body.Length);
            ms.Write(hdr);
            ms.Write(body);
            while (ms.Length % 16 != 0) ms.WriteByte(0xAB);
        }
        var res = ms.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(res.AsSpan(14), (ushort)_sections.Count);
        BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(0x12), (uint)res.Length);
        return res;
    }

    byte[] WriteLabels()
    {
        var ms = new MemoryStream();
        Span<byte> b4 = stackalloc byte[4];
        void U32(uint v, Span<byte> b) { BinaryPrimitives.WriteUInt32LittleEndian(b, v); ms.Write(b); }
        U32((uint)_groups.Count, b4);
        uint off = 4 + 8 * (uint)_groups.Count;
        foreach (var g in _groups)
        {
            U32((uint)g.Count, b4); U32(off, b4);
            foreach (var l in g) off += 5 + (uint)l.Name.Length;
        }
        foreach (var g in _groups)
            foreach (var l in g)
            {
                ms.WriteByte((byte)l.Name.Length);
                ms.Write(Encoding.Latin1.GetBytes(l.Name));
                U32((uint)l.Index, b4);
            }
        return ms.ToArray();
    }

    byte[] WriteTexts()
    {
        var ms = new MemoryStream();
        Span<byte> b4 = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b4, (uint)_texts.Count); ms.Write(b4);
        uint off = 4 + 4 * (uint)_texts.Count;
        foreach (var t in _texts) { BinaryPrimitives.WriteUInt32LittleEndian(b4, off); ms.Write(b4); off += (uint)t.Length; }
        foreach (var t in _texts) ms.Write(t);
        return ms.ToArray();
    }

    // ------------------------------------------------------------------ entries

    static byte[] Body(byte[] extent) => extent.Length > 0 && extent[^1] == 0 ? extent[..^1] : extent;
    static byte[] Extent(ReadOnlySpan<byte> body) { var e = new byte[body.Length + 1]; body.CopyTo(e); return e; }

    /// Every labelled message, in text-table order.
    public List<MsbtEntry> Entries() =>
        _groups.SelectMany(g => g).OrderBy(l => l.Index).ThenBy(l => l.Name, StringComparer.Ordinal)
               .Select(l => new MsbtEntry(l.Name, l.Index, Body(_texts[l.Index]), l.Added)).ToList();

    public IEnumerable<string> Labels => _groups.SelectMany(g => g).OrderBy(l => l.Index).Select(l => l.Name);

    public bool Contains(string label) => _byName.ContainsKey(label);

    /// The message's bytes without the terminator; null when there is no such label.
    public byte[]? Get(string label) => _byName.TryGetValue(label, out var l) ? Body(_texts[l.Index]) : null;

    public void Set(string label, ReadOnlySpan<byte> bytes)
    {
        if (!_byName.TryGetValue(label, out var l)) throw new KeyNotFoundException($"No label {label} in this message file.");
        _texts[l.Index] = Extent(bytes);
    }

    /// The file's sections, in file order ("LBL1", "ATR1", "TXT2" …).
    public IReadOnlyList<string> Sections => _sections.Select(s => s.Magic).ToList();

    /// The first section that holds one record per text (ATR1 attributes, TSY1 styles, ATO1), by name; null when the
    /// file has none. A file with one can have its texts changed, but lines can't be added to it or taken out of
    /// it: the records are by text index and this writer keeps such sections as they are (TXT-B5).
    public string? PerTextSection => _sections.FirstOrDefault(s => s.Raw != null && s.Magic is "ATR1" or "TSY1" or "ATO1")?.Magic;

    /// null when the name is usable as a new label, otherwise what is wrong with it.
    public static string? LabelProblem(string? label)
    {
        if (string.IsNullOrEmpty(label)) return "Give the line a label.";
        if (label.Length > 64) return "A label can be at most 64 characters.";
        foreach (char c in label)
            if (!(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_'))
                return $"A label can only use letters, digits and underscores ('{c}' is not allowed).";
        return null;
    }

    /// Adds a label with a new text at the end of the text table (hashed into its group, appended there).
    public MsbtEntry Add(string label, ReadOnlySpan<byte> bytes)
    {
        if (LabelProblem(label) is { } p) throw new ArgumentException(p);
        if (_byName.ContainsKey(label)) throw new ArgumentException($"There already is a label {label} in this message file.");
        if (PerTextSection is { } other)
            throw new NotSupportedException($"This message file has a {other} section (one record per text); adding lines to such files is not supported.");
        var l = new Label { Name = label, Index = _texts.Count, Added = true };
        _texts.Add(Extent(bytes));
        _groups[(int)(Hash(label) % (uint)_groups.Count)].Add(l);
        _byName[label] = l;
        return new MsbtEntry(label, l.Index, bytes.ToArray(), true);
    }

    /// Removes a label added with <see cref="Add"/> (and its text). Labels the file came with stay.
    internal void Remove(string label)
    {
        if (!_byName.TryGetValue(label, out var l)) throw new KeyNotFoundException($"No label {label} in this message file.");
        if (!l.Added) throw new InvalidOperationException($"{label} is one of the file's own lines; only lines added in this session can be removed.");
        foreach (var g in _groups) g.Remove(l);
        _byName.Remove(label);
        if (_groups.SelectMany(g => g).Any(x => x.Index == l.Index)) return;   // (never: added texts have one label)
        _texts.RemoveAt(l.Index);
        foreach (var g in _groups) foreach (var x in g) if (x.Index > l.Index) x.Index--;
    }

    /// Removes any label, the file's own included, and its text when no other label points at it (later texts move
    /// up one). False when there is no such label. For lines this app added in an earlier session (place talk), which
    /// read back as the file's own.
    /// Like <see cref="Add"/>, refused (<see cref="NotSupportedException"/>, nothing changed) for a file with a
    /// section that holds one record per text when the text itself would go: the later records would shift onto
    /// the wrong texts (TXT-B5). A label whose text another label still points at can always go.
    public bool Delete(string label)
    {
        if (!_byName.TryGetValue(label, out var l)) return false;
        bool shared = _groups.SelectMany(g => g).Any(x => !ReferenceEquals(x, l) && x.Index == l.Index);
        if (!shared && PerTextSection is { } other)
            throw new NotSupportedException($"This message file has a {other} section (one record per text); taking lines out of such files is not supported.");
        foreach (var g in _groups) g.Remove(l);
        _byName.Remove(label);
        if (shared) return true;
        _texts.RemoveAt(l.Index);
        foreach (var g in _groups) foreach (var x in g) if (x.Index > l.Index) x.Index--;
        return true;
    }

    /// The standard MSBT label hash (before the modulo by the group count).
    public static uint Hash(string label)
    {
        uint h = 0;
        foreach (char c in label) h = unchecked(h * 0x492 + c);
        return h;
    }
}

/// A malformed token in dialogue markup: <see cref="Position"/> is the character index in the markup.
public sealed class MarkupException(string message, int position) : FormatException(message)
{
    public int Position { get; } = position;
}

/// The editable text form of a message. Literal text is text (a line break is a line break); control tags are brace
/// tokens. Grammar:
///   {{  }}                literal braces
///   {anim:Name}           group 4 type 0: the animation/emotion played with the text
///   {pause} {pause:N}     group 5 type 0 / type N, no payload: a short (0), medium (1) or long (2) wait in the text
///   {color:N} {/color}    group 0 type 3: text colour N / back to the normal colour (0xFFFF)
///   {size:N}              group 0 type 2: text size in percent
///   {page}                group 0 type 4: page break
///   {tag G.T HEX}         any other tag: group, type, payload bytes in hex (payload may be absent)
///   {/tag G.T}            an end tag (byte 0x0F)
///   {bytes HEX}           raw bytes that are not text (control characters, invalid UTF-8)
/// ToMarkup and FromMarkup are exact inverses for bytes -> markup -> bytes.
public static class MsbtMarkup
{
    public const char PageBreak = '\f';

    public const string Help = "{page} new page · {pause} {pause:1} {pause:2} short/medium/long wait · {anim:Name} animation · {color:0}…{/color} colour · {size:125} text size · {{ }} braces · {tag …} leave as they are";

    static ushort U16(ReadOnlySpan<byte> b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b[at..]);

    /// Walks the bytes: text runs and tags. A 0x0E/0x0F that cannot be a whole tag is reported as text bytes.
    ref struct Reader(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> _d = data;
        int _i;
        public int Kind;                 // 0 text, 1 tag, 2 end tag
        public ushort Group, Type;
        public ReadOnlySpan<byte> Span;  // text bytes / tag payload

        public bool Next()
        {
            if (_i >= _d.Length) return false;
            byte b = _d[_i];
            if (b == 0x0E && _i + 7 <= _d.Length && _i + 7 + U16(_d, _i + 5) <= _d.Length)
            {
                Kind = 1; Group = U16(_d, _i + 1); Type = U16(_d, _i + 3);
                int size = U16(_d, _i + 5);
                Span = _d.Slice(_i + 7, size);
                _i += 7 + size;
                return true;
            }
            if (b == 0x0F && _i + 5 <= _d.Length)
            {
                Kind = 2; Group = U16(_d, _i + 1); Type = U16(_d, _i + 3); Span = default;
                _i += 5;
                return true;
            }
            int start = _i++;
            while (_i < _d.Length && _d[_i] != 0x0E && _d[_i] != 0x0F) _i++;
            Kind = 0; Span = _d[start.._i];
            return true;
        }
    }

    public static string ToMarkup(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length + 16);
        var r = new Reader(bytes);
        while (r.Next())
        {
            if (r.Kind == 1) sb.Append(TagToken(r.Group, r.Type, r.Span));
            else if (r.Kind == 2) sb.Append(CultureInfo.InvariantCulture, $"{{/tag {r.Group}.{r.Type}}}");
            else AppendText(sb, r.Span);
        }
        return sb.ToString();
    }

    static void AppendText(StringBuilder sb, ReadOnlySpan<byte> run)
    {
        int rawStart = -1;
        void Flush(ReadOnlySpan<byte> all, int end)
        {
            if (rawStart < 0) return;
            sb.Append("{bytes ").Append(Convert.ToHexString(all[rawStart..end])).Append('}');
            rawStart = -1;
        }
        int i = 0;
        while (i < run.Length)
        {
            var st = Rune.DecodeFromUtf8(run[i..], out var rune, out int used);
            bool raw = st != OperationStatus.Done || (rune.Value < 0x20 && rune.Value != '\n') || rune.Value == 0x7F;
            if (raw) { if (rawStart < 0) rawStart = i; i += Math.Max(1, used); continue; }
            Flush(run, i);
            if (rune.Value == '{') sb.Append("{{");
            else if (rune.Value == '}') sb.Append("}}");
            else sb.Append(rune.ToString());
            i += used;
        }
        Flush(run, run.Length);
    }

    static string TagToken(ushort group, ushort type, ReadOnlySpan<byte> payload)
    {
        string? friendly = Friendly(group, type, payload);
        if (friendly != null)
        {
            // only when the friendly form writes these exact bytes back
            var back = new List<byte>();
            try { ParseToken(friendly[1..^1], 0, back); } catch (FormatException) { back.Clear(); }
            if (back.Count == 7 + payload.Length && U16(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(back), 1) == group
                && U16(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(back), 3) == type
                && System.Runtime.InteropServices.CollectionsMarshal.AsSpan(back)[7..].SequenceEqual(payload)) return friendly;
        }
        return payload.Length == 0 ? $"{{tag {group}.{type}}}" : $"{{tag {group}.{type} {Convert.ToHexString(payload)}}}";
    }

    static string? Friendly(ushort group, ushort type, ReadOnlySpan<byte> p)
    {
        switch (group)
        {
            case 0 when type == 3 && p.Length == 2: return U16(p, 0) == 0xFFFF ? "{/color}" : $"{{color:{U16(p, 0)}}}";
            case 0 when type == 2 && p.Length == 2: return $"{{size:{U16(p, 0)}}}";
            case 0 when type == 4 && p.Length == 0: return "{page}";
            case 4 when type == 0 && p.Length >= 2:
            {
                int len = U16(p, 0);
                if (len == 0 || 2 + len > p.Length) return null;
                var name = p.Slice(2, len);
                foreach (byte b in name) if (!IsNameChar((char)b)) return null;
                return "{anim:" + Encoding.ASCII.GetString(name) + "}";
            }
            case 5 when p.Length == 0: return type == 0 ? "{pause}" : $"{{pause:{type}}}";
            default: return null;
        }
    }

    static bool IsNameChar(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-' or '.';

    /// The animation tag's payload: u16 length, the name, one zero byte.
    static void AnimPayload(string name, List<byte> o)
    {
        int size = 2 + name.Length + 1;
        U16(o, (ushort)size);
        U16(o, (ushort)name.Length);
        foreach (char c in name) o.Add((byte)c);
        for (int i = 2 + name.Length; i < size; i++) o.Add(0);
    }

    static void U16(List<byte> o, ushort v) { o.Add((byte)v); o.Add((byte)(v >> 8)); }

    static void Tag(List<byte> o, ushort group, ushort type) { o.Add(0x0E); U16(o, group); U16(o, type); }

    /// Markup -> bytes. Throws <see cref="MarkupException"/> (a FormatException) saying what is wrong and where.
    public static byte[] FromMarkup(string markup)
    {
        var o = new List<byte>(markup.Length + 16);
        var text = new StringBuilder();
        void FlushText() { if (text.Length > 0) { o.AddRange(Encoding.UTF8.GetBytes(text.ToString())); text.Clear(); } }
        // the pieces as the preview and the fit check read them (MarkupTokens); here the lenient ones are refused
        foreach (var t in MarkupTokens.Read(markup))
        {
            switch (t.Kind)
            {
                case MarkupPiece.Unclosed:
                    throw new MarkupException($"The '{{' {Where(markup, t.Start)} is never closed. Tags look like {{pause}}; write {{{{ for a real brace.", t.Start);
                case MarkupPiece.StrayClose:
                    throw new MarkupException($"There is a '}}' {Where(markup, t.Start)} without a '{{' before it. Write }}}} for a real brace.", t.Start);
                case MarkupPiece.PageChar:
                    throw new MarkupException($"There is a control character (0x{(int)PageBreak:X2}) {Where(markup, t.Start)}. Write {{page}} for a new page.", t.Start);
                case MarkupPiece.Brace:
                    text.Append(t.Text);
                    continue;
                case MarkupPiece.Tag:
                    FlushText();
                    ParseToken(markup[(t.Start + 1)..(t.Start + t.Length - 1)], t.Start, o, markup);
                    continue;
            }
            // text: the line breaks are '\n' already ("\r\n" and '\r' read as one)
            string s = t.Text;
            for (int k = 0; k < s.Length; k++)
            {
                char c = s[k];
                int at = t.Start + Math.Min(k, t.Length - 1);
                if (c < 0x20 && c != '\n' || c == 0x7F)
                    throw new MarkupException($"There is a control character (0x{(int)c:X2}) {Where(markup, at)}. Write it as {{bytes {(int)c:X2}}}.", at);
                if (char.IsSurrogate(c) && !(char.IsHighSurrogate(c) && k + 1 < s.Length && char.IsLowSurrogate(s[k + 1])) && !(char.IsLowSurrogate(c) && k > 0 && char.IsHighSurrogate(s[k - 1])))
                    throw new MarkupException($"There is a broken character {Where(markup, at)}.", at);
                text.Append(c);
            }
        }
        FlushText();
        return o.ToArray();
    }

    /// "at line 2, column 5" (or "at position 5" for one-line text).
    static string Where(string markup, int pos)
    {
        int line = 1, col = 1;
        for (int i = 0; i < pos && i < markup.Length; i++)
        {
            if (markup[i] == '\n') { line++; col = 1; }
            else if (markup[i] != '\r') col++;
        }
        return markup.Contains('\n') ? $"at line {line}, column {col}" : $"at position {col}";
    }

    static void ParseToken(string token, int pos, List<byte> o, string? markup = null)
    {
        string where = Where(markup ?? "", markup == null ? 0 : pos);
        MarkupException Bad(string what) => new($"{{{token}}} {where}: {what}", pos);
        string t = token.Trim();
        if (t.Length == 0) throw Bad("an empty tag. Write {{ and }} for real braces.");
        var (head, arg) = MarkupTokens.Split(t);        // the same reading of a tag as the preview's
        ushort Num(string s, string what)
        {
            if (MarkupTokens.TryNumber(s, out int v)) return (ushort)v;
            throw Bad($"{what} must be a number from 0 to 65535{(s.Length == 0 ? "" : $", not \"{s}\"")}.");
        }
        byte[] Hex(string s, string what)
        {
            string h = s.Replace(" ", "");
            if (h.Length % 2 != 0) throw Bad($"{what} must be pairs of hex digits (an odd number of digits was given).");
            try { return Convert.FromHexString(h); }
            catch (FormatException) { throw Bad($"{what} must be hex digits (0-9, A-F), like 0F0100."); }
        }
        (ushort, ushort, string) GroupType(string s)
        {
            string gt = s, rest = "";
            int k = s.IndexOf(' ');
            if (k >= 0) { gt = s[..k]; rest = s[(k + 1)..].Trim(); }
            int dot = gt.IndexOf('.');
            if (dot <= 0 || dot == gt.Length - 1) throw Bad("write the tag as group.type, like {tag 3.0 0F0100}.");
            return (Num(gt[..dot], "the group"), Num(gt[(dot + 1)..], "the type"), rest);
        }
        switch (head)
        {
            case "anim":
                if (arg.Length == 0) throw Bad("give the animation's name, like {anim:TalkPositive_00}.");
                if (arg.Length > 200 || arg.Any(ch => !IsNameChar(ch))) throw Bad("an animation name can only use letters, digits, '_', '-' and '.'.");
                Tag(o, 4, 0); AnimPayload(arg, o);
                return;
            case "pause":
                Tag(o, 5, arg.Length == 0 ? (ushort)0 : Num(arg, "the pause type")); U16(o, 0);
                return;
            case "color":
                if (arg.Length == 0) throw Bad("give the colour's number, like {color:0}; {/color} goes back to the normal colour.");
                Tag(o, 0, 3); U16(o, 2); U16(o, Num(arg, "the colour"));
                return;
            case "/color":
                if (arg.Length != 0) throw Bad("{/color} takes no value.");
                Tag(o, 0, 3); U16(o, 2); U16(o, 0xFFFF);
                return;
            case "size":
                Tag(o, 0, 2); U16(o, 2); U16(o, Num(arg, "the size"));
                return;
            case "page":
                if (arg.Length != 0) throw Bad("{page} takes no value.");
                Tag(o, 0, 4); U16(o, 0);
                return;
            case "tag":
            {
                var (g, ty, rest) = GroupType(arg);
                var payload = Hex(rest, "the payload");
                if (payload.Length > ushort.MaxValue) throw Bad("the payload is too long.");
                Tag(o, g, ty); U16(o, (ushort)payload.Length); o.AddRange(payload);
                return;
            }
            case "/tag":
            {
                var (g, ty, rest) = GroupType(arg);
                if (rest.Length != 0) throw Bad("an end tag has no payload.");
                o.Add(0x0F); U16(o, g); U16(o, ty);
                return;
            }
            case "bytes":
            {
                var raw = Hex(arg, "the bytes");
                if (raw.Length == 0) throw Bad("give the bytes in hex, like {bytes 0D}.");
                o.AddRange(raw);
                return;
            }
            default:
                throw Bad("not a tag this editor knows. Tags: {anim:Name} {pause} {pause:1} {color:N} {/color} {size:N} {page} {tag G.T HEX} {/tag G.T} {bytes HEX}. Write {{ and }} for real braces.");
        }
    }

    /// The words only: tags dropped; page breaks ({page}, group 0 type 4) become <see cref="PageBreak"/>. The group 5
    /// tags are timing pauses inside a sentence ("Sorry,{pause} I'm busy..."), not page turns, so they are dropped.
    public static string PlainText(ReadOnlySpan<byte> bytes)
    {
        var sb = new StringBuilder(bytes.Length);
        var r = new Reader(bytes);
        while (r.Next())
        {
            if (r.Kind == 0) sb.Append(Encoding.UTF8.GetString(r.Span));
            else if (r.Kind == 1 && r.Group == 0 && r.Type == 4) sb.Append(PageBreak);
        }
        return sb.ToString();
    }

    /// The pages of a message as it reads in the game (empty pages dropped, each trimmed).
    public static List<string> Pages(ReadOnlySpan<byte> bytes) =>
        PlainText(bytes).Split(PageBreak).Select(p => p.Trim('\n', ' ', '\r')).Where(p => p.Length > 0).ToList();

    /// One line for lists: pages and line breaks joined with spaces, cut to <paramref name="max"/> characters.
    public static string Preview(string plainText, int max = 80)
    {
        var sb = new StringBuilder(Math.Min(plainText.Length, max + 1));
        bool space = false;
        foreach (char c in plainText)
        {
            if (c is '\n' or '\r' or PageBreak or ' ' or '\t') { space = sb.Length > 0; continue; }
            if (space) { sb.Append(' '); space = false; }
            if (c < 0x20) continue;
            sb.Append(c);
            if (sb.Length >= max) { sb.Length = max; sb.Append('…'); break; }
        }
        return sb.ToString();
    }
}
