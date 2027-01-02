# Mirrorgun guide

Manages mods for the Steam version of Ready or Not. A mirrorgun is the tool the game gives you for looking under doors. This is an unofficial tool and is not connected with VOID Interactive or Nexus Mods.

## Quick start

1. **Extract** the whole archive to a permanent folder such as `D:\Mirrorgun`. Do not open the program inside the archive.
2. **Open** `Mirrorgun.exe`. It finds the game by itself; if not, choose the `Ready Or Not` folder of the game when it asks.
3. **Import**: drag the archive of a mod into the window, without extracting it, and click “Import”.
4. **Tick**: a tick in the box before its name means that you want to use the mod. A mod you have just imported usually has one.
5. **Apply**: click “Apply” at the bottom right. Only now is the mod put into the game. When its status is “Applied”, it is done. “Launch game” at the top right applies first and then starts the game.

To stop using a mod, clear its tick and click “Apply” again. If you change your mind after enabling, disabling, reordering, changing configurations or switching profiles, click “Cancel” at the bottom right before applying to undo unapplied changes made in this session; no game files are touched and newly imported mods stay in the library.

Where people get stuck:

- **Nothing changes in the game**: see whether the status of the mod is “Applied”. “To enable” means that you have not clicked “Apply” yet.
- **UE4SS, ronbank or ReShade is missing**: some mods need them to run. Click the download button in the notice.
- **A mod is not installed**: click it, and the right side says why and what to do.
- **Mods seem to be gone from the list**: when the strip above the list says “Showing … of …”, click “Show all”.
- **It still does not work**: click the “Health” icon at the bottom left. It looks for the reason.

## More about the first steps

1. Extract the archive to a permanent folder such as `D:\Mirrorgun` and double-click `Mirrorgun.exe` there. There is nothing to install. Your mods are kept in the `Library` folder next to it, so choose a drive with enough space. Every mod is kept twice, once in the library and once in the game, so that a damaged or changed file in the game can be brought back. For safety and stability, the former “Save space” option was removed in 1.3.5.
   The program is not digitally signed, so Windows may show a warning.
2. It finds the game in your Steam libraries. If it does not, choose the `Ready Or Not` folder in the settings.
3. Drag downloaded archives (zip, 7z, rar) or pak files into the window, several at once if you like.
   Every archive and every folder is one mod. When you drop several paks together, the program asks whether to import each on its own or all as one mod with one switch.
   When a folder has archives in it, such as a folder of downloads, its archives, folders and paks are listed first. Tick what you want; each becomes a mod of its own. If it is one extracted mod after all, click “All of it is one mod”.
4. Press “Apply”, or press “Launch game”. Only then are the mods put into the game. Before that, nothing in the game changes.

Unpack archives with a password first, for example with 7-Zip, and drag in the folder.

The interface is in Chinese on a Chinese Windows and in English on every other. You can change it in the settings under “Language / 语言”.

## Bring over the mods you had before

If you have used Vortex or put mods in by hand, you can bring them into the library first, then restore the original game and start clean. **This is only possible at the beginning**: once you have imported a mod yourself or applied mods, it is no longer offered. From then on, just drop archives or paks into the window.

While the library is empty the main page offers it; it is also under the arrow beside Import. If you have both, bring over those from Vortex first.

**Migrate from Vortex**

1. Select “Migrate from Vortex”. It is best to do this before you purge in Vortex, because then you can see which mods you are using.
2. Mirrorgun finds the download folder of Vortex and lists the archives in it. If it finds none or the wrong one, click “Choose folder”. Vortex shows where it is under Settings → Downloads.
3. Tick the archives to import, or click “Only those in use”, then click “Import”. The whole archive goes into the library. For scripts and for archives with several versions, the import window asks.
4. Purge in Vortex and go back to Mirrorgun.
5. If the game still has mods put in by hand, the window stays locked until you choose “Take over mods put in by hand” or “I don't need the mods installed by hand”. Then it unlocks and goes on to restore the original game. If there are none, just click “Continue”.

Only original archives are used: download those again that were deleted from the download folder. No file of Vortex is touched.

**Take over mods put in by hand**

1. Close the game and select “Take over mods put in by hand”. After Vortex, click it on the locked page.
2. Tick what you want to take over. Every pak is one mod. Paks in a folder of their own are one mod together (`~mods`, `mods` and `LogicMods` are only places to put mods, so what is inside them counts). Every script folder is one mod.
3. Some mods consist of several paks or scripts. Tick those of the same mod and click “Bind into one mod” to enable and disable them together. Similar names are pointed out but never bound by themselves. If you are not sure, leave them apart; they work all the same. This cannot be changed after the take-over.
4. Click “Take over”. If something could not be stored in the library, the reason is shown, and you decide whether to try again or go on without it.

UE4SS, ReShade, ronbank, voices, changed sounds and videos, ini files, dlls, `.asi` files and mods from the game's own mod menu (mod.io) cannot be taken over and are deleted in the next step. Copy what you want to keep to another place first.

**Restore the original game**

At the end the original game is restored, see “Restoring the game”. This deletes every file that does not belong to it, **without a backup**, after listing all of them. If you do not confirm, nothing is deleted, and you can click “Continue” later.

The mods you brought over are disabled, and their old order is not kept. Wait until Steam has verified the files, set the order, enable the mods, then click “Apply”. If you cancel on the way, everything that came in this time is removed again, and no file in the game is touched.

## Using Vortex as well

While mods from Vortex are in the game, the whole window is locked, because two managers changing the same files spoil each other's backups and restores. Purge in Vortex, then come back to this window and it unlocks by itself; if not, click “Check again”. If Vortex is uninstalled and cannot purge any more, click “Vortex is uninstalled?”.
If the last time changes were applied was interrupted and mods from Vortex are still there, no game files are touched until the window unlocks; then it is settled automatically.

## What can be installed

| Installed | Only reported, not installed |
|---|---|
| Paks (weapons, looks, maps, gameplay) | ini files without a stated place, picture tools other than ReShade, add-ons for ReShade |
| Audio (.bank), video (.mp4) | Save games in an archive |
| Voice lines (.ogg) and subtitles | Separate programs (.exe, .bat) |
| Map caches (WorldGen) | |
| UE4SS scripts and LogicMods | |
| Presets, shaders and textures for ReShade | |
| DLLs next to the game program (you confirm that you trust them before they are enabled) | |
| Game settings files such as difficulties (ini files in `ReadyOrNot\Config`) | |

If the game already has a map cache with the same name, it is not overwritten. The mod is shown as “Not installed”; select it to see the reason on the right.

Lines that a voice pack does not contain are silent in the game; the original voice is not used instead. That is how the game works.
Some voice packs do not say which character they are for. You can choose the character when you import, or leave it empty: the files are kept in the mod library and do not go into the game for now. Later, select the mod, choose a character under “Configuration” on the right, change it, or go back to “Do not install”, and press “Apply”. Every profile has its own choice, and an update of the mod keeps it.

Ini files that an archive places in `ReadyOrNot\Config`, such as difficulty settings, are installed; those in `Config\Difficulties` are recognised too. A game file of the same name is backed up first and comes back when the mod is off. Project files for making maps bring such files as well. They are installed only after you confirm, whether an update brought them or you ticked them later, because they may affect the game.

If an archive brings the game's own program, the author may have packed the whole game folder. When you turn the mod on, you are asked whether to install the DLLs and game settings in it. The game's own exe is never installed. Files that look like backups of the original are listed among the options and are off at first. You can tick them if you need them.

## Mods that need UE4SS

Mods with scripts or LogicMods only run with UE4SS. It is not included. When it is missing, a “Download UE4SS” button appears, and only when you press it the latest official release is downloaded from GitHub, checked against the checksum GitHub publishes, and kept in the mod library. You need to do this once. If it is a version the manager has not been tried with, you are asked first. If the latest version cannot be found or checked, nothing is downloaded.
If GitHub is slow or unreachable, change “GitHub download route” in the settings to “Automatic” or “Mirrors first”, or enter your own HTTPS mirror prefix (used for UE4SS, ronbank, ReShade shaders and program updates; every file is still checked against its checksum or the author's signature, and version lookups stay direct to GitHub). You can also get `UE4SS_v(version).zip` yourself and drag it into the window without unpacking it. Or put `UE4SS_v4.0.0.zip` beside `Mirrorgun.exe` and press the button; then nothing is downloaded. Do not rename the file: for new releases the version is read from its name. A renamed file may show “version unknown”, but it still works.
To see whether there is a newer version, click “Check for the latest version” in the settings. GitHub is only asked when you click it. If there is one, “Switch to the latest on GitHub” appears. The same goes for ronbank.
Some mods come with their own copy of UE4SS. It is not used unless you tick it during the import. But its `UE4SS-settings.ini` has settings chosen by the author: they are used while the mod is on, and the previous ones come back when you turn it off. When several mods bring settings, those of the mod with the highest priority are used. If you changed this file in the game yourself, your version always stays in use. “UE4SS settings” in the details of a mod shows whose are used now.
If a mod brings changed copies of scripts that belong to UE4SS, such as Keybinds, they are not installed. The import window and the details say which ones.
UE4SS is put into the game together with the mods when an enabled mod needs it, and taken out again when none does. If the game already has a working UE4SS that you installed yourself, that one is used and not replaced.
There is one exception: LogicMods are loaded by the BPModLoaderMod of UE4SS. If it is off, the program switches it on with an empty `enabled.txt` in its folder, and removes that file when it is no longer needed.

The pak and the script of a mod belong together and have one switch. If a part is missing, the whole mod stays out of the game, and its line says why and what to do. Other mods are not affected.
Some archives contain the `Scripts` folder directly, without a folder for the mod around it. The program adds one with the name of the archive, without its numbers, version and date, or with the full name when another mod already uses the short one.
If a script mod has no `enabled.txt`, the program adds an empty one so that UE4SS starts it. The details say so.
If two mods contain a script folder with the same name but different content, they cannot be used together; see “Order and conflicts”.
When you disable a mod, the script settings you changed are moved to a separate folder and put back when you enable it again. Updating a mod works like copying the new version over the old one: the author's new settings are used and the ones you changed are deleted. The import window lists them first, and they are only deleted when you apply. Files the mod created or you added yourself are not deleted.
When you remove a mod, the settings you changed and the files the mod created are deleted with it; the confirmation lists them. Files that were in the game before the mod are not deleted. Version 1.2.0 and earlier did not note where the files they kept came from, so those are deleted too.

Scripts are code that runs on your computer. Only use sources you trust. When you import somebody's `.ronpack` and it would enable mods with scripts or DLLs, the program asks whether you trust them. If you do not tick the box, they are not enabled. That includes mods that are already in your library but switched off.

## Sound mods that need ronbank

Some gun mods bring their own sound files in a `ModBanks` folder. The game does not load them by itself; they need ronbank. Without it the mod is installed as usual, only these sounds stay silent.
When you turn on such a mod and ronbank is missing, a “Download ronbank” button appears, and only when you press it the latest official release (about 155 KB) is downloaded from GitHub, checked, and kept in the mod library. You can also get the loader yourself and drag it into the window without unpacking it: `ronbank-loader-(version).zip` from GitHub, or the Ronbank Loader file of mod 9485 on Nexus. Version 1.0 on Nexus is newer and knows the latest maps, so use it if you can.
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

## Mods with a DLL

Some mods work through a DLL next to the game program, such as `version.dll`, `winmm.dll` or `hid.dll`. If the archive says that it goes into `ReadyOrNot\Binaries\Win64`, the DLL, any .asi and the files beside it (settings, sounds) are installed together.
If an archive does not say where a DLL goes, you are asked when you turn the mod on. The mod is installed only if you put the DLL in Win64 and trust the source. If you cancel, nothing of it is installed and you are asked again next time. You can change this later in the details. If an archive has two versions of a DLL with the same name, pick one first; then you are asked where it goes.
If a DLL lies with an exe the author included, it is taken to belong to that tool. It is only stored in the mod library; you are not asked about it, and it is not installed. The import window and the details say so.

- These DLLs run together with the game. You can tick “I trust the source” when you import; it is off by default. You can import without it as well: all files are kept in the mod library and the mod stays off. When you enable it, you are asked whether you trust it, and without a yes it is not enabled. If you update a mod that is enabled and do not tick this, it is switched off as well. The same goes for somebody's `.ronpack`.
- Two mods with a DLL of the same name but different content cannot be used together; see “Order and conflicts”.
- If the game already has scripts or DLLs of the same name that you put there by hand, they are listed before you apply. Once you confirm, they are backed up and replaced, and they come back when the mod is off. On the first apply, files that are exactly the same as the mod's are taken over instead; when the mod is off they are set aside, and you can put them back in the settings.
- `dwmapi.dll`, `dxgi.dll` and `dsound.dll` belong to UE4SS, ReShade and ronbank, and the game's own files (DLSS, XeSS, Steam and the like) are not replaced either. If a mod brings one of these, only that file is left out and the rest is installed; you are told when you enable it.
- Programs next to a mod's DLL (.exe, .bat, .cmd, .ps1, .vbs, .msi, .reg, .lnk, .jar, .py) stay in the mod library. They are not put into the game and never run.
- If an optional part contains a DLL that cannot be installed, only that DLL is left out. The files beside it are offered as options that are off at first. You can tick them, but they may have no effect.
- Disabling or removing the mod takes all of it out. Settings you changed are kept like script settings, separately for each mod, and put back when you enable it again. An update replaces them with the author's new ones, and removing the mod deletes them. Files the mod creates while it runs, such as logs, are not managed and stay in the game's `Win64` folder, where they do no harm.

## You can delete your archives

Everything in the archive you drag in is extracted into the mod library, also files that are not used or cannot be installed; nothing is thrown away. After the import you can delete your archive; no other backup is needed. The same goes for folders and loose files.
- What is not in use only lies in the mod library and does not go into the game. If there is not enough space, you are told and nothing is imported.
- If files in an archive are damaged, everything else still goes into the mod library and you are told which files are bad. If the mod needs one of them, it stays out of the game until you download it again and import it once more. Nothing is imported only when the archive cannot be opened or nothing at all can be unpacked. When you update a mod and the new archive has a damaged file, the old version is kept.
- If the archive is changed after the import window was opened, it is not imported. Drag it in again and look at it once more.
- Removing a mod deletes all of it from the library; updating the mod replaces it. Files you put into its library folder yourself are listed first, and they are deleted only after you confirm.
- If you changed or replaced a file in the mod library, “Apply” installs the file as it is now.
- If a file that a mod needs is missing from the mod library, nothing of that mod is installed, and what is already in the game is taken out with the next apply. Other mods are not affected. Select the mod to see which file is missing, and import it again.
- Version 1.2.0 and earlier only stored what can be installed. For mods imported with them, drag the archive in once more. Until then, please keep it.

Earlier versions left out files of some mods with scripts. After the update, those the program can recognise are marked; select one to see what to do. The others need nothing. When a mod looks installed but has no effect, you can also drag its archive in once more and choose to update the mod.
When a later version recognises more files, it adds them from the mod library by itself, and they take effect with the next “Apply”.

## Updates and patches

When what you import has to do with a mod in your library, the import window asks what it is. The likeliest answer is already chosen and at the top: an update if it looks like the same mod, a patch if it looks like one, otherwise another mod. You can change it. When nothing was recognised, the window does not ask; click “More options” to choose:

- Update a mod: its old files are deleted from the mod library and cannot be restored. The window names the mod; you can pick any other mod of your library from the list. A name you have not changed follows the new archive; one of your own stays.
- Import as a patch for a mod: the original stays as it is and has to stay enabled. The patch gets its own line. The mods that were recognised are ticked. If that is wrong, untick them and tick others in the same list, as many as you like. The list has your whole library, with a search box above it.
  A patch follows the priority like every other mod: what both change is taken from the one with the higher priority. A patch that was just imported has the highest, so it works; disabling it brings the old files back.
  If the patch later has a lower priority than its mod, its content is covered. The program tells you and does not change the order itself. If you import a new voice pack after the patch, for example, move the patch up again.
  When a patch and its mod have a pak of the same name, only the one with the higher priority is in the game. Mods that look for duplicate files, such as FaceDirector, therefore start normally.
- Add as another mod: the two are not related, for example another file from the same Nexus page.

In 1.3.5 and earlier, a patch with files of the same names as its mod's worked wherever it was in the list. The first time you open the program after updating from such a version, it gives those patches a higher priority than their mods and tells you which ones. It does this only once.

A newly imported mod has the highest priority. After the import, the bottom line and the notices tell you which enabled mods it overrides.

If an archive contains several languages (such as VoiceCN and VoiceJP), only one is installed. The one you already use is selected. The others are kept in the mod library and can be switched to later, see “Mods with several configurations”.
Patches are different: every language is kept in the mod library, and the game gets the one that matches the voice pack you have enabled. Switch from the Chinese to the Japanese voice pack and the patch follows, without importing it again. To fix one language, pick it during the import.
A pak whose name ends in “_P (1).pak”, because the browser downloaded it twice, goes into the game without the number. With it, the pak would lose every conflict.
Patches imported with 0.5.0 contain only the language chosen then. Drop the patch in again and choose “Update”; from then on it switches by itself.
When you later update to a new full version, the old patch stays enabled with the same priority. If that is higher, it covers the new version with old files; disable it then. The program reminds you during the import.

## Mods with several configurations

Some archives contain several versions of which only one can be used; others are collections of which you may want only some parts. Choose what to use during the import. What you do not choose is in the mod library too, so you can switch later without importing again.
When files look like versions of the same thing by their names, only one is ticked and a note says so. If the author says they belong together, tick them all.
To switch, select the mod, choose under “Configuration” on the right, and press “Apply”. Configurations that are not in use stay in the mod library and are not put into the game.
Every profile remembers its own choice; switching in one does not change the others. A profile in which you never switched uses the choice from the import.
After an update of the mod, every profile goes on with its configuration. If the new version no longer has it, the one chosen in this import is used, and the program tells you which profiles that concerns.

- Scripts, DLLs and difficulty settings can be switched like this too. Each version keeps its own settings: the first time you switch to another version it starts with the author's defaults, and when you switch back you get the ones you changed. After an update every version starts with the author's new settings.
- If a part you left out has a DLL, you are asked whether you trust its source when you tick it. If you do not, your choice stays as it was.
- Files that you download separately from one Nexus page are still separate mods.
- Mods you imported before have no other configurations in the library. Drop the archive in again and choose “Update the existing mod”.
- Paks of which older versions let you choose only one can now be ticked together under “Configuration”, if only their names look like versions of one thing. You do not have to import the mod again, and your choice stays as it was.

## Reading what the author wrote

The guides in an archive (txt and md files) are kept in the library with the mod. Files in Markdown (md) are shown with their layout, and “Source” shows them as they were written. Pictures on the web are not downloaded, only their description is shown. A link shows its whole address first and opens in your browser when you agree. Select the mod: “From the author” on the right shows the first lines, and “Read it all” opens the whole text. The button beside the name does the same and works for every mod: the details fill the window until you press Esc.
When there are several, an English one is shown first (a Chinese one when the program is in Chinese), otherwise whatever is there. Pick another one from the list.
- They are only there to be read and change nothing about what is installed. Every file in a script folder is installed as before, and texts for the script itself, such as `settings.txt`, are not taken for a guide.
- Licences and the manuals that come with UE4SS and shaders are not listed. PDF is not supported.
- Mods you imported earlier have no guides yet: drag in the archive once more and choose to update the mod. Guides inside a script folder can be read right away.
- They are included when you export a mod as a zip or a group.

## Order and conflicts

When two mods change the same file, the one with the higher priority wins. The list goes from low to high, so the lower one wins. With “Lower one wins” next to the search box you can turn it around, and the upper one wins. That only changes how the list is shown, not which mod wins in the game.
Select a mod to see on the right what it conflicts with, in which files, and which one wins.
The program compares the content of files that two paks have in common and says how many are different, the same, or not certain. When all are the same it is no conflict: the list says “Same content as” the other mod, and there is nothing to do. Files that are not certain count as different, so you are still told. The comparison runs in the background; right after the start, conflicts may be shown first and updated a moment later.
Some things cannot be used together: when two mods have a script folder, DLL, game settings file, LogicMods pak or shared script library of the same name with different content, only the one with the higher priority is installed. The other one stays out completely, says “Conflicts with another mod”, and names the mod and the files. To use it instead, give it the higher priority or disable the mod that wins now, then press “Apply”. If the content is the same, both are installed. Other mods are not affected.
Drag the handle on the left to change the order. For a few mods the file name decides, and changing the order has no effect; the program says so.

Click “Lower one wins” next to the search box and choose “Sort automatically…”: the program finds the enabled mods that change the same files and lists them in pairs, so that you can choose which one wins. In each pair one is already selected, so that as little as possible is covered:
- A patch covers the original mod. Sorting other mods does not put a patch below its mod either.
- A small mod covers a big one. The other way round you might not see the small one at all.
- A mod that shares files with several others goes below them, so only that one is covered.
- When both are about equal, it stays as it is. Choose the one you like.
When you change one pair, others that depend on it change at once. Mods without shared files do not move. Only the order in the list changes; the game changes when you click “Apply”. You can go back with “Undo sorting” in the same menu, until you change the order again or restart the program.
The program only looks at which files and contents are the same. It cannot tell which mod looks better, and it does not find conflicts between mods that change different files.

Drag the lines between the column headers to change the widths. When you open the details or resize the window, the name and the hint grow and shrink together in the proportion you gave them. The columns on both sides of the line adjust together: the side that gets narrower first gives up its empty space, then all of its columns shrink; the side that gets wider first shows what was cut off, and the rest goes to the name or the hint. Double-click a line to fit the column to its content. The gap between the list and the details can be dragged as well; double-click it to reset it. Right-click the headers to reset all widths.

## Groups

Select some mods (click with Ctrl or Shift held down), right-click and add them to a group, or click the “Groups” icon on the left and then the plus sign. The left side is a bar of icons; rest the mouse on one for a second to see what it is. All groups are under the “Groups” icon: the box switches the whole group, the name shows only its mods (a strip above the list says so; “Show all” there leaves it), and “…”, which appears under the mouse, renames, exports or dissolves it. A group can be switched on and off as a whole, and exported as a `.ronpack` file that contains the mods themselves. The name of a group has at most 60 letters (30 Chinese characters), a tag at most 20 (10); longer ones from before are kept.
Others can drag this file into their Mirrorgun. Get the permission of the mod authors before you pass on their mods. Your notes are not in the file unless you tick “Include notes” when exporting.

## Tags

Tags are words of your own for finding mods, for example “guns” or “co-op”. A mod can have several.
Select one or more mods, right-click and choose “Tags”. Click the “Tags” icon on the left and then a tag to filter by it. With several chosen, only mods that have all of them are shown. The chosen tags stand above the list, each with a cross to drop it. “…”, which appears under the mouse, renames or deletes a tag. The search box finds tags too.
Tags and groups are different things: a group switches and exports its mods together, and a mod can only be in one. Tags are only for finding. You can filter by a tag, select everything with Ctrl+A, right-click to make a group of it, and export that.
Tags are for you alone and are never exported.

## Exporting one mod as a zip

Right-click a mod, choose “Export as zip…” and pick where to save it. The zip has the same content as the archive you imported, with every language, every version and the author's documents. Drag it into Mirrorgun to import it.
Your notes and tags, settings you changed in the game and files you put into the mod library yourself are not included.
Some files of mods imported before 1.3.5 were not kept in the mod library. After the export the program tells you how many are missing. To have them all, drag in the original archive again and choose to update the mod.
Please get the author's permission before you pass on somebody else's mod.

## Profiles

A profile is a whole set-up: which mods are enabled, in which order, and with which configuration. For example one for co-op and one for single player.
To send the whole set-up to a friend, press “…” next to the profile and choose “Export enabled mods…”. The mods that are enabled in this profile are saved in their order as one `.ronpack`; those that are off are not included. A friend who drags it into Mirrorgun gets a group with the same name.

## Checking for updates

No Nexus login is needed. When the program starts, it asks Nexus whether mods linked to a page have new versions, at most once a day, and downloads nothing; you can also choose “More → Check for mod updates”. To stop the automatic check, turn off “Check for new versions of mods when the program starts” in the settings. It recognises archives downloaded from Nexus by their file name.
If it does not, select the mod and paste its Nexus address on the right. When there is an update, press “Open download page”, download the file, drag the archive into the window, and choose “Update the existing mod”.

## Do not overwrite files in the game to update a mod

Drag the new archive into Mirrorgun instead. If you have already overwritten something, choose “Refresh” under “More” and then press “Apply”. The version from the mod library is put back, and the files you put in are kept in a separate place. Two cases are different:

- Files of script mods: what you changed stays and is not put back.
- Presets for ReShade: what you changed, in the game or by hand, stays and is not put back.

## Applying, launching and closing

- If your antivirus program takes a file while changes are applied, a file in the game cannot be read, or a file cannot be written, only the mods that need it are left out. Everything else is installed, and a notice names the mod, the file and what to do.
- If files of a mod cannot be moved because there is no permission, the mod stays in the game unchanged when you disable, update or remove it. It still has an effect and stays ticked in the list, and a notice names the file. All other changes are made as usual. Correct the permissions or allow the file in your antivirus program, then try again. A mod that needs the same place is not installed for now, and the list says why.
- If a file is only in use by another program, nothing is changed: close that program and click “Apply” again.
- When you start the game from Mirrorgun, you are asked every time if an enabled mod is not installed, or if ronbank or ReShade is needed and missing.
- If a virus scanner stops one mod and another would take its place and replace a file you have not been shown, that mod is not installed this time, and you are told what to do.
- If changes are not applied yet, closing the program asks first; Enter means “Apply and close”.
- A notice you dismissed stays away after a restart, until the situation changes.

## Restoring the game

- **Remove all mods**: takes out the files this tool installed and puts back the original game files it backed up.
- **Restore the original game**: makes the game what Steam installed. It takes out the files this tool installed, then **deletes** every file that does not belong to the original game: mods put in by hand, voices, UE4SS, ReShade, and files of other tools such as `version.dll`. Then Steam verifies the game and downloads what is missing or changed. **There is no backup.** Everything is listed for you to confirm first, and you can click “First copy them to a temporary folder”. The system may clean up that folder, so move what you want to keep. You need the internet, and the game may not start until Steam is done. Saves, personal settings, the mod library and files behind links are not touched. If Steam's list of the original files cannot be read, files that are not recognised are deleted too, and Steam may have to download sounds and videos of the game again.

Afterwards a profile without enabled mods, called “Vanilla”, is active. If you already have a profile with that name that contains enabled mods, it is left as it is and “Vanilla 2” is made.
Your earlier profile does not change. Switch back to it to use its mods again.

If the program says that backups of original files are missing, removing the mods cannot put those files back. Let Steam verify the game files once.

If Steam does not start verifying: Steam library → right-click Ready or Not → Properties → Installed Files → Verify integrity of game files.

## Co-op

When the host uses mods, friends without them have to switch on “Join Modded Servers” in the game to join. Some mods are only needed by the host, others by everybody; see the page of the mod.

## How much space is used

“More” at the bottom left has “Used space…”. It shows how much the library, the installed copies and the backups of original files take, and every mod, the biggest first. Click a name to select it in the list. Nothing is deleted here.

## Where files are kept

- Settings and records: `%LocalAppData%\Mirrorgun`
- Mod library and backups of original files: `Library` next to the program. You can change this in the settings. Do not delete it. To keep the program somewhere else, close it and move the whole folder. If you choose a folder that has something in it, a folder `Library` is made inside. Do not change the files in it by hand.
- Script settings you changed, while they are not in the game: in `%LocalAppData%\Mirrorgun`
- Mods you had put into the game by hand and that were moved out: in the mod library. If you had put in a mod by hand and also imported an identical copy, your own files are moved there too when you disable, update or delete it. They are not deleted.
- Old files that something else replaced are listed in the settings under “Replaced old files”. As with “Files moved out of the game”, you can open them, put them back or delete them. The program never deletes them by itself, and deleted files cannot be recovered. The question lists the files first, including those you put there yourself.

## Health check

When the game crashes or a mod has no effect, press the “Health” icon at the bottom left. It looks at the game files, the mods that are installed, UE4SS, ronbank and ReShade, and the logs and crash records the game left behind the last time. It only looks: no file is changed and nothing is sent.
When the logs contain a clue, the mods that may cause trouble are listed at the top, with what is wrong and what to try. “Likely” means that the log names a file of that mod; “possible” is only a guess because the time fits. When there is no clue, it says so.
In co-op, it also tells you when the host has a different version of a mod than you, if the mod says so in the log.
The game overwrites the UE4SS log every time it starts. So the program keeps a copy of the last one when you open it and before it starts the game: at most 5, in the `game` folder inside the log folder, and only on your computer. That way a crash can still be looked into after you started the game again. These copies are not changed in any way and may contain your user name; to send something to others, use “Copy report”.
If nothing was found, that does not mean that all mods work together.
“Copy report” lets you paste the result to a friend or an AI. It contains the names and versions of your mods and the place of the game, but not your user name or your notes.

## Reporting a problem

Choose “More → Open log folder” and send the txt file of that day, with the time and what you were doing.
The log records what the program did, the results and errors, with the names of mods, tags and groups and file locations, but not what you write in notes. Your user name in paths is replaced by `%USERPROFILE%`, and the clipboard is not recorded. The log is written in Chinese. It stays on your computer, is never sent, and at most 10 files are kept.
If the program closes unexpectedly, the error is also written to `%LocalAppData%\Mirrorgun\crash.txt`. To clear old logs, click “Clear logs of the manager” in the settings; `crash.txt` is cleared too. The log in use stays, and the logs of the game are not touched.

## When you stop using it

The two folders above may contain files of your own, which are gone once you delete them. Please keep to this order:

1. Choose “Remove all mods” and wait until it has finished.
2. Open the settings and look at “Files moved out of the game” and “Replaced old files”. Put back what you still need, or open the folder and copy it elsewhere.
3. Look at “Settings you changed”. Open the folder and copy what you want to keep.
4. If the settings show none of these, no files of yours are stored. If the mod library is on a removable drive, connect it first.
5. When everything you want is safe, delete the exe, `%LocalAppData%\Mirrorgun`, and the mod library folder.

If step 1 says that original files could not be put back, let Steam verify the game files before you delete anything.

## Dark and light

Choose “More → Switch to light” or “Switch to dark”. To follow Windows, choose “Same as Windows” under “Appearance” in the settings.

## Updates of the program

Once a day the program looks for a new version of itself on GitHub. If there is one, an “Update to x.y.z” button appears at the top of the main window. Only when you press it the new version is downloaded, and the program restarts with it. Until then you keep the version you have. Only `Mirrorgun.exe` is replaced. Your mods and settings stay as they are. If a new version does not open, the previous one is put back.
You can turn this off in the settings (“Tell me when there is a new version of Mirrorgun”) and check at any time with “More → Check for program updates”.
If you cannot reach GitHub, drag an archive of the new version into the window. Updates carry the author's signature, and anything that does not match is refused.

When you come from 0.5 and the mod library is still in the old default place, it moves next to the program by itself if both are on the same drive. Otherwise you are asked first. A place you chose yourself stays; to move it, use “More → Move the mod library next to the program”. Mods that are installed in the game are not affected.

## Internet access

To check for updates, the program uses the public interface of Nexus Mods. It sends mod numbers and its own name and version, nothing else. When you press “Download UE4SS”, “Download ronbank” or “Check for the latest version”, and to look for and download new versions of itself, it connects to GitHub and sends only its name and version. When you press “Download ReShade” or “Get missing shaders” it connects to reshade.me and GitHub and sends the same. Otherwise it does not go online. Nexus is contacted:

- when the program starts, if at least one mod is linked to a Nexus page and was not checked for a day. Without linked mods, or when you turned this off in the settings, it is not contacted.
- when you check for updates, look up a Nexus address, or link a mod to its page.
