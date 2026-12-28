# Mirrorgun: source code

Mirrorgun is a mod manager for the Steam version of Ready or Not (Windows x64). It is written in C# with .NET 10 and Avalonia 12.
The interface is in English and Simplified Chinese, following the language of Windows. Code and comments are in English, some test names in Chinese.

Copyright (C) 2026 Sakanako2333. Licensed under the GNU General Public License v3.0, see `LICENSE`. The components it uses have their own licences, see `THIRD-PARTY-LICENCES.txt`.

## Internet access

All code that opens a network connection is in these three files:

| File | Address | When |
|---|---|---|
| `src/RonMods.Nexus/NexusApi.cs` | `https://api.nexusmods.com/v2/graphql` | Update check at start-up if a linked mod was not checked for a day, "check updates", looking up or linking a mod page |
| `src/RonMods.Nexus/ReleaseDownload.cs` | The official UE4SS 4.0.0 release and ronbank 0.1.0, both on GitHub; the official ReShade 6.9.1 installer on reshade.me its standard shaders, `crosire/reshade-shaders` on GitHub, and the shader packages in `src/RonMods.Contracts/reshade-packages.json`, each in its author's repository on GitHub | Only when the player presses the download button |
| `src/RonMods.Updates/ProgramUpdates.cs` | Releases of this program on GitHub | Looks for a new version once a day, unless switched off, and when the player asks. Downloads one only when the player presses the button |

- `NexusApi.cs` sends read-only GraphQL queries, without a key, login or cookies. `PageReader.cs` in the same folder builds the queries, and `PageStore.cs` caches the answers.
- The headers `User-Agent`, `Application-Name` and `Application-Version` identify the program.
- `ReleaseDownload.cs` accepts a file only if its SHA-256 is the known value in `src/RonMods.Contracts/Ue4ss.cs`, `Ronbank.cs` or `ReShade.cs`. The ReShade installer is never run: `ReShadeSetup.cs` takes the dll out of the zip at its end and checks that too. Of the standard shaders and the shader packages every single file is checked.
- The automatic check starts in `src/RonMods.App/ViewModels/MainViewModel.Nexus.cs`.
- Mod pages open in the player's browser (`src/RonMods.App/WindowShell.cs`). The game is started and verified through `steam://` links (`src/RonMods.Game/HostSystem.cs`).
- Updates of the program are installed only with the author's signature (`src/RonMods.Updates/ReleaseInfo.cs`). There is no telemetry or crash upload. Logs are written to `%LocalAppData%\Mirrorgun\logs` only.

## Texts

Texts are written in Chinese where they are used, inside `Tr("…")` or `Trf($"…")`. The English ones are in `src/RonMods.Contracts/Texts/en/*.json`, by the Chinese text (see `src/RonMods.Contracts/Language.cs`). This lists every text without a translation:

```
dotnet run --project tools/texts -- check
```

## Projects

| Project | Purpose |
|---|---|
| `RonMods.Contracts` | Shared types and interfaces |
| `RonMods.Game` | Finds Steam and the game, starts it |
| `RonMods.Archives` | Reads zip, 7z and rar archives |
| `RonMods.Analysis` | Works out what an archive contains and where it belongs |
| `RonMods.Paks` | Reads file lists of paks, finds conflicts |
| `RonMods.Library` | Stores imported mods |
| `RonMods.Deployment` | Installs and removes files, backs up originals, recovers after a crash |
| `RonMods.Groups` | Groups and their export files |
| `RonMods.Nexus` | Update checks and the downloads of UE4SS, ronbank and ReShade |
| `RonMods.Manager` | Connects the parts above |
| `RonMods.Dialogs`, `RonMods.Ui`, `RonMods.App` | User interface |

## Build

Requirement: the .NET 10 SDK. NuGet packages are restored from nuget.org; versions are pinned in `Directory.Packages.props`.

```
sh tools/publish.sh
```

The program is written to `dist/Mirrorgun-<version>-win-x64/Mirrorgun.exe`. On Windows, run the script in Git Bash.

## Tests

`tools/test.sh` builds and runs all of them, several at a time. `tools/test.sh Paks Manager` runs only some. Every folder in `tests` is a program of its own.

GitHub runs them on Windows after every push (`.github/workflows/test.yml`), starts the real program there, and lets it import, apply and restore with a made-up game. `tests/RonMods.Online.Tests` needs the internet: it checks that the downloads the program offers are unchanged, and that Nexus and its most downloaded mods are still understood. It runs once a week (`weekly.yml`), or by hand with `tools/test.sh Online`.

`tools/mutate.py` breaks the program in small ways, in copies, and tells which of the changes no test noticed.

The tests use temporary folders and do not need the game. Two sets of test data are left out here, because they list files of other authors' mods and a private game folder.

## Vortex compatibility

The optional Vortex extension in `tools/vortex` runs inside Vortex. The main mod list communicates over a local named pipe. The extension publishes the pipe identifier and a session secret in `%LOCALAPPDATA%\Mirrorgun\vortex.pipe`. It reads the active Ready or Not profile, invokes Vortex's archive installer and changes mod state via its profile actions. Bridge 0.3 uses Vortex actions for metadata and the Ready or Not sortable load order, and the remove-mod event for uninstall. It never edits Vortex's database directly. The app scans staging files read-only. Groups and tags are stored separately in %LOCALAPPDATA%\Mirrorgun\vortex-library.json. The standalone library and deployment engine remain separate.

To run the Windows integration test with Node.js, copy `tools/vortex/index.js` and `tests/RonMods.App.Tests/vortex-fixture.js` into one temporary directory. Set `MIRRORGUN_VORTEX_FIXTURE` to the full path to the copied fixture, then run `dotnet run --project tests/RonMods.App.Tests -- -class RonMods.App.Tests.VortexTests`. The fixture substitutes an in-memory Vortex API. It exercises the real client, pipe, extension and window without a game installation. Set `MIRRORGUN_LIVE_READ=1` to also compare the headless main list with a live Ready or Not profile without modifying it.

## AI disclosure

Most of the code was written with generative AI (Claude), directed and tested by the author.
