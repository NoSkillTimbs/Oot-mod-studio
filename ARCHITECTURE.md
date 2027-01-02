# Architecture

OoT Mod Studio separates its game-data and mod-pipeline logic (`OotModStudio.Core`) from the Windows desktop interface (`OotModStudio`), so the same core engine serves the WinForms app, headless CLI automation, and external front-ends without duplicating business logic.

## Layered architecture

```mermaid
flowchart TB
    subgraph L1["1. Clients"]
        direction LR
        C1["WinForms Desktop App"]
        C2["CLI / CI"]
        C3["External UIs<br/>Tauri, Godot, Avalonia in separate repos"]
    end

    subgraph L2["2. Adapters / Transports"]
        direction LR
        A1["OotModStudio.csproj<br/>In-process WinForms + OpenTK host"]
        A2["External host adapters<br/>CLI wrapper, IPC / JSON-RPC bridge"]
    end

    subgraph L3["3. Client-Agnostic Core Interface"]
        direction LR
        I1["Studio, Cli, CliHostHooks, ModLibrary, ModelSwap, ScheduleSession, AudioCatalog<br/>Workspace, catalog, and import entry points"]
    end

    subgraph L4["4. OotModStudio.Core (class library)"]
        direction LR
        D1["Containers and RESTBL<br/>BFRES, BNTX, SARC, NUP, Zstd"]
        D2["3D Models and Textures<br/>Import, skeleton fit, animation retargeting, texture codec"]
        D3["Game Data and Mods<br/>Dialogue, schedules, audio/Opus, install and conflict checks"]
    end

    subgraph L5["5. Runtime Tools and NuGet"]
        direction LR
        R1["User-downloaded tools via RequiredTools<br/>Switch Toolbox, RESTBL Calculator"]
        R2["NuGet packages<br/>ZstdSharp.Port, YamlDotNet, AssimpNetter, BCnEncoder.Net<br/>NVorbis, Concentus, System.IO.Hashing"]
    end

    L1 --> L2 --> L3 --> L4 --> L5
```

## Two-project boundary

`OotModStudio.slnx` builds two projects sharing the repository root:

* **`OotModStudio.Core.csproj`** — class library containing all UI-independent domain code: `src/**/*.cs` excluding the Windows host paths below, plus three pure domain helpers (`src/Gui/Catalog/PartGroups.cs`, `src/Gui/Catalog/ClipPlayback.cs`, and `src/Preview/Render/JointPoses.cs`). It owns the core NuGet dependencies and grants `InternalsVisibleTo` to `OotModStudio` and `OotModStudio.Tests`.
* **`OotModStudio.csproj`** — Windows desktop `WinExe` referencing `OotModStudio.Core.csproj`. It compiles only the Windows UI, OpenGL, and live-game capture host files:
  * `src/Gui/**/*.cs` (excluding `PartGroups.cs` and `ClipPlayback.cs`)
  * `src/Preview/Render/**/*.cs` (OpenTK viewport, shaders, and offscreen rendering, excluding `JointPoses.cs`)
  * `src/Gameplay/**/*.cs` (Win32 process memory & window capture for gameplay inspection)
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

Switch Toolbox (Syroot BFRES/BNTX assemblies) and the RESTBL Calculator (`RestblCalculator.Core`, `RstbSharp`, `SarcSharp`, `ZsDicSharp`) are downloaded by the user and are never committed to source or distributed in build outputs:

* **Build time:** `Directory.Build.props` points `$(ToolRefs)` at `../OotModStudio.Refs/`. When that folder is empty, `build/ToolRefs.targets` downloads the official releases once and extracts reference copies there.
* **No redistribution:** Every tool `<Reference>` sets `<Private>false</Private>`, so MSBuild compiles against the reference copies without ever copying any tool DLL into `bin/` or publish outputs.
* **Run time:** `RequiredTools` (`src/Tools/RequiredTools.cs`) registers an `AssemblyLoadContext.Default.Resolving` handler in a `[ModuleInitializer]`, loading the user's installed copies on demand.

## Next steps toward cross-platform Core

In this structural split, `OotModStudio.Core.csproj` temporarily retains `net10.0-windows` and `UseWindowsForms=true`. No Core file uses WinForms controls — only six image and font helpers (`ImageFiles`, `Png`, `GltfExporter`, `TextBoxPainter`, `TextBoxAssets`, `GameFont`) still rely on `System.Drawing`, and `GameFont` (`src/Dialogue/TextBox/GameFont.cs`) also P/Invokes Windows `gdi32.dll` (`AddFontMemResourceEx`, `GetGlyphOutlineW`, etc.).

Follow-up changes will:

1. Replace the remaining `System.Drawing` and `gdi32.dll` image/font calls in Core with cross-platform implementations.
2. Remove `UseWindowsForms`, retarget `OotModStudio.Core` to pure `net10.0`, and enforce `CA1416` platform-compatibility checks on Core.
3. Enable native headless CLI and CI runs on Linux and macOS, allowing external client repositories (such as Tauri, Godot, or Avalonia front-ends) to reference `OotModStudio.Core` directly without adding alternative UI stacks to this repository.
