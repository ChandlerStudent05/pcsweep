# PC Sweep

A Windows app that shows what is filling your drive and suggests safe things to clean up.

| Tab | What it does |
|---|---|
| Space | A wheel chart of the drive that you can click into, folder by folder |
| Suggestions | Temporary files, caches, old downloads, duplicate files, folders worth compressing |
| Apps | Installed programs by size, with uninstall |
| Recycle Bin | Empty it, or delete individual items |
| Startup | Apps that start at sign-in, with Disable / Enable |

## New features

**Startup tab** (`Startup.cs`). Lists the `Run` registry keys, the Startup folders and Store-app startup tasks.
Disabling writes the same on/off switch Task Manager uses, so nothing is removed and every change can be undone.

![Startup tab](docs/startup.png)

**Duplicate files** (`Duplicates.cs`). Finds identical files in personal folders in three steps (same size, same
first 64 KB, same SHA-256), keeps one copy and suggests moving the rest to the Recycle Bin.

![Duplicate suggestions](docs/duplicates.png)

## Run it

Needs Windows 10 or 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
dotnet run
```

To build the single-file exe:

```
dotnet publish -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Layout

| File | Job |
|---|---|
| `Scanner.cs` | Walks the disk and builds the tree behind the wheel |
| `Suggestions.cs` | Turns a scan into clean-up suggestions; knows which folders belong to apps, games and projects |
| `Duplicates.cs` | Finds identical files |
| `Startup.cs` | Lists startup items and switches them on or off |
| `Actions.cs` | Safety checks and the actions themselves (recycle, delete, compress, uninstall) |
| `MainForm.cs` | The window and its tabs |
| `Sunburst.cs` | Draws the wheel |
| `Program.cs` | Entry point, plus test modes in debug builds |
