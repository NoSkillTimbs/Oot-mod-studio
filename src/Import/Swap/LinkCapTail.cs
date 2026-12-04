using System.Buffers.Binary;
using System.Text;

namespace OotModStudio.Import.Swap;

/// The parameter archive behind a cloth file (AAMP version 2, type "phcl"): a list of the simulation meshes (name, base
/// bone, twist settings, preset) and a list of the collidables (name, replaceable). Read into a tree and written back in
/// the game's own layout: values and texts are each stored once, in the order they are first used.
internal sealed class LinkCapTail
{
    public sealed class Param { public uint Hash; public byte Type; public byte[] Data = []; }
    public sealed class Obj { public uint Hash; public List<Param> Params = []; }
    public sealed class Lst { public uint Hash; public List<Lst> Lists = []; public List<Obj> Objects = []; }

    const uint MeshList = 0x5db0dd92, CollidableList = 0x066bac7e, NameParam = 0xfe11d138;
    /// The object names are a word and their number in the list; this is the checksum of each word.
    const uint MeshWord = 0xea36039a, CollidableWord = 0xa5eb1da0;
    const int Header = 0x30;

    readonly byte[] _head;
    readonly byte[] _type;
    public Lst Root { get; }

    public LinkCapTail(byte[] aamp)
    {
        if (aamp.Length < Header || Encoding.ASCII.GetString(aamp, 0, 4) != "AAMP") throw new InvalidDataException("The cloth file's settings aren't a parameter archive.");
        _head = aamp[..Header];
        int pio = (int)U32(aamp, 0x14);
        _type = aamp[Header..(Header + pio)];
        Root = ReadList(aamp, Header + pio);
    }

    static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));
    static int U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    static bool Text(byte type) => type is 0x07 or 0x08 or 0x0D or 0x0E or 0x14;

    static Lst ReadList(byte[] b, int o)
    {
        var l = new Lst { Hash = U32(b, o) };
        int lists = o + U16(b, o + 4) * 4, objects = o + U16(b, o + 8) * 4;
        for (int i = 0; i < U16(b, o + 6); i++) l.Lists.Add(ReadList(b, lists + i * 12));
        for (int i = 0; i < U16(b, o + 10); i++)
        {
            int at = objects + i * 8;
            var ob = new Obj { Hash = U32(b, at) };
            int pa = at + U16(b, at + 4) * 4;
            for (int k = 0; k < U16(b, at + 6); k++)
            {
                int p = pa + k * 8;
                uint v = U32(b, p + 4);
                byte type = (byte)(v >> 24);
                int data = p + (int)(v & 0xFFFFFF) * 4;
                int size = 4;
                if (Text(type)) size = Array.IndexOf(b, (byte)0, data) - data + 1;
                else if (type > 2) throw new InvalidDataException($"The cloth file's settings hold a value of a kind this can't copy ({type}).");
                ob.Params.Add(new Param { Hash = U32(b, p), Type = type, Data = b[data..(data + size)] });
            }
            l.Objects.Add(ob);
        }
        return l;
    }

    public Lst Meshes => Root.Lists.First(l => l.Hash == MeshList);
    public Lst Collidables => Root.Lists.First(l => l.Hash == CollidableList);

    public static string Name(Obj o) => Encoding.UTF8.GetString(o.Params.First(p => p.Hash == NameParam).Data).TrimEnd('\0');

    /// Adds a copy of another file's entry at the end of a list, under a name.
    public void Add(bool mesh, Obj like, string name)
    {
        var list = mesh ? Meshes : Collidables;
        var o = new Obj { Hash = Numbered(mesh ? MeshWord : CollidableWord, list.Objects.Count) };
        foreach (var p in like.Params) o.Params.Add(new Param { Hash = p.Hash, Type = p.Type, Data = p.Hash == NameParam ? Encoding.UTF8.GetBytes(name + "\0") : p.Data });
        list.Objects.Add(o);
    }

    /// The checksum of a word followed by a number, going on from the word's own checksum.
    static uint Numbered(uint word, int number)
    {
        uint c = ~word;
        foreach (byte ch in Encoding.ASCII.GetBytes(number.ToString()))
        {
            c ^= ch;
            for (int k = 0; k < 8; k++) c = (c >> 1) ^ ((c & 1) != 0 ? 0xEDB88320u : 0);
        }
        return ~c;
    }

    public byte[] Write()
    {
        // the lists breadth first, then every object in list order, then every parameter, the values, the texts
        var lists = new List<Lst> { Root };
        for (int i = 0; i < lists.Count; i++) lists.AddRange(lists[i].Lists);
        var objects = lists.SelectMany(l => l.Objects).ToList();
        int nParams = objects.Sum(o => o.Params.Count);
        int listAt = Header + _type.Length, objAt = listAt + lists.Count * 12, parAt = objAt + objects.Count * 8, dataAt = parAt + nParams * 8;
        var values = new MemoryStream(); var texts = new MemoryStream();
        var valueAt = new Dictionary<string, int>(StringComparer.Ordinal); var textAt = new Dictionary<string, int>(StringComparer.Ordinal);
        int Put(byte[] d, bool text)
        {
            var (ms, at) = text ? (texts, textAt) : (values, valueAt);
            string key = Convert.ToHexString(d);
            if (at.TryGetValue(key, out int o)) return o;
            at[key] = o = (int)ms.Length;
            ms.Write(d);
            while (ms.Length % 4 != 0) ms.WriteByte(0);
            return o;
        }
        var places = objects.SelectMany(o => o.Params).Select(p => (p, Text: Text(p.Type), At: Put(p.Data, Text(p.Type)))).ToList();
        int textBase = dataAt + (int)values.Length;
        int end = textBase + (int)texts.Length;
        var res = new byte[(end + 15) & ~15];   // the cloth file pads it to 16
        _head.CopyTo(res, 0); _type.CopyTo(res, Header);
        void W32(int o, uint v) => BinaryPrimitives.WriteUInt32LittleEndian(res.AsSpan(o), v);
        void W16(int o, int v) => BinaryPrimitives.WriteUInt16LittleEndian(res.AsSpan(o), (ushort)v);
        int child = 1, firstObj = 0, firstPar = 0;
        for (int i = 0; i < lists.Count; i++)
        {
            int o = listAt + i * 12;
            W32(o, lists[i].Hash);
            W16(o + 4, (listAt + child * 12 - o) / 4); W16(o + 6, lists[i].Lists.Count);
            W16(o + 8, (objAt + firstObj * 8 - o) / 4); W16(o + 10, lists[i].Objects.Count);
            child += lists[i].Lists.Count; firstObj += lists[i].Objects.Count;
        }
        for (int i = 0; i < objects.Count; i++)
        {
            int o = objAt + i * 8;
            W32(o, objects[i].Hash); W16(o + 4, (parAt + firstPar * 8 - o) / 4); W16(o + 6, objects[i].Params.Count);
            firstPar += objects[i].Params.Count;
        }
        for (int i = 0; i < places.Count; i++)
        {
            int o = parAt + i * 8;
            int data = (places[i].Text ? textBase : dataAt) + places[i].At;
            W32(o, places[i].p.Hash); W32(o + 4, (uint)places[i].p.Type << 24 | (uint)((data - o) / 4));
        }
        values.ToArray().CopyTo(res, dataAt); texts.ToArray().CopyTo(res, textBase);
        W32(0x0C, (uint)end); W32(0x18, (uint)lists.Count); W32(0x1C, (uint)objects.Count); W32(0x20, (uint)nParams);
        W32(0x24, (uint)values.Length); W32(0x28, (uint)texts.Length);
        return res;
    }
}
