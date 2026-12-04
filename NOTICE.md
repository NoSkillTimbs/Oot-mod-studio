# Third-party notices

OoT Mod Studio is licensed under the GNU Affero General Public License v3.0 (see `LICENSE`).
It uses the components below. The licence texts are in `THIRD-PARTY-LICENSES.txt`.

## Ryujinx: ASTC texture decoder (MIT)
Used for: `src/Preview/Textures` (ASTCDecoder.cs, ASTCDecoderException.cs, ASTCPixel.cs, BitArrayStream.cs,
IntegerEncoded.cs), adapted from Ryujinx by way of Switch Toolbox's bundled copy (C# port credited there to Ac_K).
Copyright (c) Ryujinx Team and Contributors. Licence: MIT.

## ZstdSharp.Port (MIT)
Used for: Zstandard compression. Copyright (c) 2021 Oleg Stepanischev.
https://github.com/oleg-st/ZstdSharp/blob/master/LICENSE

## YamlDotNet (MIT)
Used for: reading and writing YAML. Copyright (c) 2008, 2009, 2010, 2011, 2012, 2013, 2014 Antoine Aubry and
contributors. https://github.com/YamlDotNet/YamlDotNet/blob/master/LICENSE.txt

## System.IO.Hashing (MIT)
Used for: checksums. (c) Microsoft Corporation. https://licenses.nuget.org/MIT

## OpenTK and OpenTK.GLControl (MIT)
Used for: the 3D preview. Copyright (c) 2006-2019 Stefanos Apostolopoulos for the Open Toolkit project.
https://github.com/opentk/opentk/blob/master/LICENSE.md and https://github.com/opentk/GLControl/blob/master/LICENSE.md

## BCnEncoder.Net (Unlicense)
Used for: block-compressed textures. Public domain dedication.
https://github.com/Nominom/BCnEncoder.NET/blob/master/UNLICENSE

## NVorbis (MIT)
Used for: reading .ogg files. Copyright (c) 2020 Andrew Ward. https://github.com/NVorbis/NVorbis/blob/master/LICENSE

## AssimpNet and the assimp native library (BSD-3-Clause for assimp)
Used for: reading 3D model files. assimp: Copyright (c) 2006-2026, assimp team.
https://github.com/assimp/assimp/blob/master/LICENSE
AssimpNet: Copyright (c) 2012-2020 AssimpNet - Nicholas Woodfield. Licence: MIT (5.0.0-beta1,
https://www.nuget.org/packages/AssimpNet/5.0.0-beta1/License).

## .NET, CommunityToolkit.HighPerformance and GLFW
Included with the built app. .NET and CommunityToolkit: MIT, (c) .NET Foundation and Contributors. GLFW: zlib/libpng
licence, (c) 2002-2006 Marcus Geelnard, (c) 2006-2019 Camilla Löwy.

## Syroot.Maths (MIT)
Copyright (c) 2017-2018 Syroot. https://gitlab.com/Syroot/Maths/raw/master/LICENSE
This library is not part of this repository.

## OoT Randomizer: Link's vanilla joint offsets (MIT)
Used for: the N64 skeleton joint tables in `src/Import/Source/N64/N64Skeleton.cs`, taken from `Models.py`
(adultSkeleton / childSkeleton). Copyright (c) 2025 OoTRandomizer. Licence: MIT,
https://github.com/OoTRandomizer/OoT-Randomizer/blob/Dev/LICENSE

## N64 resource and symbol names
`src/Export/N64/N64Character.cs` and `src/Export/Otr/SohExport.cs` use the names Ship of Harkinian and
2 Ship 2 Harkinian load the player model by (e.g. `objects/object_link_boy`, `gLinkAdultWaistNearDL`). These are the
OoT/MM decompilation projects' symbol names (zeldaret), used only so exported packs replace the right resources. No
code or assets from those projects are included.

## RESTBL Calculator (AGPL-3.0)
Used for: building the game's resource size table. `src/Restbl` is adapted from these projects by BladesawStudios:
RSTBTool (RestblCalculator.Core), RstbSharp, SarcSharp and ZsDicSharp (https://github.com/BladesawStudios).
Licence: GNU AGPL v3.0, https://www.gnu.org/licenses/agpl-3.0.html. None of their built libraries are included.
RESTBL Calculator: Mindstormman (development), with reverse engineering by Lord Bubbles and dt-12345
(https://gamebanana.com/tools/24830). SarcSharp and ZsDicSharp: also brendanhessels.

## Switch Toolbox and Syroot libraries (GPL-3.0 / MIT)
Used for: reading and writing the game's model and texture containers. Switch Toolbox, GPL-3.0,
https://github.com/KillzXGaming/Switch-Toolbox. Syroot.NintenTools.Bfres, MIT, Copyright (c) 2017 Syroot.
Syroot.BinaryData, MIT, Copyright (c) 2017-2020 Syroot. These libraries are not part of this repository.

## tegra_swizzle (MIT)
Used for: texture swizzling. Copyright (c) 2021 SMG. https://github.com/ScanMountGoat/tegra_swizzle/blob/main/LICENSE
This library is not part of this repository.

## Not yet confirmed
- The licences of Syroot.NintenTools.NSW.Bntx and of the custom Syroot.NintenTools.NSW.Bfres build (no public
  page found; both come with Switch Toolbox).
- What the tegra_swizzle build links (the project is MIT and pure Rust; its dependencies were not checked).
- The year on Ryujinx's copyright line (its licence page could not be reached).

## Guide artwork
`src/Gui/Guide/fairy.png` was drawn by this project's author and is covered by the project's licence.
