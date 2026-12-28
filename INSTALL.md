# Single-player installation

1. Exit Empyrion completely.
2. Download `MRM-SinglePlayer-v1.7.zip` from the [latest release](https://github.com/zernon916/Empyrion-MRM-Mass-Rename-Mod-And-Other-TOOLS-/releases/latest).
3. Extract the archive. It contains a `ScriptRename` folder with `ScriptRename.dll` and `ScriptRename_Info.yaml`.
4. In Steam, right-click Empyrion, choose Properties, Installed Files, then Browse. Open `Content/Mods`.
5. Copy the extracted `ScriptRename` folder into `Content/Mods`. If updating, back up the old folder first, then replace the two mod files.
6. Restart Empyrion, load a single-player save, and type `!rename` in chat.

The final paths should be

    Content/Mods/ScriptRename/ScriptRename.dll
    Content/Mods/ScriptRename/ScriptRename_Info.yaml

Choose a structure and group, select devices, enter a template, and review the preview before applying. Try a small group in a copied save first.

## Troubleshooting

- If `!rename` does nothing, check the game log for `Loaded Mod 'ScriptRename'`. Verify the folder and filenames above.
- If the native dialog appears instead of the viewer, use the log's ScriptRename messages to diagnose the dialogue or viewer failure.
- Game updates can change the internal interfaces used by the mod. Include the game build, mod version and relevant log lines in a bug report.
- This release is for single-player. A dedicated server release is not included.
