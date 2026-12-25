# OoT Mod Studio

Mod manager and model pipeline for the Switch 2 Ocarina of Time remake: it puts new or swapped character models, textures and voices into mods the game loads.

## Characters and models

**Target character**:
The game character whose model is replaced; its skeleton, animations and equipment stay.
_Avoid_: destination, replaced model

**Made-from character**:
The game character an imported model was built from (an edit of Malon is made from Malon), or nothing for a model made from scratch. Its textures, detail maps, transparency and voice are the ones carried over.
_Avoid_: origin, source character, donor (donor is reserved for hair/cloth transplants)

**Swap**:
Putting one game character's model onto another target character (Ruto as Link). The target shows the source's own game model, kept in the source's model project, so its textures and colours load as they do for the source; the target's animations play through the game's retargeting and its cutscene clips are retargeted when the swap is written.
_Avoid_: model replace, overlay

**Swap baseline**:
What each file looks like before a swap, by one rule: a file or pack document the swap rewrites starts from the game's copy (so a swap made again, or onto another source, is redone instead of built upon); everything else is the mod's copy, else the game's (so the mod's other changes in the same pack are kept).
_Avoid_: base, original, template

**Player variant**:
What a swap onto the player (Young or Adult Link) adds to every other swap: the inventory player, the source's face clips in the player's sequence files, the Goron and Zora tunics (adult), the bones the player's code looks up and the sword-hand placement. Link's actor and animation sets stay.
_Avoid_: player swap (as a separate thing), playable mode

**Retarget skeleton**:
The skeleton file (&lt;set&gt;.Skeleton) an animation set is played from when the engine retargets it onto another model: the game's own file for the set, else the target's model.

**Cutscene clips**:
A character's clip archives that cutscenes play straight onto its model (Dm_…_&lt;model project&gt;.anim), without the engine's retargeting. A swap retargets them onto the new model.

**Import**:
Turning a 3D file (FBX, glTF, OBJ, DAE, .blend) into a game model for a target character.

**Built model**:
The skeleton (joint positions, the made-from character's added cloth bones, skinning slots) and the skin weights the game file gets for a swap or import. The preview and the checks show exactly the built model, so what looks right in the app is what the game loads.
_Avoid_: written skeleton, fitted model, preview model

## Materials

**Base colour texture**:
The image that gives a part its colour.
_Avoid_: diffuse, albedo (in user-facing text)

**Detail maps**:
A material's other images and settings besides the base colour texture: normal map, colour masks, baked shading and colour parameters.
_Avoid_: extra textures, secondary samplers

**Borrowed material**:
The target character's game material a new part uses for its shader and render settings.
_Avoid_: template material (in user-facing text)

**Transparency**:
How a part's alpha is used: solid, cut-out (hair cards, lace, embroidery) or see-through.
_Avoid_: alpha mode, blend mode

## Schedules

**Step**:
One timed entry of a character's day: from its start time until the next step starts, the character stands at the step's place and plays its animation.

**Step time**:
The time a step starts at a different place than the step before. Step times never move: other characters time their gatherings on them.
_Avoid_: boundary, keyframe

**Node**:
A step as shown on the timeline or kept in storage: what the character plays (animations, emotion) and for how long. A node never carries its place; wherever it is put, the character stays at the place of the step that receives it.
_Avoid_: clip, block, segment (in user-facing text)

**Piece**:
A node put inside a step. The step resumes after it. Only pieces can be resized or removed.

**Sequence**:
What a step names to be played ("Wait", "Rest", "Act_Song"): an entry of the character's sequence file (AS/….root.asb), which decides which clips play, in what order and under which conditions. A step never names a clip, so a clip plays from a schedule only when a sequence names it.
_Avoid_: AS, command, state (in user-facing text); calling a sequence a clip

**Clip**:
One recorded animation in a character's animation set (Act_Song_St). Sequences play clips; imports add or replace clips.

**Layer**:
One schedule table on the timeline: Default, or a table that applies while a condition holds.
_Avoid_: track, row

**Storage**:
The box that keeps nodes between characters and sessions.
_Avoid_: bin, clipboard

**Place**:
One placement of a character in a scene file (Market (child), Hyrule Castle): a spot, the anchors its steps go to, and a spawn gate. A character can have several places; which one it is created at is decided by their spawn gates, what it does there by the layer in force.
_Avoid_: location, position (a place is more than a position)

**Spawn gate**:
The flag a place shows by (the placement's Presence: "Malon appears: Market"). A place without one is always there.
_Avoid_: presence (in user-facing text), visibility flag

**Spot**:
A place offered for another character ("Malon Child's spot at Market (child)"). Putting a character there **instead of** the other changes who stands in that placement; **alongside** adds a copy of the placement next to it.

**Always here**:
A character always uses one layer of its schedule and is always created at the place that goes with it, whatever the story flags.
_Avoid_: force, pin (pin is the timeline's)

**Line**:
One piece of dialogue: a label in a message file and its text. The event flow decides which lines are spoken.

**Staged copy**:
One scene file read for edits through the mod chosen for edits. Undo history belongs to the copy; a copy dropped when the edit mod changes takes its undo steps with it.

**Undo step**:
One edit as undo and redo see it: the schedules' layers before, and each changed staged copy before and after. It goes whole when any part of it no longer refers to what is shown.

**Session change**:
What the Schedules session announces after an edit, undo, redo, write, read or mod change: what changed (schedules, scenes, mod) and why. Pages and the timeline follow it.

**Placement key**:
A place named by scene, instance and actor. An edit looks it up when it runs and is refused if it is gone or holds someone else now.

**Spot mode**:
Instead of / alongside, for putting a character at a spot.

## Dialogue

**Conversation**:
The lines one talk can say, in the order the game says them, with the player's answers under the line that asks.
_Avoid_: dialogue tree, event, flow

**Answer**:
One of the replies the player picks after a line; it is a line of its own (an all-digit label).
_Avoid_: choice, option

**Altered**:
A line whose text differs from the game's own, whether edited here or changed by the mod; shown in gold.
_Avoid_: modded, changed (alone)

**Text from**:
Whose text the Dialogue page shows and edits: the game's own or a mod's copy. The Tags page follows it.
_Avoid_: source, base

**Kept edit**:
An unwritten text edit saved between sessions, per language and "Text from", with the text it was made on.
_Avoid_: draft (in user-facing text)

**Stale edit**:
A kept edit whose line has changed underneath it. It is not applied; the user uses or discards it.

**Misfit**:
An edited line that runs off the game's text box (the game does not wrap text).
_Avoid_: overflow

**Fit to box**:
Breaking a line's text again at word boundaries so every line fits the talk window.
_Avoid_: wrap, reflow

**Write question**:
"Fit them and write / Write as they are / Cancel", asked before misfits are written.

## Game data

**Actor**:
One game object type, defined by its actor pack (Pack/Actor/<Actor>.pack.zs): its model, animation sets, physics and cloth, sequence file and parameters. Several actors can show one model (Saria's model is shown by Npc_Kokiri_Saria_Child, _Adult, _Child_OcarinaHolder…).
_Avoid_: character (a character is what the user picks; an actor is the game's definition of it), pack

**Actor index**:
The one lookup of the game's actors, built once per game dump: actor → model and the pack's other facts, and model → actors.
_Avoid_: swap actors, actor list

**Plain character**:
Among the actors that show a model, the one a swap starts from: an Npc_ actor before others, cutscene (Dm_) copies last, one named for the player's age (_Child / _Adult) first, then the shortest name; never the player's own actors.

**Resource paths**:
The one module that turns pack references (Work/… paths, ModelProjectName + FmdbName, animation entries, ?AS/… sequence refs, cloth .phcl/.hkt) into the romfs paths the game loads, and answers "does the game load this file?" for any file of a mod. The import check and the install both ask it.
_Avoid_: path rules, referenced files

**Load answer**:
Why the game loads a mod's file or not: a game file, referenced by the mod's own packs, its own models' texture, needs compressing (loaded as .zs), or not loaded.

**Swap source**:
How one planned file of a player swap is made: built while planning, copied, a renamed BFRES, the new model, a tunic texture or a tunic model. The plan lists them; writing only carries them out.

**Recomp**:
A PC recompilation of the game that loads mods from its own folder: Ocarina Reborn, and Hookshot (a HookshotBuilder build; Reborn is built on the same engine, with the same mod loader). The studio installs each mod as `<build>\mods\<mod>\romfs`. The loader sorts mods by name and the last one wins, so the studio's `~OoT Mod Studio …` folders win. It skips folders whose names start with `_` or `-` (and `.`). Recomps are found by a short drive scan and the builders' own records, never by name alone.
_Avoid_: port, emulator (for these)

## The app's shell (v1.2 UI)

**Working mod**:
The one mod every tab writes into (swaps, imports, schedules, Workshop edits, drops), shown as "Working on: <mod> ▾" in the bar under the tabs. Looking at a mod on the Mods tab never changes it. "No mod (ask each time)" makes each write ask.
_Avoid_: target mod, edit mod, Workshop mod, mod folder

**Install status**:
The pill on the right of the bar: "✓ Up to date", "● Install N changes", "Installing…", "✕ Install failed · Retry", or "⚠ Add your emulator". Switching, moving and deleting mods install at once (with Undo); the pill shows where that stands.
_Avoid_: Install button, deploy

**Setup checklist**:
What the app needs before it can do everything: game dump, size-table data (RESTBL), mod library, an emulator, and optionally Switch Toolbox. Shown as a welcome card on the first run, then as a pill until it is complete. Every "set X up" message opens its row.
_Avoid_: first-run wizard, settings check

**Result card**:
What a finished job (a swap, an import, a build) shows where it was started: what was written and where, any problems, and the next step ("Turn on & install", "Open mod", "Details").
_Avoid_: summary dialog, log output

**Activity**:
The collapsible log under every page (it was the Terminal). Closed by default; results go to result cards and toasts, and Activity keeps the details.
_Avoid_: terminal, console

**Open line**:
The line of dialogue being edited. One place says which it is; the editor, the Lines list and the conversation cards read it from there.
_Avoid_: current line, selected line (as separate things)

**Kept files**:
Files the app keeps on disk only to be quicker and can make again (textures, copies of the user's files, head pictures). One rule: those used last stay, up to a size.
_Avoid_: cache folder, temp files

**Memory plan**:
What each of the app's caches may hold on a PC with a given amount of RAM: one table, never more than half of the RAM together.
_Avoid_: memory budget (for one cache alone)
