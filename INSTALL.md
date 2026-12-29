# Installation

## Dedicated server

1. Stop the dedicated server and back up your save and any existing `Content/Mods/ScriptRename` folder.
2. Extract the server ZIP into the dedicated server's `Content/Mods` directory. The `ScriptRename` folder should contain `ScriptRename.dll`, `RenameApi.dll` and `ScriptRename_Info.yaml`.
3. Start the server. Check the dedicated and playfield logs for ScriptRename loading.

The server component retains the legacy command-file interface. The 1.12 client viewer uses the game's native name update path. This package does not provide a server-only viewer.

## Each player

1. Exit Empyrion completely and back up any existing `Content/Mods/ScriptRename` folder.
2. Extract the client ZIP into the game installation's `Content/Mods` directory.
3. Start Empyrion and join the server. Type `!rename` in chat. If the game does not deliver the chat event to the client mod, run `Content/Mods/ScriptRename/Open Mass Rename.cmd` while in game.
4. Select a structure, group and device, then preview and confirm. Reopen the control panel to check the change. Start with one device.

`device_names.tsv` is an optional local English label cache. To generate one from your installed scenario, run `python diagnostics/build_device_names.py --game-content "<game>\Content" --scenario "<scenario folder>" --output "<game>\Content\Mods\ScriptRename\device_names.tsv"` with the game closed. Without it the mod uses the game API or internal block names as a fallback.

## Troubleshooting

Check the client log for `Loaded Mod 'ScriptRename'` and the version. If a native update fails, include the viewer result, game build and relevant ScriptRename log lines in a report. Native submission does not guarantee server acceptance. Verify names after reopening the panel or rejoining.
