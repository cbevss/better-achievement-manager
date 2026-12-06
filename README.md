# Better Achievement Manager

A one-window remake of [Steam Achievement Manager 7.0.41](https://github.com/gibbed/SteamAchievementManager)
by gibbed. It does the same things with a redesigned interface.

## Install
Download `BetterAchievementManager-win-Setup.exe` from the [latest release](https://github.com/cbevss/better-achievement-manager/releases/latest)
and run it. It installs for your Windows account only, so it doesn't ask for admin rights, and it adds a Start menu shortcut.
.NET is bundled inside. To uninstall, use Settings → Apps.

If you'd rather not install, `BetterAchievementManager-win-Portable.zip` runs from any folder. Don't put it in the Steam folder.

Steam must be running and signed in.

### Updates
Each time the installed app starts, it checks GitHub for a new release and downloads it in the background.
When the update is ready, a note appears at the bottom of the library. Select **Restart** to update now. If you keep working,
the update installs when you close the app.

## What it does (same as the original)
- Lists the games you own that have achievements, using SAM's game list and Steam's ownership check.
- Filters by Games, Demos, Mods and Other, searches by name, adds a game by app ID, and refreshes the list.
- For a game, it can:
  - unlock or lock achievements one at a time
  - unlock, lock or invert everything shown
  - edit stats after you tick "Allow editing stats"
  - reset all stats, optionally locking every achievement too
  - save to Steam
- Protected achievements and stats are read-only, the same as the original.

## What's different
- One window: your library is on the left and the game is on the right. Each game still runs in its own
  hidden helper process (`AchievementManager.exe --worker <appid>`), because Steam ties one game to each process.
- The progress rail in the header has one tick per achievement:
  - brass for unlocked
  - grey for locked
  - teal for changes you haven't saved yet
- Changes aren't sent to Steam until you select **Save to Steam**. The bar at the bottom shows how many are pending,
  and the app asks before you switch games or close with unsaved changes.
- Keyboard: Ctrl+F searches, Ctrl+L jumps to the game search, Ctrl+S saves, and Esc clears a search.

## Building
Requires the .NET 8 SDK.

```
cd SAMRemake
dotnet publish -c Release -r win-x86 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o ../dist
```

Build output goes to `C:\sam-src\build`. `SAMRemake/Directory.Build.props` sets this to keep paths short.

### Making a release
Releases are packed with [Velopack](https://velopack.io). Install it with `dotnet tool install -g vpk`.

```
cd SAMRemake
dotnet publish -c Release -r win-x86 --self-contained true -p:Version=X.Y.Z -o publish
vpk download github --repoUrl https://github.com/cbevss/better-achievement-manager -o releases
vpk pack --packId BetterAchievementManager --packVersion X.Y.Z --packDir publish --mainExe AchievementManager.exe --packTitle "Better Achievement Manager" --icon Assets\app.ico --runtime win-x86 -o releases
```

Running `vpk download` first lets `vpk pack` build a small delta update from the previous version.
Then create a GitHub release tagged `vX.Y.Z` and upload everything `vpk pack` made for X.Y.Z:
- `BetterAchievementManager-win-Setup.exe`
- `BetterAchievementManager-win-Portable.zip`
- the full and delta `.nupkg` files
- `releases.win.json`, `assets.win.json` and `RELEASES`

## License
MIT, see [LICENSE](LICENSE). The code taken from the original SAM stays under its zlib license (see Credits).

## Credits
The Steam interop (`SAMRemake/Steam`), the schema parser (`SAMRemake/Schema`), and the game-list and ownership logic
come from gibbed's Steam Achievement Manager, used under the zlib license (see `SAMRemake/LICENSE-original-SAM.txt`).
Files copied from the original keep their copyright headers; ported files are marked as such.
