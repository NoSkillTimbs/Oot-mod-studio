using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OotModStudio.Workspace;

namespace OotModStudio.Import.Source;

/// Reads .blend files by having Blender (headless) export them to GLB, which keeps the skeleton, skin weights,
/// material colours and packed/linked textures (FBX export drops packed images and most material colours).
/// Results are cached by the .blend's path and modification time, so an unchanged file converts once.
public static class BlendConverter
{
    /// Set from the app's settings; otherwise common install folders are searched.
    public static string? BlenderExe { get; set; }

    /// .blend, and Blender's backups of it (.blend1, .blend2, …).
    public static bool IsBlend(string file) => FileIdentification.IsBlend(file);

    public static string? FindBlender()
    {
        if (BlenderExe != null && File.Exists(BlenderExe)) return BlenderExe;
        var candidates = new List<string>();
        if (OperatingSystem.IsMacOS())
        {
            candidates.Add("/Applications/Blender.app/Contents/MacOS/Blender");
            candidates.Add("/opt/homebrew/bin/blender");
            candidates.Add("/usr/local/bin/blender");
            return candidates.FirstOrDefault(File.Exists);
        }
        if (!OperatingSystem.IsWindows())
        {
            candidates.Add("/usr/bin/blender");
            candidates.Add("/usr/local/bin/blender");
            return candidates.FirstOrDefault(File.Exists);
        }
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var bf = Path.Combine(root, "Blender Foundation");
            if (Directory.Exists(bf)) candidates.AddRange(Directory.EnumerateDirectories(bf).OrderByDescending(d => d).Select(d => Path.Combine(d, "blender.exe")));
            candidates.Add(Path.Combine(root, "Steam", "steamapps", "common", "Blender", "blender.exe"));
        }
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            candidates.Add(Path.Combine(drive.RootDirectory.FullName, "SteamLibrary", "steamapps", "common", "Blender", "blender.exe"));
            candidates.Add(Path.Combine(drive.RootDirectory.FullName, "Program Files", "Steam", "steamapps", "common", "Blender", "blender.exe"));
        }
        return candidates.FirstOrDefault(File.Exists);
    }

    static string CacheDir => Path.Combine(AppPaths.Local, "blend_cache");

    /// Bumped whenever the export script changes, so cached conversions made by an older script are redone.
    const int ScriptVersion = 3;

    const string Script = """
        import bpy, sys, json
        out = sys.argv[sys.argv.index('--') + 1]
        # objects hidden in Blender (eye icon, disabled for render, or in a hidden collection): the import screen starts
        # with these left out; they're still exported so they can be ticked back on
        hidden = []
        for o in bpy.data.objects:
            if o.type != 'MESH': continue
            try: vis = o.visible_get()
            except Exception: vis = not o.hide_get()
            if not vis or o.hide_render or o.hide_viewport: hidden.append(o.name)
        with open(out + '.hidden.json', 'w', encoding='utf-8') as fh: json.dump(hidden, fh)
        # make every object visible to the exporter (hidden collections would otherwise be skipped)
        for o in bpy.data.objects:
            try: o.hide_set(False)
            except Exception: pass
        args = dict(filepath=out, export_format='GLB', export_skins=True, export_apply=True,
                    export_animations=False, export_yup=True, export_image_format='AUTO')
        # vertex colours: Blender 4.2+ only exports them when a material reads them unless asked; older versions use export_colors
        props = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
        if 'export_vertex_color' in props: args['export_vertex_color'] = 'ACTIVE'
        if 'export_all_vertex_colors' in props: args['export_all_vertex_colors'] = True
        if 'export_colors' in props: args['export_colors'] = True
        bpy.ops.export_scene.gltf(**args)
        print('OOT_EXPORT_OK')
        """;

    /// Names of the mesh objects hidden in the .blend a GLB was converted from (written next to it by the export
    /// script); empty for other files or older conversions.
    public static IReadOnlyList<string> HiddenObjects(string glb)
    {
        try
        {
            var f = glb + ".hidden.json";
            return File.Exists(f) ? System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(f)) ?? [] : [];
        }
        catch { return []; }
    }

    /// Converts (or reuses the cached conversion of) a .blend to a .glb and returns its path.
    public static string ToGlb(string blend, IProgress<(double frac, string step)>? progress = null)
    {
        var exe = FindBlender() ?? throw new FileNotFoundException("Blender wasn't found. Install it, or set its path in Settings, to import .blend files.");
        var fi = new FileInfo(blend);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{ScriptVersion}|{fi.FullName.ToLowerInvariant()}|{fi.LastWriteTimeUtc.Ticks}|{fi.Length}")))[..16];
        Directory.CreateDirectory(CacheDir);
        string glb = Path.Combine(CacheDir, $"{Path.GetFileNameWithoutExtension(blend)}_{key}.glb");
        if (File.Exists(glb) && new FileInfo(glb).Length > 0) { progress?.Report((0.1, "using the cached Blender conversion")); return glb; }
        foreach (var old in Directory.EnumerateFiles(CacheDir, Path.GetFileNameWithoutExtension(blend) + "_*.glb*")) try { File.Delete(old); } catch { }

        string script = Path.Combine(CacheDir, "export_glb.py");
        File.WriteAllText(script, Script.Replace("\r\n", "\n"));
        progress?.Report((0.05, "Blender is exporting the .blend (this takes a few seconds)"));
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in new[] { "-b", fi.FullName, "--python", script, "--", glb }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Couldn't start Blender.");
        var stdout = p.StandardOutput.ReadToEndAsync(); var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(TimeSpan.FromMinutes(5))) { try { p.Kill(true); } catch { } throw new TimeoutException("Blender took longer than 5 minutes to export the file."); }
        string log = stdout.Result + stderr.Result;
        if (!log.Contains("OOT_EXPORT_OK") || !File.Exists(glb))
        {
            var last = string.Join(" | ", log.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(4));
            throw new InvalidOperationException($"Blender couldn't export {Path.GetFileName(blend)}: {last}");
        }
        progress?.Report((0.15, "converted"));
        return glb;
    }
}
