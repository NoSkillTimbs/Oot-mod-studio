using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Anim;

/// Exports a .blend's armature and actions to GLB with headless Blender (the model importer's conversion leaves
/// animations out). Cached next to the model conversions until the .blend changes.
public static class BlendAnimExport
{
    const int ScriptVersion = 1;
    const string Script = """
        import bpy, sys
        out = sys.argv[sys.argv.index('--') + 1]
        args = dict(filepath=out, export_format='GLB', export_animations=True, export_yup=True, export_skins=True)
        props = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
        if 'export_animation_mode' in props: args['export_animation_mode'] = 'ACTIONS'
        if 'export_force_sampling' in props: args['export_force_sampling'] = True
        if 'export_frame_step' in props: args['export_frame_step'] = 1
        if 'export_anim_slide_to_zero' in props: args['export_anim_slide_to_zero'] = True
        # rest pose = the armature's rest, not the current frame
        for ob in bpy.data.objects:
            if ob.type == 'ARMATURE' and ob.data: ob.data.pose_position = 'POSE'
        bpy.ops.export_scene.gltf(**args)
        print('OOT_ANIM_EXPORT_OK')
        """;

    public static string ToGlb(string blend, IProgress<(double, string)>? progress = null)
    {
        var exe = Source.BlendConverter.FindBlender() ?? throw new FileNotFoundException("Blender wasn't found. Install it, or set its path in Settings, to import .blend files.");
        var fi = new FileInfo(blend);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"anim{ScriptVersion}|{fi.FullName.ToLowerInvariant()}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}")))[..16];
        string dir = Path.Combine(AppPaths.Local, "blend_cache");
        Directory.CreateDirectory(dir);
        string glb = Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(blend)}_anim_{key}.glb");
        if (File.Exists(glb) && new FileInfo(glb).Length > 0) return glb;
        string script = Path.Combine(dir, "export_anim_glb.py");
        File.WriteAllText(script, Script.Replace("\r\n", "\n"));
        progress?.Report((0.05, "Blender is exporting the .blend's animations"));
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-b", fi.FullName, "--python", script, "--", glb }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start Blender.");
        var so = p.StandardOutput.ReadToEndAsync(); var se = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { try { p.Kill(true); } catch { } throw new TimeoutException("Blender took longer than 5 minutes."); }
        string log = so.Result + se.Result;
        if (!log.Contains("OOT_ANIM_EXPORT_OK") || !File.Exists(glb))
            throw new InvalidOperationException($"Blender couldn't export {Path.GetFileName(blend)}: " + string.Join(" | ", log.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(4)));
        return glb;
    }
}
