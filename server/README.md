# Legacy dedicated component

Build with `build.ps1` against the dedicated server's playfield `Managed` directory. The output contains `ScriptRename.dll`, `RenameApi.dll` and `ScriptRename_Info.yaml`.

The component provides the original command-file interface and the 1.11 chat relay. The 1.12 client viewer uses the game's native control-panel synchronization path. Installing the server component alone does not add the viewer to clients.

The command file accepts `entityId|x|y|z|new name` lines and writes `rename_result.txt` beside the mod. These local server commands are intended for trusted server scripts.
