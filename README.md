# AufgabenGepaeck (quest luggage)

Before the raid, packs the quest items of the selected map.

## How this mod was made (AI disclosure)

This mod was **programmed by Claude**, an AI assistant made by Anthropic.
**Kaan was the tester**: Kaan has no programming background, played with the mod
on SPT 5.0.0, reported what went wrong, and Claude fixed it. No human programmer
has reviewed the code. It is open source so anyone can check it — if you find a
bug, please open an [issue](https://github.com/Kaanori/spt-aufgabengepaeck/issues).

## Requirements

- SPT 5.0.0 (EFT 1.3.5.1). This version does not run on SPT 4.1 - see the older releases for that. This mod has a client part and a server part; the ZIP contains both.

## Installation

1. Download `AufgabenGepaeck-2.0.0.zip` from the [Releases](https://github.com/Kaanori/spt-aufgabengepaeck/releases) page.
2. Extract it **into your SPT game folder** (the folder that contains `EscapeFromTarkov.exe`).
   The ZIP already has the right layout; the mod ends up in `BepInEx/plugins/` (client part) and `SPT_Runtime/user/mods/AufgabenGepaeck/` (server part).
   On Windows, make sure "Extract All" does not add an extra subfolder.
3. Restart the SPT server and the game.

## Uninstall

Delete the mod's files from `BepInEx/plugins/` (client part) and `SPT_Runtime/user/mods/AufgabenGepaeck/` (server part) (settings: `BepInEx/config/` for client mods) and restart the SPT server and the game.

## What it does

- When the raid confirmation screen opens, the quest items for the selected map (markers, beacons, items to place or hand over) are packed from the stash into your gear. **There is no key to press.**
- It tells you what is missing.
- *Spare items for place/leave objectives* (0-3, default 1) packs extra pieces for markers and beacons, never for hand-over items.
- After the raid the Quest Case is tidied up: everything your active quests do not need goes back to the stash, keys go to the KM Case (Keymaster) if it has room.

## The Quest Case

![The Quest Case window with scrollbar](https://raw.githubusercontent.com/Kaanori/spt-aufgabengepaeck/main/docs/quest-case.png)

The **Quest Case** is a new item for people whose secure container is always
full. It takes **2x2** cells in the secure container and holds one grid of
**10 x 30 = 300 cells** inside (configurable). It accepts everything **except
items that have grids of their own** (backpacks, rigs, cases, wallets, secure
containers, the Quest Case itself) - no storage inside storage.

When a Quest Case sits anywhere inside your secure container, Aufgaben-Gepaeck
packs the quest items for the selected map **into the Quest Case first**.
Without a Quest Case the items go into the other places you allow.

A 30-row grid does not fit on screen, so the Quest Case window **scrolls**:
mouse wheel (whole rows), a scroll bar on the right, and while dragging an
item the window scrolls by itself when you hold it at the top or bottom edge.
The game's own grid is kept as it is (any item size, drag and drop, sorting
button) - it is only shown through a clipping frame that moves it.

**Where to get it:** Therapist, loyalty level 1, 50,000 RUB (configurable).

### Two parts

| Part | File | Goes to |
|---|---|---|
| Client plugin | `AufgabenGepaeck.dll` | `BepInEx/plugins/` |
| Server mod (creates the item) | `AufgabenGepaeckServer.dll` + `questcase.json` | `SPT_Runtime/user/mods/AufgabenGepaeck/` |

The server mod clones the vanilla Ammunition case (2x2, its 3D model), gives
it the new grid and adds it to the grid filters of **every** secure container
(everything under the `MobContainer` class, including containers added by
other mods - done at server start and again on the first client request, after
all mods have loaded). Nothing in the database files is touched; all changes
happen in memory at runtime.

Fixed IDs (never change them, or bought cases disappear from the profile):
case `61afb620726b3782be0c8801`, trader offer `61afb620726b3782be0c8802`,
grid `61afb620726b3782be0c8803`.

### Settings

`questcase.json` (next to the server DLL, restart the server after changes):

| Key | Default | Meaning |
|---|---|---|
| `Breite` | 10 | grid width (cellsH), 1-20 |
| `Hoehe` | 30 | grid height (cellsV), 1-100 - only ever grow it while items are inside |
| `Haendler` | Therapist | trader id selling it |
| `Stufe` | 1 | loyalty level |
| `Preis` | 50000 | price in roubles |
| `BeimHaendler` | true | false = not sold at all |

F12 menu (BepInEx ConfigurationManager):

| Section | Setting | Default | Meaning |
|---|---|---|---|
| 1. General | Enabled | on | master switch |
| 1. General | Include any-map quests | on | also pack for objectives that are not tied to a map |
| 1. General | Maximum per item | 10 | upper limit per item |
| 1. General | Spare items for place/leave objectives | 1 | extra pieces (0-3) |
| 2. Destination | Backpack / Tactical rig / Pockets | on | allowed places |
| 2. Destination | Secure container | off | may the secure container be used |
| 2. Destination | Secure container first | on | if allowed, fill it first |
| 2. Destination | Quest Case first | on | fill a Quest Case inside the secure container before anything else (independent of "Secure container") |
| 3. Display | In-game message | on | what was packed, what is missing |
| 5. Quest Case | Scrollable window | on | off = the game's full-height window |
| 5. Quest Case | Visible rows | 10 | max. visible rows (also capped to screen height) |
| 5. Quest Case | Rows per wheel notch | 2 | |
| 5. Quest Case | Sort like the stash | on | |
| 5. Quest Case | Clean up after raid | on | |

### Removing the mod

Empty the Quest Case first. If the server mod is removed, SPT deletes the case
from the profile on the next start (`removeModItemsFromProfile`) - **including
everything inside it**.

### Credits

The idea of a case in the secure container with a scrollable window comes from
**Keymaster** by **LennoxP90** (MIT, "KM Case" / "KM Vault"). The code here is
written independently; unlike Keymaster's virtualised key rows, it keeps the
game's real grid so items of any size work.

## Building from source

Needs the .NET 10 SDK and an SPT 5.0.0 installation (the server DLLs are referenced from there; the client references come from NuGet).

```bash
./build.sh             # Linux: build only
./build.sh --install   # build and copy into the game folder
```
```powershell
.\build.ps1            # Windows
.\build.ps1 -Install
```

The game folder is set in `Directory.Build.props` (Windows default `C:/SPT`)
or via the environment variable `SPT_DIR`.

## Support

Bugs and questions: [GitHub issues](https://github.com/Kaanori/spt-aufgabengepaeck/issues).

## License

MIT — see [LICENSE](https://github.com/Kaanori/spt-aufgabengepaeck/blob/main/LICENSE).
