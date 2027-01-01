<h1 align="center">SimLink IO</h1>

<p align="center">File access for The Sims 3 script mods</p>

<p align="center"><a href="README.md">中文</a> | <b>English</b></p>

<p align="center">
  <a href="#advantages">Advantages</a> ·
  <a href="#features">Features</a> ·
  <a href="#installation">Installation</a> ·
  <a href="#using-it-in-a-mod">Using it in a mod</a> ·
  <a href="sdk/README.en.md">Developer guide</a>
</p>

> [!WARNING]
> **This is a test version and still needs testing.** All in-game tests so far were done on the author's computer. Long play sessions and several mods using it at once have not been verified. Back up your saves before using it. [Test reports](#feedback) are welcome.

## Overview

The script environment of The Sims 3 does not provide ordinary file access. SimLink IO adds it for script mods: reading and writing files, managing folders, and locating the game's directories.

- **Components**: `SimLinkIO.package` provides the API to script mods. `SimLinkIO.asi` does the actual reading and writing on a separate thread in the game process.
- **Who it is for**: script mods that save settings, export data or exchange files with external programs.
- **Current use**: [SimLink](https://github.com/augufox/SimLink) has used it for all in-game file access since v3.0.

The design was inspired by S3SE and S3IO. The code was written independently.

## Advantages

| Advantage | Details |
| --- | --- |
| **No startup delay to configure** | The scripts and the ASI can start in either order and still connect. The ASI looks for the scripts once per second for the first 5 minutes, then every 5 seconds, and stops once connected |
| **Less blocking of the game** | Asynchronous calls return immediately. A synchronous call waits at most 150 ms, or 1.5 seconds for an append |
| **Requests stay separate** | Every request has its own ID. While one is unfinished, a new request returns `Busy` and does not overwrite it. Results that arrive after a timeout or cancellation never reach a later request |
| **Clear error reasons** | Each of 22 failure reasons has its own result code, along with the Windows error code. A failed read is not reported as a missing file |
| **Paths in any language** | Paths and text use Unicode, and paths longer than 260 characters are supported |
| **Overwriting protects the original** | Data goes to a temporary file first and replaces the original only when complete. If writing fails, the original is unchanged |
| **Finds the game's user folder** | Works regardless of the game language. If several folders could match, it returns an error and does not guess where to write |
| **Limited access** | Only designated data folders can be read or written. Saves and other files cannot be read or changed |

## Features

`ModIO` provides 50 methods, and its file operations are asynchronous. `SessionIO` adds 9 commonly used synchronous members.

| Category | Functions |
| --- | --- |
| **Reading and writing** | Read, overwrite, append and create files, as UTF-8 text, lines of text or binary data |
| **Batches** | Submit up to 256 files at once. They are processed one by one and keep their own results |
| **Managing files** | Check existence, copy, move, rename and delete, and query size and modification time |
| **Managing folders** | Create, move and delete, check whether a folder is empty, list files and subfolders, filter by extension or file name, and list recursively |
| **Locating directories** | The game's user folder, installation folder, `Mods`, `Packages`, `Saves` and `CurrentGame.sims3`, plus the Documents and temporary folders |
| **Mod data folders** | Creates and reuses a separate folder for each mod ID, suitable for settings |
| **Path handling** | Combine and normalize paths, get the parent folder or extension, and change the extension |

## Limitations

- A single read or write is limited to 8 MiB. All mods share one channel, which handles one request at a time.
- Only absolute paths on local drives are supported. The [developer guide](sdk/README.en.md) lists the folders that can be read and written.
- Automatic detection only checks `Documents\Electronic Arts`. It cannot choose between two game folders that both contain saves.
- If an append, batch write or recursive delete fails partway, the completed part is not undone.
- Only file functions are provided. S3SE features such as audio playback and assembly loading are not included. Mods that depend on S3SE or S3IO still need those components.
- Only the Windows version of the game is supported.

## Installation

You only need SimLink IO if another mod requires it. The SimLink v3.0 release already includes both files, so there is no need to download them again.

1. Check that `Game\Bin` in the game's installation folder already contains an ASI loader, such as `ddraw.dll`. If not, install the Win32 version of [Ultimate ASI Loader](https://github.com/ThirteenAG/Ultimate-ASI-Loader) first. Do not overwrite an existing loader.
2. Put [`dist/SimLinkIO.asi`](dist/SimLinkIO.asi) into `Game\Bin`.
3. Put [`dist/SimLinkIO.package`](dist/SimLinkIO.package) into `Documents\Electronic Arts\The Sims 3\Mods\Packages`. The name of the `The Sims 3` folder depends on the game language.
4. Delete `scriptCache.package` from the `The Sims 3` folder, then start the game.

Both files must come from the same version. Replace them together when updating.

## Using it in a mod

Reference [`sdk/FoxSimLinkIO.dll`](sdk/FoxSimLinkIO.dll) when compiling, and do not include it in your own package. All mods share the `SimLinkIO.package` installed by the player.

```csharp
using SimLinkIO;

private Request folder;

// Call once after the world has loaded
void Start()
{
    folder = ModIO.System.GetModDataDirectory("Author.ModName");
}

// Call regularly from a game task or alarm
void OnTick()
{
    if (folder == null || folder.Poll() == Result.Pending) return;
    if (folder.Status == Result.Success)
    {
        string path = ModIO.Path.Combine(folder.Text, "settings.json");
        SessionIO.File.WriteAllText(path, "{}");
    }
    folder = null;
}
```

`SessionIO` keeps the common S3SE method names, so existing code needs few changes to migrate. See the [developer guide](sdk/README.en.md) for the full API and usage notes.

## Test status

Tested on Windows 11 with the Steam version 1.67.2.

| Item | Result |
| --- | --- |
| Automated checks, run in a 32-bit program outside the game | Passed. Covers a missing ASI, both load orders, multilingual and long paths, locked files, the 8 MiB limit and 35 folder layouts |
| In-game stress test, early build of 2026-12-29 | Passed. 2,144 operations and about 45 MB in 10 minutes, 4.1 ms on average, 34 ms at most, no failures |
| Switching worlds, early build of 2026-12-29 | Passed. Covers a regular town, returning to the main menu and loading a university save, loading a university save right after starting the game, and returning home from university |
| SimLink v3.0 | Used on the author's computer on 2026-12-31 with no read or write failures recorded |
| Copying, moving, line-based access and recursive listing | Passed the automated checks, not tested in the game |
| Long play sessions and effect on frame rate | Not tested |
| Several mods by different authors at once | Not tested |
| Other computers and game versions | No test data yet |

## Feedback

Please report results in [Issues](https://github.com/augufox/SimLinkIO/issues). Reports that everything works are just as useful. If possible, include:

- Game version and source, such as Steam or the EA App
- Windows version, game language and the name of your user folder for the game
- The mods that use SimLink IO and any other ASI plugins you have installed
- For mod developers, the `Result` code and `NativeError`

## Building from source

You need:

- The Visual Studio C++ build tools (x86) and .NET Framework 4
- The s3pi libraries included with [s3pe](https://sourceforge.net/projects/sims3tools/)
- The `mscorlib` and `SimIFace` assemblies exported from your own copy of the game. This repository contains no game files

```powershell
./build.ps1 -GameRefs <assembly folder> -S3pi <s3pe folder>
```

The script compiles everything and runs all automated checks. The files in `dist` and `sdk` are updated only if every check passes.

## Acknowledgements

- **Battery** ([ModTheSims profile](https://modthesims.info/m/2614633)) created [S3SE (Sims 3 Script Extender)](https://modthesims.info/showthread.php?t=655277), which gives script mods file access and other extensions. The synchronous API of SimLink IO keeps its common method names.
- [**@brando130**](https://github.com/brando130) created [S3IO](https://github.com/brando130/S3IO), which connects by continuously looking for a shared buffer and needs no startup delay. SimLink IO uses the same idea and draws on its API naming.

SimLink IO contains no code or files from S3SE or S3IO. All rights to those projects belong to their authors.

## License

- You may use, modify and redistribute it free of charge, and reference it from your own mods.
- Keep the author information and the LICENSE file when you redistribute it or publish a modified version.
- Selling it is not allowed, including under another name.

See [LICENSE](LICENSE) for the full terms: the MIT License with the Commons Clause, which prohibits selling.
