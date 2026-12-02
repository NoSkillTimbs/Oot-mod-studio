using Syroot.NintenTools.NSW.Bfres;

namespace OotModStudio.Preview;

/// Tests/probes: a game material's raw render info, shader options and sampler assigns as text (read only).
internal static class MaterialProbe
{
    public static IEnumerable<(int Index, string Name, string Text)> Describe(byte[] plainBfres, Func<string, bool> filter)
    {
        var res = ResLoader.Load(plainBfres);
        if (res.Models.Count == 0) yield break;
        var mdl = res.Models[0];
        for (int i = 0; i < mdl.Materials.Count; i++)
        {
            var m = mdl.Materials[i];
            if (m.Name == null || !filter(m.Name)) continue;
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("    render: " + string.Join(", ", (m.RenderInfos ?? []).Select(ri => ri.Name + "=" + Value(ri))));
            if (m.ShaderAssign is { } sa)
            {
                sb.AppendLine($"    shader: {sa.ShadingModelName} / {sa.ShaderArchiveName}");
                sb.AppendLine("    options: " + string.Join(" ", Enumerable.Range(0, sa.ShaderOptions.Count).Select(q => sa.ShaderOptionDict.GetKey(q) + "=" + sa.ShaderOptions[q])));
                sb.AppendLine("    samplers: " + string.Join(" ", Enumerable.Range(0, sa.SamplerAssigns.Count).Select(q => sa.SamplerAssignDict.GetKey(q) + "=" + sa.SamplerAssigns[q])));
            }
            yield return (i, m.Name, sb.ToString());
        }

        static string Value(RenderInfo ri)
        {
            try
            {
                return ri.Type switch
                {
                    RenderInfoType.String => string.Join("|", ri.GetValueStrings()),
                    RenderInfoType.Int32 => string.Join("|", ri.GetValueInt32s()),
                    _ => string.Join("|", ri.GetValueSingles()),
                };
            }
            catch { return "?"; }
        }
    }
}
