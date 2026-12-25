# AufgabenGepaeck (quest luggage)

**Never forget a quest item again.** Before the raid the mod packs everything your quests need on the selected map, and it adds the **Quest Case**: 300 cells of space in your secure container.

![The Quest Case window with scrollbar](https://raw.githubusercontent.com/Kaanori/spt-aufgabengepaeck/main/docs/quest-case.png)

## Features

### 🎒 Packing before the raid

| Feature | What it does |
|---|---|
| **Packs by itself** | When the raid confirmation screen opens, the quest items for the selected map (markers, beacons, items to place or hand over) go from the stash into your gear. **There is no key to press** |
| **Tells you what is missing** | An in-game message shows what was packed and what you do not have |
| **Spare items** | Packs extra markers and beacons (0-3, default 1), never extra hand-over items |
| **Tidies up after the raid** | Everything your active quests do not need goes from the Quest Case back to the stash, keys go to the KM Case (Keymaster) if it has room |

### 📦 The Quest Case

| Property | Details |
|---|---|
| **Size** | Takes **2x2** cells and holds one grid of **10 x 30 = 300 cells** (configurable) |
| **Where to get it** | Therapist, loyalty level 1, 50,000 RUB (configurable) |
| **Accepts** | Everything **except items that have grids of their own** (backpacks, rigs, cases, wallets, secure containers, the Quest Case itself) |
| **Window** | Scrolls with the mouse wheel, the scroll bar, or by itself while you drag an item to the top or bottom edge |

When a Quest Case is anywhere inside your secure container, quest items are packed **into it first**. Without one they go into the other places you allow.

---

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

**First empty the Quest Case**, otherwise SPT deletes it together with everything inside.

Delete the mod's files from `BepInEx/plugins/` (client part) and `SPT_Runtime/user/mods/AufgabenGepaeck/` (server part) (settings: `BepInEx/config/` for client mods) and restart the SPT server and the game.

---

## Settings

### F12 menu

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
| 5. Quest Case | Rows per wheel notch | 2 | rows per notch of the mouse wheel |
| 5. Quest Case | Sort like the stash | on | the sort button works like in the stash |
| 5. Quest Case | Clean up after raid | on | what no active quest needs goes back to the stash |

### Server: `questcase.json`

Next to the server DLL. Restart the server after changes.

| Key | Default | Meaning |
|---|---|---|
| `Breite` | 10 | grid width (cellsH), 1-20 |
| `Hoehe` | 30 | grid height (cellsV), 1-100 - only ever grow it while items are inside |
| `Haendler` | Therapist | trader id selling it |
| `Stufe` | 1 | loyalty level |
| `Preis` | 50000 | price in roubles |
| `BeimHaendler` | true | false = not sold at all |

> **Before you remove the mod, empty the Quest Case.** If the server mod is removed, SPT deletes the case from the profile on the next start (`removeModItemsFromProfile`), **including everything inside it**.

---

## Technical details

| Part | File | Goes to |
|---|---|---|
| Client plugin | `AufgabenGepaeck.dll` | `BepInEx/plugins/` |
| Server mod (creates the item) | `AufgabenGepaeckServer.dll` + `questcase.json` | `SPT_Runtime/user/mods/AufgabenGepaeck/` |

- **How the case is made:** the server mod clones the vanilla Ammunition case (2x2, its 3D model), gives it the new grid and adds it to the grid filters of **every** secure container, including containers added by other mods (done at server start and again on the first client request).
- **Nothing in the database files is touched.** All changes happen in memory at runtime.
- **The window keeps the game's own grid** (any item size, drag and drop, sorting button). It is only shown through a clipping frame that moves it.
- **Fixed IDs** (never change them, or bought cases disappear from the profile): case `61afb620726b3782be0c8801`, trader offer `61afb620726b3782be0c8802`, grid `61afb620726b3782be0c8803`.

## Credits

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
