# Mirrorgun: source code

Mirrorgun is a mod manager for the Steam version of Ready or Not (Windows x64). It is written in C# with .NET 10 and Avalonia 12.
The interface is in English and Simplified Chinese, following the language of Windows. Code and comments are in English, some test names in Chinese.

Copyright (C) 2026 Sakanako2333. Licensed under the GNU General Public License v3.0, see `LICENSE`. The components it uses have their own licences, see `THIRD-PARTY-LICENCES.txt`.

## Internet access

All code that opens a network connection is in these files:

| File | Address | When |
|---|---|---|
| `src/RonMods.Nexus/NexusApi.cs` | `https://api.nexusmods.com/v2/graphql` | Update check at start-up if a linked mod was not checked for a day, "check updates", looking up or linking a mod page |
| `src/RonMods.Nexus/LatestRelease.cs` | `https://api.github.com/repos/<owner>/<repo>/releases/latest` | Looking up the latest official release of UE4SS or ronbank when the player asks to download or check for a newer release |
| `src/RonMods.Nexus/ReleaseDownload.cs` (via `src/RonMods.Nexus/FileFetch.cs`) | Official releases of UE4SS and ronbank on GitHub; the official ReShade 6.9.1 installer on reshade.me, its standard shaders (`crosire/reshade-shaders` on GitHub), and the shader packages in `src/RonMods.Contracts/reshade-packages.json` on GitHub (with optional HTTPS mirror fallback from `src/RonMods.Contracts/GitHubDownload.cs` for `https://github.com/...` URLs only) | Only when the player presses the download button |
| `src/RonMods.Updates/ProgramUpdates.cs` | Releases of this program on GitHub (with optional HTTPS mirror fallback for `https://github.com/...` URLs) | Looks for a new version once a day, unless switched off, and when the player asks. Downloads one only when the player presses the button |
| `src/RonMods.Nexus/NexusDownloads.cs` | Nexus Mods REST API & CDN download URLs (`v1/games/readyornot/...`) | Only in non-release `NEXUS_TESTING` builds when the tester configures their own Nexus key/token |

- `NexusApi.cs` sends read-only GraphQL queries, without a key, login or cookies. `PageReader.cs` in the same folder builds the queries, and `PageStore.cs` caches the answers.
- Nexus requests send `User-Agent`, `Application-Name` and `Application-Version` (`NexusApi.Identify`); GitHub and reshade.me requests send `User-Agent` only (`FileFetch.UserAgent` / `ProgramUpdates`).
- `ReleaseDownload.cs` / `LatestRelease.cs` verify integrity before accepting downloads: known versions of UE4SS, ronbank and ReShade are checked against the SHA-256 values in `src/RonMods.Contracts/Ue4ss.cs`, `Ronbank.cs` and `ReShade.cs`; newer official UE4SS/ronbank releases are checked against the SHA-256 `digest` published by the GitHub Releases API (and require player confirmation). The ReShade installer is never run: `ReShadeSetup.cs` takes the dll out of the zip at its end and checks its SHA-256 too; for standard shaders and shader packages, the archive itself has no fixed hash and `ReShadeSetup.cs` verifies every individual extracted file's size and SHA-256 against `Contracts`.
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
| `RonMods.Updates` | Signed program update checks, download verification, and rollback swap |
| `RonMods.Manager` | Connects the parts above |
| `RonMods.Dialogs`, `RonMods.Ui`, `RonMods.App` | User interface |

## Build

Requirement: the .NET 10 SDK. NuGet packages are restored from nuget.org; versions are pinned in `Directory.Packages.props`.

```
sh tools/publish.sh
```

The program is written to `dist/Mirrorgun-<version>-win-x64/Mirrorgun.exe`. On Windows, run the script in Git Bash.

## Tests

`tools/test.sh` builds and runs all of them, several at a time. `tools/test.sh Paks Manager` runs only some. Every `RonMods.*.Tests` folder in `tests` is a program of its own (`tests/Shared` holds shared test sources compiled into test projects).

GitHub runs them on Windows for every pull request (`.github/workflows/test.yml`), starts the real program there, and lets it import, apply and restore with a made-up game. `tests/RonMods.Online.Tests` needs the internet: it checks that the downloads the program offers are unchanged, and that Nexus and its most downloaded mods are still understood. It runs once a week (`weekly.yml`), or by hand with `tools/test.sh Online`.

`tools/mutate.py` breaks the program in small ways, in copies, and tells which of the changes no test noticed.

`tools/try-out.sh` packs the program with a made-up game, to try it by hand: a menu starts over, and checks that no file was lost.

The tests use temporary folders and do not need the game. On Windows, match CI by setting both `TEMP=C:\t` and `TMP=C:\t` together with `RONMODS_PATIENCE=3`; link-safety tests (which fail directly in `Library`, `Deployment`, and `App`, and skip in `Archives`, `Game`, and `EndToEnd`) also require symlink creation privileges (Developer Mode or an elevated shell). Two sets of test data are left out here, because they list files of other authors' mods and a private game folder.

## AI disclosure

Most of the code was written with generative AI, directed and tested by the author.
