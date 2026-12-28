# Empyrion Mass Rename Mod

Mass Rename provides a device naming page inside Empyrion's HTML viewer. Select a loaded structure and group, choose devices, preview names and colors, then apply the changes.

## Use

Type `!rename` in chat. The mod is a client mod for single-player testing. If the in-game viewer cannot start, it falls back to the native dialog. Use `!renameclose` if the viewer's dialogue needs closing.

The web page supports device selection, live previews, color tags, and numbering. It shows player- and faction-owned structures near the player. The ownership filter is based on game faction data and has not been validated for every permission setting.

## Install the single-player release

Download `MRM-SinglePlayer-v1.7.zip` from [Releases](https://github.com/zernon916/Empyrion-MRM-Mass-Rename-Mod-And-Other-TOOLS-/releases/latest). Extract the `ScriptRename` folder into Empyrion's `Content/Mods` folder while the game is closed. Restart and type `!rename` in chat.

See [INSTALL.md](INSTALL.md) for the full walkthrough and troubleshooting.

## Naming tags

| Tag | Meaning |
| --- | --- |
| `$SN` | Structure name |
| `$SID` | Structure entity ID |
| `#`, `##`, `###` | Sequence number with minimum width of one, two or three digits |
| `{name}` | Current device name or default name |
| `{n}` | Sequence number |
| `{x}`, `{y}`, `{z}` | Block coordinates |
| `$RED`, `$GREEN`, `$BLUE`, `$YELLOW`, `$WHITE` | Empyrion color markup |
| `[-]` | Reset color |

For example, `$SN-$SID-###` can produce `Hangar-1060-001`. Tags are case-insensitive.

## Build and install

Install a .NET SDK and locate Empyrion's `Client\Empyrion_Data\Managed` folder. From PowerShell run

```powershell
.\build.ps1 -ManagedDir "C:\Steam\steamapps\common\Empyrion - Galactic Survival\Client\Empyrion_Data\Managed"
```

With Empyrion closed, copy `build\ScriptRename.dll` and `build\ScriptRename_Info.yaml` to `Content\Mods\ScriptRename` in the game installation. Restart the game.

## Compatibility and limitations

The viewer, dialogue registration, group lookup and name writer rely on internal game types. Game updates can break them. Test on a copied save before bulk renaming. The dedicated dialogue has been tested in Reforged Eden 2; vanilla and other scenarios require verification. A dedicated server build is not included.

The existing `rename_commands.txt` interface accepts one `entityId|x|y|z|new name` command per line and writes `rename_result.txt` beside the mod.
