# SimLink IO developer guide

[中文](README.md) | **English**

Reference `FoxSimLinkIO.dll` when compiling, and do not include it in your own package. Players need `SimLinkIO.asi` (in the game's `Game\Bin`) and `SimLinkIO.package` (in `Mods\Packages`) from the same version. The package starts the connection automatically while scripts load. The release build shows no notifications, so the calling mod must tell the player when something goes wrong.

## Making calls

Add `using SimLinkIO;`. Call `ModIO.Initialize()` from a task after loading has finished, and submit requests only after it returns `Success`. While the handshake is `Pending`, yield the game thread and check again in later callbacks, a limited number of times. A request made before the handshake returns `NotReady` and is not queued.

```csharp
private Request read;

void StartRead(string absolutePath)
{
    if (read == null && ModIO.IsConnected)
        read = ModIO.File.ReadAllText(absolutePath);
}

// Call once per tick from an existing game task or alarm
void OnTick()
{
    if (read == null) return;
    Result status = read.Poll();
    if (status == Result.Pending) return;
    Request finished = read;
    read = null;
    // On Success use finished.Text. On failure check status and finished.NativeError
}
```

Do not wait for an asynchronous request in a loop on the game thread. When changing worlds or unloading, cancel unfinished requests and clear your references. All mods share one channel. It returns `Busy` while in use, and the caller decides whether to try again later. A request times out after 5 seconds. A finished result that nobody collects can be reclaimed by a new request 60 seconds after it was submitted. Cancelling or timing out only ends the wait. A write may still take effect, so check your own record IDs before appending again to avoid duplicates.

## Synchronous API

Use `SessionIO` when you need the result within the current call. It waits at most 150 ms per call, or 1.5 seconds for an append. It occupies the game thread, so it suits small numbers of small files. It can also directly replace the S3SE methods of the same name.

| S3SE | SessionIO | On failure |
|---|---|---|
| File.Exists, Directory.Exists | Same names | Throws InvalidOperationException and never reports a failure as a missing file |
| File.ReadAllText | Same name | Returns an empty string if the file does not exist, and throws for other errors |
| File.WriteAllText, File.DeleteFile, Directory.Create | Same names | Returns false |
| Directory.UserModDirectory | Same name, returns the Mods folder | Returns an empty string |
| None | File.AppendAllText, adds text to the end of a file without reading its contents | Returns false |
| None | Directory.GameUserDirectory, returns the game's user folder | Returns an empty string |

`SessionIO.LastError` keeps the most recent error, and `Failures` counts all of them. Without a connection, calls return `NotReady` immediately and do not wait. If you receive an empty string, do not guess the folder. A timeout does not mean the write was undone. Retrying after an append returns false may write the text twice, so only append to files whose reader removes duplicates.

## Automatic detection of the game folder

The direct subfolders of Electronic Arts in Documents are scanned, in any language. An automatic candidate must have Mods/Packages and Mods/Resource.cfg. It must also have either a CurrentGame.sims3 folder or a save folder ending in .sims3 directly inside Saves. Save contents are not read, and specific mod files or mod-generated data are not considered. If candidates conflict, or another entry to the same Mods folder still contains partial traces of the game, the result is AmbiguousPath. If nothing qualifies, the result is PathUnavailable.

## A data folder for each mod

Request the folder after the world has loaded and the handshake has succeeded. Use a stable author and mod name so that two authors do not pick the same ID by chance. The caller triggers the following callbacks regularly and must keep collecting the result after submitting.

```csharp
private Request folder;
private string settings;

void StartSettings()
{
    if (folder == null && settings == null)
        folder = ModIO.System.GetModDataDirectory("Fox.Weather");
}

void OnSettingsTick()
{
    if (folder == null || folder.Poll() == Result.Pending) return;
    if (folder.Status == Result.Success)
        settings = ModIO.Path.Combine(folder.Text, "settings.json");
    // Busy can be retried later. On AmbiguousPath, do not guess where to write.
    folder = null;
}
```

On success the folder is `<game user folder>\SimLinkIO\Fox.Weather`. It is created automatically and reused. Folders are separated by game user folder and ID, and all saves in the same user folder share them. When the world unloads, cancel unfinished requests and clear your references. To keep data separate for each save, create your own subfolders.

An ID must be a single folder name of 1 to 128 UTF-16 code units. Path separators, control characters, characters Windows forbids in file names, tildes, leading or trailing spaces or dots, and reserved device names are not allowed. Windows normally ignores case. Different IDs can store files with the same name, while callers using the same ID share one folder. This mechanism organizes files. It does not verify who the caller is or isolate access within the process.

## API reference

| Class | Methods | Result on success |
|---|---|---|
| ModIO.File | Exists, ReadAllText, ReadAllBytes | Exists, Text, Bytes |
| ModIO.File | WriteAllText, WriteAllBytes, AppendAllText, AppendAllBytes, CreateNew, Delete, DeleteFile | Status. CreateNew takes bytes and refuses to overwrite |
| ModIO.File | ReadAllTexts, WriteAllTexts, and the path array overloads of ReadAllBytes and WriteAllBytes | Batch.Items, in input order |
| ModIO.File | GetFilename, GetFilenameWithoutExtension | Returns a string directly |
| ModIO.Directory | Exists, Create, Delete, DeleteDirectory | Exists or Status. Delete is recursive only if the second argument is true |
| ModIO.Directory | GetFiles, GetDirectories, GetFolders, GetFilesOfType, GetFilesOfTypeContaining | Names, from the current level only. Extensions and substrings ignore case |
| ModIO.Directory | GetUserModFolderPath, UserModDirectory | Text. Returns AmbiguousPath if several match. You can pass the game's user folder to the method to specify one |
| ModIO.System | GetDocumentsPath, GetTemporaryPath | Text. The temporary folder is SimLinkIO inside the system's temporary folder |
| ModIO.System | GetGameUserDirectory, GetGameInstallDirectory | Text: the root of the user data, and the installation root that contains the Game subfolder |
| ModIO.Directory | GetPackagesDirectory, GetSavesDirectory, GetCurrentGameDirectory | Text: Packages inside Mods, then Saves and CurrentGame.sims3 inside the user folder |
| ModIO.System | GetModDataDirectory(modId) | Text. Creates or reuses the mod's data folder |
| ModIO.Path | Combine, GetDirectoryName, GetExtension, ChangeExtension, GetFullPath | Returns a string directly without accessing the disk |
| ModIO.File | GetSize, GetLastWriteTime | Size in bytes, LastWriteTimeUtc in UTC |
| ModIO.File | Copy, Move | Status. Refuses to overwrite an existing target |
| ModIO.File | ReadAllLines, WriteAllLines, AppendAllLines | Lines when reading, Status when writing |
| ModIO.Directory | IsEmpty, Move, GetFilesRecursive | IsEmpty, Status and Names respectively |

The later arguments of Combine must be relative paths. GetFullPath only normalizes absolute paths on local drives. It resolves dot segments but not folder links. Invalid paths may throw ArgumentException. GetExtension keeps the leading dot. ChangeExtension only changes the string, and an empty extension removes the suffix.

Copy is also limited to 8 MiB and creates the target's parent folder if needed. Moving files and folders works for moves and renames on the same volume, and the parent folder must already exist. Line operations handle up to 65,536 lines. Reading recognizes CRLF, LF and CR, and writing ends every item with CRLF. Recursive listing returns file paths relative to the queried folder and skips reparse points. It returns TooLarge beyond 16,384 entries or 64 levels.

All directory queries return a Request, with the path in Text on success. The installation root requires the current process to be in Game/Bin and named TS3W.exe or TS3.exe. The other game paths use the logical Mods entry and keep folder links. Conflicting candidates return AmbiguousPath, and missing subfolders are not created automatically. CurrentGame.sims3 is the working folder of the running game.

Text is UTF-8, and a leading BOM is removed when reading. A single operation is limited to 8 MiB. A batch holds up to 256 items, advances one item per Poll and stops at the first error. Completed items are kept, and items that were not submitted are null. Overwriting writes a temporary file in the same folder first and then replaces the original. Appends, batches and recursive deletes are not rolled back as a whole.

Use only absolute paths on local drives. Create the folders you need with Directory.Create first. The folders that can be read and written are SimLinkIO inside the temporary folder, SimLinkIO inside Documents, and `Electronic Arts/<game folder>/SimLinkIO` and `Electronic Arts/<game folder>/TownChronicle` inside Documents. Each mod should use its own subfolder. Deleting these root folders is not allowed, and reparse points at or below them are rejected. Being able to check whether a path exists, or to locate Mods, does not grant read or write access.
