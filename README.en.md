# nonand2 Plus 17 Trainer

[日本語](README.md) ｜ **English**

An unofficial single-player cheat trainer for the Steam game *The NOexistenceN of Morphean Paradox : The Forest of Silver Shallots* (不/存在的逐梦者：银葱之森, app ID 3942480).

- `nonand2_Trainer.exe` … the trainer window (works from any folder)
- `Nonand2TrainerBridge.dll` … the BepInEx plugin that applies the effects inside the game

The two communicate through shared memory.

This is an unofficial tool. It is not affiliated with the developer or publisher of the game.

## Screenshots

![Combat tab](docs/combat-en.png)

| Exploration | Growth | Settings |
| --- | --- | --- |
| [![Exploration tab](docs/explore-en.png)](docs/explore-en.png) | [![Growth tab](docs/growth-en.png)](docs/growth-en.png) | [![Settings tab](docs/settings-en.png)](docs/settings-en.png) |

The window of v1.1.1. Gold and the other values are sample values.

## Download

Get `nonand2-trainer-*.zip` from [Releases](https://github.com/ymd3bro/nonand2-trainer/releases/latest).

## Installation

**Requirements**

| Requirement | Download |
| --- | --- |
| The game (Steam version) | [Steam store page](https://store.steampowered.com/app/3942480/) |
| BepInEx 6 (IL2CPP / Windows x64) | [BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793+dbc82f0.zip](https://builds.bepinex.dev/projects/bepinex_be/793/BepInEx-Unity.IL2CPP-win-x64-6.0.0-be.793%2Bdbc82f0.zip) (direct download, about 34 MB) |
| This trainer | `nonand2-trainer-*.zip` from [Releases](https://github.com/ymd3bro/nonand2-trainer/releases/latest) |

Other BepInEx builds are on the [official list](https://builds.bepinex.dev/projects/bepinex_be) (choose the zip that starts with `BepInEx-Unity.IL2CPP-win-x64-`).
Developed with BepInEx 6.0.0-be.793 and Unity 2022.3.62f2.

1. Install BepInEx 6 (IL2CPP) into the game folder, then start the game once and close it.
2. Put `Nonand2TrainerBridge.dll` into `<game folder>\BepInEx\plugins\`.
3. Put `nonand2_Trainer.exe` anywhere you like (the game folder is fine too).

To uninstall, delete these two files (and `nonand2_Trainer.lang`, if it exists).

### Hiding the black window (the BepInEx console)

With BepInEx installed, a black console window that shows the log opens together with the game. To hide it, open
`<game folder>\BepInEx\config\BepInEx.cfg` in Notepad and set `Enabled` under `[Logging.Console]` to `false`.

```ini
[Logging.Console]
Enabled = false
```

- The log is still written to `<game folder>\BepInEx\LogOutput.log`.
- `BepInEx.cfg` is created when the game is started once with BepInEx installed. Reinstalling BepInEx brings the console back.
- The red line `A scripted object ... has a different serialization layout when loading` in the console comes from the game itself on every start and has nothing to do with mods.

## Usage

1. Start `nonand2_Trainer.exe`, either before or after starting the game.
2. When the badge at the top shows "Connected", your current Gold, Black Crystal, Reputation and stamina are shown and every function is available.
   If it shows "Plugin DLL missing", do step 2 of the installation and restart the game.
3. Choose a tab on the left (Combat / Exploration / Growth) and click an item, or press its hotkey during the game.

- **Language:** choose **"日本語" / "English"** on the "Settings" tab. Your choice, the window opacity and the accent color are saved in `nonand2_Trainer.lang` next to the exe.
  Until you choose, the window is in Japanese if the Windows region or display language is Japanese, and in English otherwise.
- Hotkeys only work while the game or the trainer window is in front.
- The game keeps running behind the trainer, so what you click is applied at once (with the plugin installed, the game does not pause when you switch to another window).
- **Insert** shows the trainer over the game or minimizes it. It cannot appear over a game in exclusive full screen.
- If your PC has no numpad, choose "Laptop" on the "Settings" tab to use `Alt+digit` / `Ctrl+digit` instead.
- Instant actions pressed before the game is running (or before a save is loaded) are queued and applied automatically after you load a save.
- Closing the trainer turns every switch OFF.

## Functions (17)

### Switches (ON / OFF)

| Numpad | Laptop | Function |
| --- | --- | --- |
| Num 1 | Alt+1 | God Mode (your party takes no HP damage or trap damage) |
| Num 2 | Alt+2 | One-Hit Kill (attacks on enemies deal 9,999,999 damage) |
| Num 3 | Alt+3 | Infinite SAN (no SAN cost, no SAN damage) |
| Num 4 | Alt+4 | No Skill Cooldown |
| Num 5 | Alt+5 | Infinite Team Stamina (exploration) |
| Num 6 | Alt+6 | Infinite Personal Stamina (daily activities) |
| Num 7 | Alt+7 | Unlimited Items / Materials (items and talent materials are not used up) |
| Num 8 | Alt+8 | Cooking: Always Perfect |
| Ctrl+Num 7 | Ctrl+7 | Game Speed (x1.5 / 2.0 / 2.5 / 3.0 / 4.0) |

### Instant actions

| Numpad | Laptop | Function |
| --- | --- | --- |
| Num 9 | Alt+9 | Add Gold (the amount can be edited in the window, 999,999 by default) |
| Num 0 | Alt+0 | Max Affection (all companions) |
| Ctrl+Num 1 | Ctrl+1 | Black Crystal +99,999 |
| Ctrl+Num 2 | Ctrl+2 | Reputation +10,000 |
| Ctrl+Num 3 | Ctrl+3 | EXP +50,000 (all characters) |
| Ctrl+Num 4 | Ctrl+4 | Allocatable Points +99 (all characters) |
| Ctrl+Num 5 | Ctrl+5 | All Attributes +50 (all characters) |
| Ctrl+Num 6 | Ctrl+6 | Win Battle Instantly |

## About the window

- The pictures at the top and on the left are loaded at startup from the copies that Steam keeps on your PC for the library view
  (the exe does not contain them). If they are not found, the window is shown without them.
  To use your own picture on the left, put `trainer_cover.png` (or `.jpg`) in the same folder as the exe.
- The "∧" button at the top right folds the window up to its title row.
- The number next to a tab is how many of its switches are ON.
- The whole window scales with your Windows display scale (100%, 150% and so on).

## Notes

- Some recent fixes have not been tested enough in the running game yet: the crash when using skills that cost SAN,
  All Attributes +50, and the queue for instant actions.
- If something goes wrong, please open an [issue](https://github.com/ymd3bro/nonand2-trainer/issues) with the relevant lines of
  `<game folder>\BepInEx\LogOutput.log` and `ErrorLog.log`.
- For single-player use only. Use it at your own risk, and back up your save data first.
- A game update may break the trainer.
- This repository contains no game files and does not include BepInEx.
  The game art visible in the screenshots belongs to its rights holders and is not covered by the MIT License.

## Building

The C# compiler that ships with Windows (.NET Framework 4) is enough. No SDK is needed.

```powershell
.\build.ps1 -GameDir 'D:\SteamLibrary\steamapps\common\nonand2'
```

Pass a game folder that has BepInEx installed as `-GameDir`. The results are written to `build\`.
The icon of the exe is `trainer_icon.ico` (drawn for this trainer). To use another one, replace the file before building.

## Changelog

- **1.1.1** … Win Battle Instantly now also runs the game's own end of the battle (only during a battle; it is never queued). The trainer says "Plugin DLL missing" if the DLL is not in the game.
- **1.1.0** … New window design (tabs, live values, log, opacity, accent color, Insert key). What you do in the trainer is applied in the game at once. Replace both the exe and the plugin (DLL).
- **1.0.0** … First public version (17 functions, window in Japanese and English).

The versions were renumbered on 2026-12-20: 1.0.0 covers what was released as 1.0.0 and 1.1.0 (added English) until then, and 1.1.0 was briefly released as 1.2.0.

## License

[MIT License](https://github.com/ymd3bro/nonand2-trainer/blob/main/LICENSE)
