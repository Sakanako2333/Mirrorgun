# Mirrorgun guide

Manages mods for the Steam version of Ready or Not. A mirrorgun is the tool the game gives you for looking under doors. This is an unofficial tool and is not connected with VOID Interactive or Nexus Mods.

## Getting started

1. Extract the archive to a permanent folder such as `D:\Mirrorgun` and double-click `Mirrorgun.exe` there. There is nothing to install. Your mods are kept in the `Library` folder next to it, so choose a drive with enough space; on the drive of the game you can also use “Save space”.
   The program is not digitally signed, so Windows may show a warning.
2. It finds the game in your Steam libraries. If it does not, choose the `Ready Or Not` folder in the settings.
3. Drag downloaded archives (zip, 7z, rar) or pak files into the window, several at once if you like.
   Every archive and every folder is one mod. When you drop several paks together, the program asks whether to import each on its own or all as one mod with one switch.
4. Press “Apply”, or press “Launch game”. Only then are the mods put into the game. Before that, nothing in the game changes.

Unpack archives with a password first, for example with 7-Zip, and drag in the folder.

The interface is in Chinese on a Chinese Windows and in English on every other. You can change it in the settings under “Language / 语言”.

## Migrate from Vortex

1. Leave Vortex mods deployed. Open the arrow beside Import in Mirrorgun and select “Migrate from Vortex”. No extension is needed.
2. Review the count and size and choose “Copy to library”. Files from the same source are grouped together. Review any prompts for scripts, tools or variants. New mods stay disabled. Existing mods are never replaced.
3. Check the imports and skipped items. The mods keep the load order they had in Vortex. Mods with files that are missing, or that Steam has replaced with the original ones, are skipped and the reason is shown. Only files recorded as deployed can be copied. Inactive mods, overridden files, profiles and conflict rules are left out. Import the original archive separately for any missing files.
4. When ready to switch, purge in Vortex. Go back to Mirrorgun, enable the mods you want, check their order and apply.

While mods from Vortex are in the game, “Apply” is locked, because two managers changing the same files spoil each other's backups and restores. It unlocks by itself when you come back after the purge; if not, press F5. If Vortex is uninstalled and cannot purge any more, click “Vortex is uninstalled?” in the main window.

## What can be installed

| Installed | Only reported, not installed |
|---|---|
| Paks (weapons, looks, maps, gameplay) | ini tweaks, picture tools other than ReShade, add-ons for ReShade |
| Audio (.bank), video (.mp4) | Save games in an archive |
| Voice lines (.ogg) and subtitles | Separate programs (.exe, .bat) |
| Map caches (WorldGen) | |
| UE4SS scripts and LogicMods | |
| Presets, shaders and textures for ReShade | |

If the game already has a map cache with the same name, it is not overwritten. The mod is shown as “Not installed”; select it to see the reason on the right.

Lines that a voice pack does not contain are silent in the game; the original voice is not used instead. That is how the game works.

## Mods that need UE4SS

Mods with scripts or LogicMods only run with UE4SS. It is not included. When it is missing, a “Download UE4SS” button appears, and only when you press it the official version 4.0.0 (about 9 MB) is downloaded from GitHub, checked, and kept in the mod library. You need to do this once.
If you cannot reach GitHub, get `UE4SS_v4.0.0.zip` yourself and drag it into the window without unpacking it. Or put it beside `Mirrorgun.exe` and press the button; then nothing is downloaded.
Some mods come with their own copy of UE4SS. It is not used unless you tick it during the import.
UE4SS is put into the game together with the mods when an enabled mod needs it, and taken out again when none does. If the game already has a working UE4SS that you installed yourself, that one is used and not replaced.
There is one exception: LogicMods are loaded by the BPModLoaderMod of UE4SS. If it is off, the program switches it on with an empty `enabled.txt` in its folder, and removes that file when it is no longer needed.

The pak and the script of a mod belong together and have one switch. If a part is missing, the whole mod stays out of the game, and its line says why and what to do. Other mods are not affected.
Some archives contain the `Scripts` folder directly, without a folder for the mod around it. The program adds one with the name of the archive, without its numbers, version and date.
If two mods contain a script folder with the same name, only the script of the one with the higher priority is used. The other files of the other mod, such as paks, are installed as usual.
Script settings you changed are kept: they are moved to a separate folder when you disable the mod and put back when you enable it again.

Scripts are code that runs on your computer. Only use sources you trust. When you import somebody's `.ronpack` and it would enable script mods, the program asks whether you trust them. If you do not tick the box, they are not enabled. That includes script mods that are already in your library but switched off.

## Sound mods that need ronbank

Some gun mods bring their own sound files in a `ModBanks` folder. The game does not load them by itself; they need ronbank. Without it the mod is installed as usual, only these sounds stay silent.
When you turn on such a mod and ronbank is missing, a “Download ronbank” button appears, and only when you press it version 0.1.0 (about 155 KB) is downloaded from GitHub, checked, and kept in the mod library. You can also get the loader yourself and drag it into the window without unpacking it: `ronbank-loader-0.1.0.zip` from GitHub, or the Ronbank Loader file of mod 9485 on Nexus. Version 1.0 on Nexus is newer and knows the latest maps, so use it if you can.
A version the program does not know is only accepted when you tick a box in the import window, because it runs code in the game.
ronbank is put into the game when an enabled mod needs it, and taken out again when none does. Your changes to `ronbank.ini` are kept.
If the game already has a ronbank that you installed yourself, that one is used and not replaced. If another tool already has a `dsound.dll` in the game's `Win64` folder, the program leaves it alone and these sounds will not play.
The converter `ronbank.exe` is for mod authors; you do not need it here.

## Picture presets (ReShade)

ReShade draws effects over the picture of the game, for example a bodycam or film look. Such a mod is a preset (`.ini`), sometimes with shaders and textures. Just drag the archive in; presets are recognised by their content.
When you turn on a preset and ReShade is missing, a “Download ReShade” button appears, and only when you press it the official version 6.9.1 (about 4 MB) is downloaded from reshade.me and checked. Only the file that is needed is taken out; the installer is never run. ReShade's standard shaders (about 60 KB), which many effects use, are downloaded from GitHub along with it. You can also download `ReShade_Setup_6.9.1.exe` yourself and drag it in without running it; then only the most used standard shader is there, and the button adds the others.
ReShade is put into the game when an enabled mod needs it, and taken out again when none does.
Several presets can be on at once. The one with the highest priority is used at first; press Home in the game to choose another one or to change the effects. Your choice and your changes are kept, also when you turn the mod off and on again. When the author updates the preset, the new one is used and your changed old one is put aside.
Many presets do not bring their shaders and are shown as missing some. Those effects do not appear, the others work.
Press “Get missing shaders” to download them. The program knows the 45 shader packages of ReShade's own list and fetches only those your presets need, from the authors' GitHub repositories. Every file is checked and kept in the mod library. They take no row in the list, are in the game only while a preset needs them, and are never exported with a mod. When ReShade itself is missing, “Download ReShade” fetches them as well.
Shaders that are not on that list, such as paid ones or an author's own, cannot be fetched; read the author's instructions. Some old presets use effects that were renamed since. Those do not appear either; press Home in the game to switch them on again.
If the game already has a ReShade that you installed yourself, that one is used and its settings are not changed: press Home in the game to choose the preset. If another tool already has a `dxgi.dll` in the game's `Win64` folder, the program leaves it alone and presets have no effect.
The effects cost graphics performance. Online, ReShade may switch off effects that need depth information; that is its own rule.

## Updates and patches

When an archive has something to do with a mod in your library, the import window asks what it is and starts with the most likely answer:

- Update the existing mod: a new version of it. The old files are replaced.
- This is a patch: the author published only some of the files, to be used together with the original mod. The window says which mods the patch is for. The original stays as it is and has to stay enabled. The patch gets its own line.
  While the patch is enabled, only its version of files with the same name is in the game, just as if you had unpacked it over the old files. Disable it to get the old files back.
  Mods that look for duplicate files, such as FaceDirector, therefore start normally. It does not matter where the patch is in the list.
- Add as another mod: the two are not related, for example another file from the same Nexus page.

If an archive contains several languages (such as VoiceCN and VoiceJP), only one is installed. The one you already use is selected. The others are kept in the mod library and can be switched to later, see “Mods with several configurations”.
Patches are different: every language is kept in the mod library, and the game gets the one that matches the voice pack you have enabled. Switch from the Chinese to the Japanese voice pack and the patch follows, without importing it again. To fix one language, pick it during the import.
A pak whose name ends in “_P (1).pak”, because the browser downloaded it twice, goes into the game without the number. With it, the pak would lose every conflict.
Patches imported with 0.5.0 contain only the language chosen then. Drop the patch in again and choose “Update”; from then on it switches by itself.
When you later update to a new full version, disable the old patch. Otherwise it would cover the new version with old files. The program reminds you during the import.

## Mods with several configurations

Some archives contain several versions of which only one can be used; others are collections of which you may want only some parts. Choose what to use during the import. “Also keep what is not chosen” is ticked at first, so that you can switch later without importing again. The space it takes is shown below it; untick it if you do not want that.
To switch, select the mod, choose under “Configuration” on the right, and press “Apply”. Configurations that are not in use stay in the mod library and are not put into the game.
Every profile remembers its own choice; switching in one does not change the others. A profile in which you never switched uses the choice from the import.
After an update of the mod, every profile goes on with its configuration. If the new version no longer has it, the one chosen in this import is used, and the program tells you which profiles that concerns.

- Versions of script mods cannot be switched like this and are still chosen during the import. Script settings you changed are always kept, so after a switch they would cover the new ones.
- Files that you download separately from one Nexus page are still separate mods.
- Mods you imported before have no other configurations in the library. Drop the archive in again and choose “Update the existing mod”.

## Order and conflicts

When two mods change the same file, the one with the higher priority wins. The list goes from low to high, so the lower one wins. With “Lower one wins” next to the search box you can turn it around, and the upper one wins. That only changes how the list is shown, not which mod wins in the game.
Select a mod to see on the right what it conflicts with and which one wins.
Drag the handle on the left to change the order. For a few mods the file name decides, and changing the order has no effect; the program says so.

Click “Lower one wins” next to the search box and choose “Sort automatically…”: the program finds the enabled mods that change the same files and lists them in pairs, so that you can choose which one wins. In each pair one is already selected, so that as little as possible is covered:
- A patch covers the original mod.
- A small mod covers a big one. The other way round you might not see the small one at all.
- A mod that shares files with several others goes below them, so only that one is covered.
- When both are about equal, it stays as it is. Choose the one you like.
When you change one pair, others that depend on it change at once. Mods without shared files do not move. Only the order in the list changes; the game changes when you click “Apply”. You can go back with “Undo sorting” in the same menu, until you change the order again or restart the program.
The program only looks at which files are the same. It cannot tell which mod looks better, and it does not find conflicts between mods that change different files.

Drag the lines between the column headers to change the widths. Double-click a line to reset that column, or right-click the headers to reset all of them.

## Groups

Select some mods (click with Ctrl or Shift held down), right-click and add them to a group, or press the plus sign next to “Group” on the left. All groups are listed on the left of the window: the box switches the whole group, the name shows only its mods, and “…”, which appears under the mouse, renames, exports or dissolves it. A group can be switched on and off as a whole, and exported as a `.ronpack` file that contains the mods themselves.
Others can drag this file into their Mirrorgun. Get the permission of the mod authors before you pass on their mods. Your notes are exported too.

## Tags

Tags are words of your own for finding mods, for example “guns” or “co-op”. A mod can have several.
Select one or more mods, right-click and choose “Tags”. Click a tag on the left of the window to filter by it. With several chosen, only mods that have all of them are shown. “…”, which appears under the mouse, renames or deletes a tag. When the window is narrow and a mod is selected, the left side becomes a row of icons; each opens the same list. The search box finds tags too.
Tags and groups are different things: a group switches and exports its mods together, and a mod can only be in one. Tags are only for finding. You can filter by a tag, select everything with Ctrl+A, right-click to make a group of it, and export that.
Tags are for you alone and are never exported.

## Exporting one mod as a zip

Right-click a mod and choose “Export as zip…”. The files are laid out like the game folder, with a short text on how to install them: the other person can unpack it into the `Ready Or Not` folder, or drag it into Mirrorgun.
Your notes, script settings you changed, parts you left out during the import, and configurations not in use are not included, so it is not exactly the author's archive. UE4SS, ronbank and ReShade are not included either.
When a patch has several languages, only one fits into the zip. To send several mods or all languages to a friend who uses Mirrorgun, export a group.
Please get the author's permission before you pass on somebody else's mod.

## Profiles

A profile is a whole set-up: which mods are enabled, in which order, and with which configuration. For example one for co-op and one for single player.
To send the whole set-up to a friend, press “…” next to the profile and choose “Export enabled mods…”. The mods that are enabled in this profile are saved in their order as one `.ronpack`; those that are off are not included. A friend who drags it into Mirrorgun gets a group with the same name.

## Checking for updates

No Nexus login is needed. The program checks when it starts, normally once a day, and when you press “Check for updates”. It recognises archives downloaded from Nexus by their file name.
If it does not, select the mod and paste its Nexus address on the right. When there is an update, press “Open download page”, download the file, drag the archive into the window, and choose “Update the existing mod”.

## Do not overwrite files in the game to update a mod

Drag the new archive into Mirrorgun instead. If you have already overwritten something, choose “Refresh” under “More” and then press “Apply”. The version from the mod library is put back, and the files you put in are kept in a separate place. Three cases are different:

- Files of script mods: what you changed stays and is not put back.
- Presets for ReShade: what you changed, in the game or by hand, stays and is not put back.
- With “Save space” selected in the settings, paks cannot be put back. Import them again.

## Restoring the game

- **Remove all mods**: takes out the files this tool installed and puts back the original game files it backed up.
- **Restore the original game**: for when game files were overwritten or mods were put in by hand. Mods you put in by hand are moved to a separate folder and can be put back later. Then Steam verifies the game files and downloads changed ones again. Files such as `version.dll` and `winmm.dll`, where it is not clear which program put them there, are left alone and listed in the window.

Afterwards a profile without enabled mods, called “Vanilla”, is active. If you already have a profile with that name that contains enabled mods, it is left as it is and “Vanilla 2” is made.
Your earlier profile does not change. Switch back to it to use its mods again.

If the program says that backups of original files are missing, removing the mods cannot put those files back. Let Steam verify the game files once.

If Steam does not start verifying: Steam library → right-click Ready or Not → Properties → Installed Files → Verify integrity of game files.

## Co-op

When the host uses mods, friends without them have to switch on “Join Modded Servers” in the game to join. Some mods are only needed by the host, others by everybody; see the page of the mod.

## Where files are kept

- Settings and records: `%LocalAppData%\Mirrorgun`
- Mod library and backups of original files: `Library` next to the program. You can change this in the settings. Do not delete it. To keep the program somewhere else, close it and move the whole folder. If you choose a folder that has something in it, a folder `Library` is made inside. Do not change the files in it by hand.
- Script settings you changed, while they are not in the game: in `%LocalAppData%\Mirrorgun`
- Mods you had put into the game by hand and that were moved out: in the mod library. If you had put in a mod by hand and also imported an identical copy, your own files are moved there too when you disable, update or delete it. They are not deleted.

## Health check

When the game crashes or a mod has no effect, press “Health” at the bottom left. It looks at the game files, the mods that are installed, UE4SS, ronbank and ReShade, and the logs and crash records the game left behind the last time. It only looks: no file is changed and nothing is sent.
When the logs contain a clue, the mods that may cause trouble are listed at the top, with what is wrong and what to try. “Likely” means that the log names a file of that mod; “possible” is only a guess because the time fits. When there is no clue, it says so.
In co-op, it also tells you when the host has a different version of a mod than you, if the mod says so in the log.
The game overwrites the UE4SS log every time it starts. So the program keeps a copy of the last one when you open it and before it starts the game: at most 5, in the `game` folder inside the log folder, and only on your computer. That way a crash can still be looked into after you started the game again. These copies are not changed in any way and may contain your user name; to send something to others, use “Copy report”.
If nothing was found, that does not mean that all mods work together.
“Copy report” lets you paste the result to a friend or an AI. It contains the names and versions of your mods and the place of the game, but not your user name or your notes.

## Reporting a problem

Choose “More → Open log folder” and send the txt file of that day, with the time and what you were doing.
The log records what the program did, the results and errors, with mod names and file locations. Your user name in paths is replaced by `%USERPROFILE%`, and the clipboard is not recorded. The log is written in Chinese. It stays on your computer, is never sent, and at most 10 files are kept.
If the program closes unexpectedly, the error is also written to `%LocalAppData%\Mirrorgun\crash.txt`.

## When you stop using it

The two folders above may contain files of your own, which are gone once you delete them. Please keep to this order:

1. Choose “Remove all mods” and wait until it has finished.
2. Open the settings and look at “Files moved out of the game”. Put back what you still need, or open the folder and copy it elsewhere.
3. Look at “Settings you changed”. Open the folder and copy what you want to keep.
4. If the settings show neither, no files of yours are stored. If the mod library is on a removable drive, connect it first.
5. When everything you want is safe, delete the exe, `%LocalAppData%\Mirrorgun`, and the mod library folder.

If step 1 says that original files could not be put back, let Steam verify the game files before you delete anything.

## Dark and light

Choose “More → Switch to light” or “Switch to dark”. To follow Windows, choose “Same as Windows” under “Appearance” in the settings.

## Updates of the program

Once a day the program looks for a new version of itself on GitHub. If there is one, an “Update to x.y.z” button appears at the top of the main window. Only when you press it the new version is downloaded, and the program restarts with it. Until then you keep the version you have. Only `Mirrorgun.exe` is replaced. Your mods and settings stay as they are. If a new version does not open, the previous one is put back.
You can turn this off in the settings (“Tell me about new versions”) and check at any time with “More → Check for program updates”.
If you cannot reach GitHub, drag an archive of the new version into the window. Updates carry the author's signature, and anything that does not match is refused.

When you come from 0.5 and the mod library is still in the old default place, it moves next to the program by itself if both are on the same drive. Otherwise you are asked first. A place you chose yourself stays; to move it, use “More → Move the mod library next to the program”. Mods that are installed in the game are not affected.

## Internet access

To check for updates, the program uses the public interface of Nexus Mods. It sends mod numbers and its own name and version, nothing else. When you press “Download UE4SS” or “Download ronbank”, and to look for and download new versions of itself, it connects to GitHub and sends only its name and version. When you press “Download ReShade” or “Get missing shaders” it connects to reshade.me and GitHub and sends the same. Otherwise it does not go online. Nexus is contacted:

- when the program starts, if at least one mod is linked to a Nexus page and was not checked for a day. Without linked mods it is not contacted.
- when you check for updates, look up a Nexus address, or link a mod to its page.
