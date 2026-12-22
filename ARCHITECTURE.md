# Architecture

OoT Mod Studio separates its game-data and mod-pipeline logic (`OotModStudio.Core`) from the Windows desktop interface (`OotModStudio`), so the same core engine serves the WinForms app, headless CLI automation, and external front-ends without duplicating business logic.

## Layered architecture

```text
+-------------------------------------------------------------------------+
| 1. Clients                                                              |
|    WinForms Desktop App  |  CLI / CI  |  External UIs (Tauri, Godot,    |
|                          |            |  Avalonia in separate repos)    |
+-------------------------------------------------------------------------+
                                   |
                                   v
+-------------------------------------------------------------------------+
| 2. Adapters / Transports                                                |
|    OotModStudio.csproj (in-process WinForms + OpenTK host)              |
|    External host adapters (CLI wrapper, IPC / JSON-RPC bridge, etc.)    |
+-------------------------------------------------------------------------+
                                   |
                                   v
+-------------------------------------------------------------------------+
| 3. Client-Agnostic Core Interface                                       |
|    Studio, Cli, CliHostHooks, ModLibrary, ModelSwap, ScheduleSession,   |
|    AudioCatalog, and workspace/catalog/import entry points              |
+-------------------------------------------------------------------------+
                                   |
                                   v
+-------------------------------------------------------------------------+
| 4. OotModStudio.Core (class library)                                    |
|    BFRES/BNTX/SARC/NUP/Zstd containers, RESTBL generation, 3D model     |
|    import & skeleton fit, animation retargeting, texture codec,         |
|    dialogue, schedules, audio/Opus, mod install & conflict checks       |
+-------------------------------------------------------------------------+
                                   |
                                   v
+-------------------------------------------------------------------------+
| 5. Runtime Tools & NuGet                                                |
|    User-downloaded Switch Toolbox & RESTBL Calculator (loaded at run    |
|    time via RequiredTools) + ZstdSharp.Port, YamlDotNet, AssimpNet,     |
|    BCnEncoder.Net, NVorbis, Concentus, System.IO.Hashing                |
+-------------------------------------------------------------------------+
```

## Two-project boundary

`OotModStudio.slnx` builds two projects sharing the repository root:

* **`OotModStudio.Core.csproj`** — class library containing all UI-independent domain code: `src/**/*.cs` excluding the Windows host paths below, plus two pure domain helpers (`src/Gui/Catalog/PartGroups.cs` and `src/Gui/Catalog/ClipPlayback.cs`). It owns the core NuGet dependencies and grants `InternalsVisibleTo` to `OotModStudio` and `OotModStudio.Tests`.
* **`OotModStudio.csproj`** — Windows desktop `WinExe` referencing `OotModStudio.Core.csproj`. It compiles only the Windows UI and OpenGL host files:
  * `src/Gui/**/*.cs` (excluding `PartGroups.cs` and `ClipPlayback.cs`)
  * `src/Preview/Render/**/*.cs` (OpenTK viewport, shaders, and offscreen rendering)
  * `src/Program.cs`
  * `src/Workspace/DesktopShortcut.cs`, `NewBuildShortcut.cs`, and `SingleInstance.cs`
  It adds `OpenTK` and `OpenTK.GLControl`, the application icon, licence copies, and embedded guide artwork.

### Why `src/` paths stay in place

Both `.csproj` files use explicit `<Compile>` lists over the existing `src/` tree rather than moving files into separate top-level project folders. Keeping paths stable preserves `git blame` history, avoids merge conflicts with active feature work, and maintains full type and namespace compatibility with the external `OotModStudio.Tests` project.

`Directory.Build.props` isolates each project's intermediate output under `obj/<ProjectName>/` (preventing `project.assets.json` collisions) and excludes `bin/**` and `obj/**` from default item globs, while keeping `OotModStudio`'s default output path (`bin/<Configuration>/net10.0-windows/`) unchanged. Because both `.csproj` files sit at the repository root, pass an explicit target to `dotnet`:

```
dotnet build OotModStudio.slnx -c Release
dotnet publish OotModStudio.csproj -c Release -r win-x64 --self-contained false
```

## Headless CLI and host hooks

`src/Cli.cs` and the domain CLI modules live in `OotModStudio.Core`, keeping non-visual commands free of WinForms and OpenGL dependencies.

Commands that need offscreen 3D rendering, GDI+ drawing, or WinForms screenshots (such as model renders, contact sheets, schedule timelines, and UI theme selection) invoke optional delegates on `CliHostHooks` (`src/CliHostHooks.cs`):

* **Windows desktop host:** `Program.Main` calls `Gui.WindowsCliHost.Register()` (`src/Gui/WindowsCliHost.cs`) before running `Cli.Run(args)`, supplying the OpenTK/WinForms implementations.
* **Headless hosts:** Hooks remain `null`. Non-visual commands run normally; calling a render or screenshot command fails cleanly via `CliHostHooks.Require` with `PlatformNotSupportedException`.

## Required tools and compile-time references

Switch Toolbox (Syroot BFRES/BNTX assemblies and `tegra_swizzle_x64.dll`) and the RESTBL Calculator (`RestblCalculator.Core`, `RstbSharp`, `SarcSharp`, `ZsDicSharp`) are downloaded by the user and are never committed to source or distributed in build outputs:

* **Build time:** `Directory.Build.props` points `$(ToolRefs)` at `../OotModStudio.Refs/`. When that folder is empty, `build/ToolRefs.targets` downloads the official releases once and extracts reference copies there.
* **No redistribution:** Every tool `<Reference>` sets `<Private>false</Private>`, so MSBuild compiles against the reference copies without ever copying any tool DLL into `bin/` or publish outputs.
* **Run time:** `RequiredTools` (`src/Tools/RequiredTools.cs`) registers an `AssemblyLoadContext.Default.Resolving` handler and a native DLL resolver in a `[ModuleInitializer]`, loading the user's installed copies on demand.

## Next steps toward cross-platform Core

In this structural split, `OotModStudio.Core.csproj` temporarily retains `net10.0-windows` and `UseWindowsForms=true`. No Core file uses WinForms controls — only six image and font helpers (`ImageFiles`, `Png`, `GltfExporter`, `TextBoxPainter`, `TextBoxAssets`, `GameFont`) still rely on `System.Drawing`, and `GameFont` (`src/Dialogue/TextBox/GameFont.cs`) also P/Invokes Windows `gdi32.dll` (`AddFontMemResourceEx`, `GetGlyphOutlineW`, etc.).

Follow-up changes will:

1. Replace the remaining `System.Drawing` and `gdi32.dll` image/font calls in Core with cross-platform implementations.
2. Remove `UseWindowsForms`, retarget `OotModStudio.Core` to pure `net10.0`, and enforce `CA1416` platform-compatibility checks on Core.
3. Enable native headless CLI and CI runs on Linux and macOS, allowing external client repositories (such as Tauri, Godot, or Avalonia front-ends) to reference `OotModStudio.Core` directly without adding alternative UI stacks to this repository.
