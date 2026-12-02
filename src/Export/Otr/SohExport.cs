using OotModStudio.Export.N64;
using OotModStudio.Import;

namespace OotModStudio.Export.Otr;

public enum ShipArchive { O2r, Otr }

/// Writes an <see cref="N64Program"/> as Ship of Harkinian (OoT) / 2 Ship 2 Harkinian (MM) resources:
///  - the limb display lists under the vanilla names the player object uses (gLinkAdultWaistNearDL, gLinkHumanHeadDL,
///    ...), so the game and every actor that draws Link's parts pick them up, plus the plain hand variants;
///  - textures, palettes, vertex arrays and material lists as new resources next to them;
///  - the skeleton (vanilla joints, LOD limbs pointing at those lists).
/// Display lists reference resources by the CRC64 of their path (the OTR forms of G_SETTIMG / G_VTX / G_DL); the
/// limbs' segment 0x0D matrices work as on the N64 (the game sets the segment).
public static class SohExport
{
    public const string Prefix = "ootmodstudio_";

    /// <param name="LeftOutTriangles">the model's own triangles the export leaves out on purpose (the sheath limb, where
    /// the game draws the equipped sword's sheath); a read-back has that many fewer.</param>
    /// <param name="GameLists">display lists the skeleton points at that are the game's own (not in this pack).</param>
    public sealed record Result(Dictionary<string, byte[]> Resources, List<string> Notes, string SkeletonPath,
                                int LeftOutTriangles = 0, IReadOnlySet<string>? GameLists = null);

    public static Result Build(N64Program prog, N64ExportOptions opt, bool writeSkeleton = true)
    {
        var ch = prog.Character;
        string obj = ch.ResourceObject + "/";
        string alt = opt.AltAssets ? "alt/" : "";
        var res = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var notes = new List<string>();
        void Put(string path, byte[] data) => res[alt + path] = data;

        string texPath(int i) => obj + Prefix + prog.Textures[i].Name;
        string palPath(int i) => obj + Prefix + prog.Textures[i].Name + "_tlut";
        string vtxPath(int i) => obj + Prefix + "vtx_" + i.ToString("00");
        string matPath(int i) => obj + Prefix + prog.Materials[i].Name;

        for (int i = 0; i < prog.Textures.Count; i++)
        {
            var t = prog.Textures[i];
            Put(texPath(i), OtrResourceWriter.Texture(t.LusType, t.W, t.H, t.Data));
            if (t.Palette != null) Put(palPath(i), OtrResourceWriter.Texture(2, t.Palette.Length / 2, 1, t.Palette));
        }
        for (int i = 0; i < prog.VertexBuffers.Count; i++)
            if (prog.VertexBuffers[i].Length > 0) Put(vtxPath(i), OtrResourceWriter.Vertices(prog.VertexBuffers[i]));

        IEnumerable<OtrResourceWriter.Command> Cmds(DlProgram dl)
        {
            foreach (var op in dl.Ops)
            {
                switch (op.Ref)
                {
                    case RefKind.Texture: yield return new(op.W0 & 0x00FFFFFF | 0x20000000, 0, Crc64.Hash(texPath(op.Id))); break;
                    case RefKind.Palette: yield return new(op.W0 & 0x00FFFFFF | 0x20000000, 0, Crc64.Hash(palPath(op.Id))); break;
                    case RefKind.Vertex: yield return new(op.W0 & 0x00FFFFFF | 0x32000000, (uint)op.Offset, Crc64.Hash(vtxPath(op.Id))); break;
                    case RefKind.Material: yield return new(0x31000000, 0, Crc64.Hash(matPath(op.Id))); break;
                    case RefKind.Empty: break;
                    default: yield return new(op.W0, op.W1); break;
                }
            }
        }
        for (int i = 0; i < prog.Materials.Count; i++) Put(matPath(i), OtrResourceWriter.DisplayList(matPath(i), Cmds(prog.Materials[i].Setup)));

        // limb lists under the vanilla names (near and far get the same list)
        var limbNear = new string[N64Character.LimbCount];
        var limbFar = new string[N64Character.LimbCount];
        var emptyLimb = obj + Prefix + "empty";
        bool needEmpty = false;
        int leftOut = 0;
        var gameLists = new HashSet<string>(StringComparer.Ordinal);
        for (int limb = 0; limb < N64Character.LimbCount; limb++)
        {
            var names = ch.LimbDlNames[limb];
            if (prog.Limbs[limb] is not { } dl) continue;
            if (names.Length == 0)
            {
                // the sheath limb: the game draws its equipment lists there; the model's own geometry for it is dropped
                if (dl.Triangles > 0) notes.Add($"{dl.Triangles} triangle(s) on the {ch.LimbName(limb)} limb are left out (the game draws the sword sheath there)");
                leftOut += dl.Triangles;
                if (ch.Game == N64Game.OcarinaOfTime)
                {
                    // the vanilla sheath lists (the player replaces them with the equipped sword/shield anyway)
                    string p = ch.Id == N64CharacterId.OotAdultLink ? "gLinkAdult" : "gLinkChild";
                    limbNear[limb] = obj + p + "SheathNearDL"; limbFar[limb] = obj + p + "SheathFarDL";
                    gameLists.Add(alt + limbNear[limb]); gameLists.Add(alt + limbFar[limb]);
                }
                else { limbNear[limb] = limbFar[limb] = emptyLimb; needEmpty = true; }
                continue;
            }
            foreach (var n in names) Put(obj + n, OtrResourceWriter.DisplayList(obj + n, Cmds(dl)));
            limbNear[limb] = obj + names[0];
            limbFar[limb] = obj + names[^1];
        }
        if (needEmpty) Put(emptyLimb, OtrResourceWriter.DisplayList(emptyLimb, [new(0xDF000000, 0)]));
        foreach (var (name, limb) in ch.HandDls)
            if (prog.Limbs[limb] is { } dl) Put(obj + name, OtrResourceWriter.DisplayList(obj + name, Cmds(dl)));
        if (opt.HeldItemHands == HeldItemHands.ModelHands)
        {
            foreach (var (name, limb) in ch.HeldItemHandDls)
                if (prog.Limbs[limb] is { } dl) Put(obj + name, OtrResourceWriter.DisplayList(obj + name, Cmds(dl)));
            notes.Add($"{ch.HeldItemHandDls.Length} held-item hand lists replaced by the model's hands: held items are not drawn");
        }
        else notes.Add($"{ch.HeldItemHandDls.Length} hand-holding-an-item lists keep the vanilla hand (the item is part of that list)");

        // skeleton: vanilla joints, LOD limbs on the lists above
        string skelName = ch.Id switch { N64CharacterId.OotAdultLink => "gLinkAdultSkel", N64CharacterId.OotChildLink => "gLinkChildSkel", _ => "gLinkHumanSkel" };
        string skelPath = obj + skelName;
        if (writeSkeleton)
        {
            var sk = ch.Skeleton();
            var limbPaths = new List<string>();
            for (int i = 0; i < N64Character.LimbCount; i++)
            {
                var l = sk.Limbs[i];
                string lp = obj + Prefix + $"{skelName}Limb_{i:00}";
                limbPaths.Add(lp);
                Put(lp, OtrResourceWriter.Limb((short)l.JointPos.X, (short)l.JointPos.Y, (short)l.JointPos.Z, (byte)l.Child, (byte)l.Sibling,
                                               limbNear[i] ?? "", limbFar[i] ?? ""));
            }
            Put(skelPath, OtrResourceWriter.Skeleton(limbPaths, N64Character.DlCount));
        }
        notes.Add($"{res.Count} resources under {alt}{ch.ResourceObject}");
        return new Result(res, notes, alt + skelPath, leftOut, gameLists);
    }

    public sealed record Check(bool Ok, string Line, List<string> Problems, List<string> Notes);

    /// The `export-o2r` self-check: the pack read back by the app's SoH importer must hold every triangle written,
    /// less those left out on purpose (<see cref="Result.LeftOutTriangles"/>), within 2%. A reader warning that only
    /// says one of the game's own lists (the vanilla sheath) isn't in this pack is a note: no SoH game archive is
    /// needed to export, and SoH has those lists. Any other missing list is a problem. Triangles the reader keeps out
    /// of its meshes because the game never shows them (<see cref="SourceModel.TrianglesLeftOut"/>) count as present.
    public static Check SelfCheck(N64Program prog, Result res, SourceModel readBack)
    {
        var problems = new List<string>();
        var notes = new List<string>();
        foreach (var w in readBack.Warnings)
        {
            var game = res.GameLists?.FirstOrDefault(g => w.Contains(" " + g + " ", StringComparison.Ordinal)
                                                          || w.Contains(" " + OtrPathWithoutAlt(g) + " ", StringComparison.Ordinal));
            if (game != null && w.Contains("isn't in the pack", StringComparison.Ordinal))
                notes.Add($"{OtrPathWithoutAlt(game)} is the game's own list (SoH has it; it isn't in this pack)");
            else if (w.Contains("isn't in the pack", StringComparison.Ordinal) || w.Contains("isn't in the archive", StringComparison.Ordinal))
                problems.Add(w);
            else notes.Add(w);
        }
        int expected = Math.Max(0, prog.Triangles - res.LeftOutTriangles);
        int got = readBack.TriangleCount + readBack.TrianglesLeftOut;   // the reader's unseen stand-ins are in the pack
        bool ok = got >= expected * 0.98 && problems.Count == 0;
        string line = ok
            ? $"{got:N0} triangles read back of {expected:N0} expected" + (res.LeftOutTriangles > 0 ? $" ({prog.Triangles:N0} written less {res.LeftOutTriangles:N0} left out on purpose)" : "")
            : got < expected * 0.98 ? $"{got:N0} triangles read back, {expected:N0} expected" + (res.LeftOutTriangles > 0 ? $" ({prog.Triangles:N0} written less {res.LeftOutTriangles:N0} left out on purpose)" : "")
            : $"{problems.Count} list(s) of this pack couldn't be found";
        return new Check(ok, line, problems, notes);
    }

    static string OtrPathWithoutAlt(string p) => p.StartsWith("alt/", StringComparison.Ordinal) ? p[4..] : p;

    public static void Write(string file, Result r, ShipArchive kind)
    {
        if (kind == ShipArchive.Otr) MpqWriter.Write(file, r.Resources);
        else O2rWriter.Write(file, r.Resources);
    }

    public static ShipArchive KindOf(string file) =>
        Path.GetExtension(file).Equals(".otr", StringComparison.OrdinalIgnoreCase) ? ShipArchive.Otr : ShipArchive.O2r;
}
