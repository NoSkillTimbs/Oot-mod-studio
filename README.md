# OoT Mod Studio

A Windows desktop tool for making and managing mods for the Nintendo Switch 2 release of *The Legend of Zelda: Ocarina of Time*.

## Features

* **Guide**
  * Step-by-step lessons on each tab, offered on the first visit and again from the Guide button
  * Every import setting explained: what it does and when to change it
* **Mods**
  * Library of your mods, with on/off, load order and conflict checks
  * One-click install that merges mods and builds the size table (RESTBL) from your own game files
  * Install countdown with Install now / Cancel, shown over the mod list
  * Mod check: warns about crashes, clipping and outdated files
* **Characters (player swaps)**
  * Put any game character on young or adult Link
  * Play as adult Link or young Link for the whole game
  * Tunic colours for Goron and Zora: checked on every character, red and blue always visible
  * Skirts tuned to the player's moves, with a warning when legs still show through
  * Link without his cap (Adult, Young and Dark Link), with his own hair and its physics
  * Hair over equipment, leave parts out, restore the game's model
  * Equipment editor: position of the sword, shield and mask, and a size for every piece including gauntlets and boots
* **Import**
  * 3D models (glb, fbx, N64 zobj) keep their own shape; the skeleton is fitted to them
  * Clip detection against worn gear, shown in the preview and the importer
  * Colour pipeline and mip checks
  * Item import (swords, shields and more), with Switch Toolbox repair
* **Preview**
  * 3D preview drawn as the game does: eye layers, worn gear, animation clips
  * Skeleton view
* **Animation**
  * Import animations and swap clips
  * Export one, several or all clips as GLB (for Blender) or as the game's own file
* **Schedules**
  * Day sheet of where each character is and when
  * Location slots per character, with dialogue sorted per place
  * Lines tab with "quoted" search and replace across all dialogue
* **Audio**
  * Browse and swap sounds per mod
* **Targets**
  * Lichii, Eden, Hookshot, Ocarina Reborn, Longshot 3.2
  * Code-patch mods, with a load-order check
* **Game files**
  * Reads an extracted romfs folder of your own dump; a .nup works too
* **Extras**
  * Command line for every main action (`OotModStudio.exe --help`)
  * Hyrule and Dark themes
  * Refresh button / F5 on every tab
* **Disabled for now:** N64 play-as export

## Upcoming features and fixes

* Tunic colour settings in the app's window (command line only for now)
* Swapped bodies fitted inside worn gauntlets and boots without clipping
* Legs showing for a moment through some long skirts
* Climbing stretch on some swapped characters (sleeve cloth)
* Skeleton drag and parts editor in the 3D preview
* Models tab: category chips and an Equipment sub-tab
* Top bar layout update
* Code-patch rebuild support for Longshot 3.2
* Schedules: Refresh re-reads the mod's schedule files
* Reduce face ghosting with DLSS (built, not yet confirmed in game)

## Requirements

The app needs two free tools made by other people, and includes neither:

* **Switch Toolbox**: https://github.com/KillzXGaming/Switch-Toolbox
* **RESTBL Calculator**: https://github.com/BladesawStudios/RSTBTool (also https://gamebanana.com/tools/24830)

When one is missing, a small window opens before the app and downloads both from their official releases, or lets you choose copies you already have. `OotModStudio.exe tools install` does the same from the command line.

You also need your own dump of the game (see below).

## This repository contains no game data

The repository holds the app's source only. It contains no game files, no extracted game data and no mods. To use the app you need **your own, legally obtained dump of the game**; point the app at it in Settings (or with `OotModStudio.exe config`). Everything the app reads from the dump stays on your machine.

## Status

Work in progress. The automated test project is not included in this repository.

**The N64 play-as export is disabled until further notice.** The N64 import (reading N64 play-as models) is unchanged.

## Libraries a build needs

The project compiles against reference copies of the two tools' libraries, kept outside the project in `..\OotModStudio.Refs` (property `ToolRefs`). When that folder is empty, `build\ToolRefs.targets` downloads the tools' official releases once and takes the libraries out. They are never copied into a build: the app loads them from your downloads when it runs.

## Build

Requirements: Windows and the .NET 10 SDK.

```
dotnet build OotModStudio.slnx -c Release
```

Run `bin\Release\net10.0-windows\OotModStudio.exe` for the window, or add `--help` for the command line.

A ReadyToRun (ahead-of-time compiled, faster start-up) build, framework-dependent:

```
dotnet publish OotModStudio.csproj -c Release -r win-x64 --self-contained false
```

NuGet packages (restored by the build): ZstdSharp.Port, YamlDotNet, System.IO.Hashing, OpenTK, OpenTK.GLControl, BCnEncoder.Net, AssimpNetter (6.0.6), NVorbis. See `NOTICE.md` for code adapted from other projects.

Settings are stored under `%APPDATA%\OotModStudio` (and caches under `%LOCALAPPDATA%\OotModStudio`).

## Licence

OoT Mod Studio is free software under the GNU Affero General Public License v3.0. See `LICENSE`.
Third-party components and their licences are listed in `NOTICE.md`.

This is an unofficial fan-made tool. It is not affiliated with or endorsed by Nintendo.

