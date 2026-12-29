# Empyrion Mass Rename — Server testing

The in-game viewer lets players select a structure, control-panel group and devices, preview names and colors, and submit a batch rename. The 1.12 client uses the game's native control-panel synchronization path. This was tested successfully on a Reforged Eden 2 dedicated server with the 1.11 server component installed.

## Download

Get the client and server ZIPs from [Releases](https://github.com/zernon916/Empyrion-MRM-Mass-Rename-Mod-And-Other-TOOLS-/releases). Follow [INSTALL.md](INSTALL.md) before installing.

## Usage

Open Mass Rename, select a structure and group, select devices, enter a template, preview and confirm. The viewer uses the game's HTML dialogue. Multiplayer clients need the client mod. If `!rename` does not open the viewer, use the included `Open Mass Rename.cmd` while in the game. Chat delivery varies in multiplayer.

Templates support `$SN`, `$SID`, `{name}`, `{n}`, `{x}`, `{y}`, `{z}`, `#` numbering with additional hashes for padding, and `$RED`, `$GREEN`, `$BLUE`, `$YELLOW`, `$WHITE` color tags. `[-]` resets color.

## Compatibility

The working client is 1.12. The included 1.11 server component supplies the older server command-file interface and chat relay. The 1.12 viewer submits names through the native client control-panel update path. Server-only operation without a client mod is not supported. Game updates can change internal APIs. Test a small batch and reopen the control panel to verify persistence.

## Build

Install the .NET SDK. Run `build.ps1 -ManagedDir "<game>\Client\Empyrion_Data\Managed"` for the client. Run `server\build.ps1 -ManagedDir "<dedicated>\PlayfieldServer\EmpyrionPlayfieldServer_Data\Managed"` for the server. Game DLLs are not included.
