# Raid Overlay

A performance overlay for **SPT 5.0 and 4.1** (Single Player Tushonka) that looks like part of the game. It shows FPS, 1% low, frame time, a live FPS graph, VRAM, and how busy your CPU, GPU and RAM are. **New in 1.2.0: [mod performance](#new-mod-performance)**, which shows how much CPU time each of your mods takes.

By **Merkaba Nine**.

> **Built with AI.** This mod was designed and tested by Merkaba Nine and written largely with the help of Claude, an AI coding assistant. The full source is here so anyone can read, check and build it.

![Switching between the sizes in a raid](images/in-raid.gif)

## New: mod performance

See what your mods cost you. Press **Ctrl+F10** and a second panel opens beside the side column, showing how much of each frame your mods take on the game's main thread. Press it again to go back.

![The large view with the mod performance panel beside it](images/mod-performance.gif)

- The total for all mods, next to the rest of the frame
- Each mod's average over the last 5 seconds and its worst frame of the last 60
- Up to eight rows. With more mods than that, the smallest are added up as "Others"
- After 15 seconds or more, closing the panel writes each mod's most expensive methods to `BepInEx/LogOutput.log`

It works by timing the places where the game calls into each mod, so it includes game functions that the mod calls itself. It does not include work a mod causes elsewhere in the game, such as more bots to draw, or GPU cost, and some mod code can be missed. SPT's own parts are left out. A file that holds two mods is listed as one.

The recorder is a second file, `RaidOverlay.ModCost.dll`. It sets up its timers while the game starts, even if you never open the panel, so expect a slower start or some stutter in the first menus. If you don't want it, delete that file and everything else works as before.

## New: keep the graphs running

Normally the overlay stops measuring while it is hidden, so the graphs have a gap when you bring it back. Turn on **Keep Graphs Running While Hidden** in the F12 menu and they keep going in the background, so there are no gaps. It is off by default, because it adds a little work while the overlay is hidden. Where the overlay is disabled, such as in the menu, nothing is measured.

## Pick your size

The overlay copies the look of Tarkov's own notifications, including the font, background and icon, and slides in and out with the game's menu sounds.

### Block (default)

A small panel in the corner with your FPS, 1% low, frame time and VRAM, a graph of the last 30 seconds, and bars for CPU, GPU and RAM. On the graph, green is your FPS and red is the slowest frame, so stutters stand out.

### Strip

Only the FPS line, for normal play.

### Large view

Nearly everything about your performance, as a tall column at the side or a wide bar at the top middle. Both show the same things:

- FPS, frame time, 1% low, 0.1% low and raid average
- FPS graph of the last 60 seconds, with the worst stutters labelled in milliseconds
- CPU use, a bar for each core, and how busy the game's main thread is
- GPU use, and its temperature if your driver reports it
- VRAM and RAM, split into Tarkov, other programs and free
- Read and write speed of the drive the game is on, with a small graph, and its temperature if the drive reports it
- What is holding your FPS back: "GPU limited" or "CPU limited"

## Other features

- **Raid summary.** After each raid, a notification shows your average FPS, 1% low, stutters, and peak VRAM, CPU, GPU and RAM.
- **Red alert icon.** The icon turns red when VRAM or RAM is nearly full, or right after a big stutter in a raid.
- **Out of the way.** The overlay hides while your inventory is open, and stays off in the menu, during raid loading, in the hideout and on trader visits. You can change each of these, or press F9 to bring it up anyway.
- **Any GPU brand.** Readings come from Windows, so it is made to work with NVIDIA, AMD and Intel cards.
- **Light on performance.** CPU, GPU, memory and drive are read on a background thread. While the overlay is hidden it stops measuring, apart from the little the raid summary needs during a raid, unless you keep the graphs running.

## Install

1. Close the game.
2. Download the zip for your SPT version from [Releases](../../releases):
   - SPT 5.0: `RaidOverlay-1.2.0-SPT5.0.zip`
   - SPT 4.1: `RaidOverlay-1.2.0-SPT4.1.zip`
3. Extract it into your SPT folder (the one with `BepInEx` in it).
4. Check that you now have `BepInEx/plugins/RaidOverlay.dll`. Next to it is `RaidOverlay.ModCost.dll`, the mod cost recorder.

There is no server part, and no other mods are needed.

## Controls

| Key | Action |
| --- | --- |
| F9 | Hide or show the overlay, in the size you used last |
| Ctrl+F9 | Switch between the block and the strip. From the large view, go to the strip |
| Ctrl+Shift+F9 | Open the large view. Press again to move it between the side and the top middle |
| Ctrl+F10 | Open or close the mod cost panel |
| F12 | All settings, under "Raid Overlay" |

All the overlay shortcuts can be changed.

## Settings

Everything is in the F12 menu.

| Section | What you can change |
| --- | --- |
| Overlay | Shortcuts, keeping the graphs running while hidden, size, screen corner, position and scale, which large view opens first, and what happens in the menu, raid loading, hideout, trader visits and inventory |
| Rows | Turn the CPU, GPU and RAM bars, FPS graph and VRAM line on or off, set the graph length, turn off the drive line in the large view, and add a "GPU limited" / "CPU limited" tag to the block (off by default) |
| Icon And Alerts | Choose the icon, and when VRAM and RAM count as nearly full |
| Sounds | Choose the slide in and slide out sounds, or turn them off |
| Raid Summary | Turn the summary on or off |

In the menu, raid loading, hideout and trader visits, the overlay can be **Disabled** (default), use **SlowerUpdates** (every 3 seconds) or stay **Normal**.

## Good to know

- **Get the right zip.** The SPT 5.0 and 4.1 downloads are separate, and one does not work in place of the other.
- **No GPU temperature?** Some drivers don't report it, so that spot stays empty.
- **No drive temperature?** Most NVMe SSDs report it. Many SATA drives and hard drives don't, and then only the speeds show.
- **Drive speeds** cover everything using that drive, not only the game.
- **Gaps in the graph** are times when the overlay was hidden and not measuring. To avoid them, turn on Keep Graphs Running While Hidden.
- **Using [Mipmap Manager](https://github.com/Merkaba-Nine/MipmapManager) on SPT 4.1?** Raid Overlay takes the place of its overlay, shortcuts and raid summary, so nothing shows twice. Its texture features keep working and its settings are not changed. You can turn this off in the F12 menu with "Replace Its Overlay".

## Uninstall

Delete `RaidOverlay.dll`, `RaidOverlay.ModCost.dll` and `RaidOverlay-LICENSE.txt` from `BepInEx/plugins`. To remove your settings too, delete `BepInEx/config/com.merkabanine.raidoverlay.cfg`.

## Building from source

Each SPT version has its own branch:

- **SPT 5.0:** [`main`](../../tree/main)
- **SPT 4.1:** [`spt-4.1`](../../tree/spt-4.1)

Both build with the same commands. The finished `RaidOverlay.dll` is in `client/bin/Release` and the recorder, `RaidOverlay.ModCost.dll`, is in `modcost/bin/Release` (each in its `net472` folder for SPT 4.1).

```
dotnet build client/RaidOverlay.csproj -c Release
dotnet build modcost/ModCost.csproj -c Release
```

**SPT 5.0** needs the .NET 10 SDK. The game libraries come from the SPT team's package feed, which is set up in `NuGet.Config`, so there are no files to copy.

**SPT 4.1** needs the .NET SDK and targets .NET Framework 4.7.2. Copy these into `client/refs/` first:

- From `BepInEx/core`: `BepInEx.dll` and `0Harmony.dll`
- From `EscapeFromTarkov_Data/Managed`: `UnityEngine.dll`, `UnityEngine.CoreModule.dll`, `UnityEngine.IMGUIModule.dll`, `UnityEngine.TextRenderingModule.dll`, `UnityEngine.UIModule.dll`, `UnityEngine.UI.dll` and `Unity.TextMeshPro.dll`

## License

MIT, see [LICENSE](LICENSE).
