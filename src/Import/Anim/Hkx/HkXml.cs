using System.Globalization;
using System.Numerics;
using System.Xml.Linq;

namespace OotModStudio.Import.Anim.Hkx;

/// Havok XML files, both flavours found in Skyrim mods:
///  * XML tagfiles (&lt;hktagfile version="1"&gt;, written by hkxcmd and the Havok tools): &lt;class&gt; definitions, then
///    &lt;object id="#0001" type="…"&gt; with members as &lt;int|real|string|ref|byte|bool|vec4|vec12|array|struct name="…"&gt;;
///    reals as "x3f2aaaab" (IEEE bits) with the decimal in a comment; members at their default are left out.
///  * XML packfiles (&lt;hkpackfile toplevelobject="#0050"&gt; &lt;hksection&gt; &lt;hkobject name="#0050" class="…"&gt;
///    &lt;hkparam name="…" numelements="n"&gt;…); vectors as "(x y z w)", qsTransforms as "(t)(r)(s)".
public sealed class HkXml : IHkDocument
{
    readonly Dictionary<string, XmlNode> _byId = new(StringComparer.Ordinal);
    readonly List<HkNode> _objects = [];
    public string Format { get; }
    public string Version { get; }
    public HkNode? Root { get; }
    public IReadOnlyList<HkNode> Objects => _objects;

    public static bool IsXml(ReadOnlySpan<byte> d)
    {
        int i = 0;
        if (d.Length >= 3 && d[0] == 0xEF && d[1] == 0xBB && d[2] == 0xBF) i = 3;
        while (i < d.Length && d[i] is (byte)' ' or (byte)'\r' or (byte)'\n' or (byte)'\t') i++;
        return d.Length - i >= 5 && d[i] == '<' && (d[i + 1] == '?' || d[i + 1] == 'h');
    }

    public HkXml(byte[] data)
    {
        XDocument doc;
        using (var ms = new MemoryStream(data)) doc = XDocument.Load(ms);
        var root = doc.Root ?? throw new InvalidDataException("Empty XML.");
        string? top = null;
        if (root.Name.LocalName == "hktagfile")
        {
            Format = "XML tagfile";
            Version = "tagfile v" + (string?)root.Attribute("version");
            foreach (var o in root.Elements("object"))
            {
                var n = new XmlNode(this, (string?)o.Attribute("type") ?? "?", o, tagfile: true);
                string id = (string?)o.Attribute("id") ?? "";
                _byId[id] = n; _objects.Add(n);
                top ??= id;
            }
        }
        else if (root.Name.LocalName == "hkpackfile")
        {
            Format = "XML packfile";
            Version = (string?)root.Attribute("contentsversion") ?? "?";
            top = (string?)root.Attribute("toplevelobject");
            foreach (var o in root.Descendants("hksection").Elements("hkobject"))
            {
                var n = new XmlNode(this, (string?)o.Attribute("class") ?? "?", o, tagfile: false);
                string id = (string?)o.Attribute("name") ?? "";
                _byId[id] = n; _objects.Add(n);
                top ??= id;
            }
        }
        else throw new InvalidDataException($"Unknown Havok XML root <{root.Name.LocalName}>.");
        Root = top != null && _byId.TryGetValue(top, out var r) ? r : null;
    }

    HkNode? Resolve(string? id)
    {
        id = id?.Trim();
        if (string.IsNullOrEmpty(id) || id == "null") return null;
        return _byId.TryGetValue(id, out var n) ? n : null;
    }

    static readonly Dictionary<string, int> Enums = new(StringComparer.Ordinal)
    {
        ["HK_UNKNOWN_ANIMATION"] = 0, ["HK_INTERLEAVED_ANIMATION"] = 1, ["HK_MIRRORED_ANIMATION"] = 2, ["HK_SPLINE_COMPRESSED_ANIMATION"] = 3,
        ["HK_QUANTIZED_COMPRESSED_ANIMATION"] = 4, ["HK_PREDICTIVE_COMPRESSED_ANIMATION"] = 5, ["HK_REFERENCE_POSE_ANIMATION"] = 6,
        ["NORMAL"] = 0, ["ADDITIVE_DEPRECATED"] = 1, ["ADDITIVE"] = 2, ["true"] = 1, ["false"] = 0,
    };

    static float ParseReal(string s)
    {
        s = s.Trim().Trim('(', ')');
        if (s.Length > 1 && s[0] == 'x' && uint.TryParse(s.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint bits))
            return BitConverter.UInt32BitsToSingle(bits);
        if (float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) return f;
        if (s.Contains("IND") || s.Contains("NAN", StringComparison.OrdinalIgnoreCase)) return float.NaN;
        if (s.Contains("INF", StringComparison.OrdinalIgnoreCase)) return s.StartsWith('-') ? float.NegativeInfinity : float.PositiveInfinity;
        throw new FormatException($"Not a number: '{s}'");
    }

    /// Text of an element without comments (tagfiles put the decimal value in a comment).
    static string Text(XElement e) => string.Concat(e.DescendantNodes().OfType<XText>().Select(t => t.Value + " "));
    static string[] Tokens(XElement e) => Text(e).Replace("(", " ").Replace(")", " ").Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    sealed class XmlNode(HkXml doc, string cls, XElement el, bool tagfile) : HkNode
    {
        public override string Class => cls;
        public override string Id => (string?)el.Attribute("id") ?? (string?)el.Attribute("name") ?? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(el).ToString();
        XElement? M(string member) => el.Elements().FirstOrDefault(e => (string?)e.Attribute("name") == member);

        public override int Int(string member)
        {
            var e = M(member);
            if (e == null) return 0;
            string t = Text(e).Trim();
            if (Enums.TryGetValue(t, out int v)) return v;
            return int.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) ? v : (int)ParseReal(t);
        }
        public override float Real(string member) => M(member) is { } e ? ParseReal(Text(e)) : 0;
        public override string? Str(string member) => M(member) is { } e ? Text(e).Trim() : null;
        public override Vector4 Vec4(string member)
        {
            var e = M(member);
            if (e == null) return Vector4.Zero;
            var t = Tokens(e).Select(ParseReal).Concat([0f, 0f, 0f, 0f]).ToArray();
            return new Vector4(t[0], t[1], t[2], t[3]);
        }
        public override HkNode? Ref(string member) => M(member) is { } e ? doc.Resolve(Text(e)) : null;

        public override List<HkNode?> RefArray(string member)
        {
            var e = M(member);
            if (e == null) return [];
            var refs = e.Elements("ref").ToList();
            if (refs.Count > 0) return refs.Select(r => doc.Resolve(r.Value)).ToList();
            return Tokens(e).Select(doc.Resolve).ToList();
        }

        public override List<HkNode> StructArray(string member, string structClass)
        {
            var e = M(member);
            if (e == null) return [];
            var res = new List<HkNode>();
            foreach (var c in e.Elements())
            {
                if (c.Name.LocalName is "struct" or "hkobject") res.Add(new XmlNode(doc, structClass, c, tagfile));
                else if (c.Name.LocalName == "ref" && doc.Resolve(c.Value) is { } r) res.Add(r);
            }
            if (res.Count == 0 && !tagfile)
                foreach (var id in Tokens(e)) if (doc.Resolve(id) is { } r) res.Add(r);
            return res;
        }

        float[] Floats(string member) => M(member) is { } e ? Tokens(e).Select(ParseReal).ToArray() : [];
        long[] Ints(string member) => M(member) is { } e ? Tokens(e).Select(t => long.Parse(t, CultureInfo.InvariantCulture)).ToArray() : [];

        public override short[] I16Array(string member) => Ints(member).Select(v => (short)v).ToArray();
        public override uint[] U32Array(string member) => Ints(member).Select(v => (uint)v).ToArray();
        public override byte[] U8Array(string member) => Ints(member).Select(v => (byte)v).ToArray();
        public override Vector4[] Vec4Array(string member)
        {
            var f = Floats(member);
            var r = new Vector4[f.Length / 4];
            for (int i = 0; i < r.Length; i++) r[i] = new Vector4(f[4 * i], f[4 * i + 1], f[4 * i + 2], f[4 * i + 3]);
            return r;
        }
        public override QsTransform[] QsArray(string member)
        {
            var e = M(member);
            if (e == null) return [];
            var f = Floats(member);
            int n = (int?)e.Attribute("size") ?? (int?)e.Attribute("numelements") ?? 0;
            // tagfile vec12: t(4) r(4) s(4); packfile: (x y z)(x y z w)(x y z)
            int stride = n > 0 && f.Length == n * 12 ? 12 : n > 0 && f.Length == n * 10 ? 10 : f.Length % 12 == 0 ? 12 : 10;
            var r = new QsTransform[f.Length / stride];
            for (int i = 0; i < r.Length; i++)
            {
                int b = i * stride;
                if (stride == 12) r[i] = new QsTransform(new(f[b], f[b + 1], f[b + 2]), new(f[b + 4], f[b + 5], f[b + 6], f[b + 7]), new(f[b + 8], f[b + 9], f[b + 10]));
                else r[i] = new QsTransform(new(f[b], f[b + 1], f[b + 2]), new(f[b + 3], f[b + 4], f[b + 5], f[b + 6]), new(f[b + 7], f[b + 8], f[b + 9]));
            }
            return r;
        }
    }
}
