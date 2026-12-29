// ScriptRename.cs - companion mod for EmpyrionScripting (game build 5264 / v1.21).
//
// Reads rename commands from rename_commands.txt in this mod's folder and sets the
// block/device custom name in the live structure data. The name is the same value that
// the control panel / device list shows and that EmpyrionScripting reads as
// IBlockData.CustomName.
//
// WHY THIS IS A HACK:
// The public Mod API only has a getter for IBlock.CustomName. This mod uses reflection
// to reach the game's internal device-name table:
//   Eleon.ModBridge.StructureBridge.ecc (EntityChunkCluster)
//     -> MemoryCollection -> ViewHelper -> DriveSerializer
//        -> List<MemoryLoader> { groupName, List<Vector3i> positions, List<string> names }
// Game fields are name-obfuscated (many are called "nextLine"), so every link is found
// by FIELD TYPE, not by field name. A game update can break this. If a link is missing
// the mod logs a FAIL line and does nothing.
//
// COMMAND FILE (one command per line, UTF-8, '#' starts a comment):
//   <entityId>|<x>|<y>|<z>|<new name>
//   entityId = id of the vessel/base entity (script: E.Id)
//   x,y,z    = block position inside the structure (script: block.Position)
//   new name = text to show; empty text clears the name
//
// RESULT FILE: rename_result.txt in the same folder, one OK/FAIL line per command.

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Eleon.Modding;

namespace ScriptRename
{
    public class ScriptRenameMod : IMod
    {
        private const string CommandFileName = "rename_commands.txt";
        private const string ResultFileName = "rename_result.txt";

        private IModApi modApi;
        private IPlayfield playfield;
        private string modDir;
        private string queuePath;
        private string resultPath;
        private DateTime nextCheck = DateTime.MinValue;
        private RenameDialog dialog;
        private WebRename web;
        private volatile bool openFromChat;
        private volatile bool closeFromChat;
        private volatile int renameChatSender;
        private volatile int closeChatSender;
        private DateTime lastRenameOpen = DateTime.MinValue;

        public void Init(IModApi modApi)
        {
            this.modApi = modApi;
            dialog = new RenameDialog(modApi, ProcessLine);
            try
            {
                modDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                queuePath = Path.Combine(modDir, CommandFileName);
                resultPath = Path.Combine(modDir, ResultFileName);
                if (!File.Exists(queuePath))
                {
                    File.WriteAllText(queuePath, "");
                }
            }
            catch (Exception ex)
            {
                LogError("init paths: " + ex.Message);
            }
            web = new WebRename(modApi, ProcessLine, modDir);

            modApi.Application.OnPlayfieldLoaded += OnPlayfieldLoaded;
            modApi.Application.OnPlayfieldUnloading += OnPlayfieldUnloading;
            modApi.Application.Update += OnUpdate;
            modApi.Application.ChatMessageSent += OnChatMessage;

            Log("loaded. Commands: " + queuePath);
        }

        public void Shutdown()
        {
            if (web != null) web.Stop();
            try
            {
                if (modApi != null)
                {
                    modApi.Application.OnPlayfieldLoaded -= OnPlayfieldLoaded;
                    modApi.Application.OnPlayfieldUnloading -= OnPlayfieldUnloading;
                    modApi.Application.Update -= OnUpdate;
                    modApi.Application.ChatMessageSent -= OnChatMessage;
                }
            }
            catch (Exception)
            {
            }
        }

        private void OnPlayfieldLoaded(IPlayfield pf)
        {
            playfield = pf;
        }

        private void OnChatMessage(Eleon.MessageData message)
        {
            if (message == null) return;
            string text = (message.Text ?? "").Trim();
            if (!string.Equals(text, "!rename", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(text, "!renameclose", StringComparison.OrdinalIgnoreCase)) return;
            Log("chat command received; sender " + message.SenderEntityId);
            if (string.Equals(text, "!rename", StringComparison.OrdinalIgnoreCase))
            {
                renameChatSender = message.SenderEntityId;
                openFromChat = true;
            }
            else
            {
                closeChatSender = message.SenderEntityId;
                closeFromChat = true;
            }
        }

        private void OnPlayfieldUnloading(IPlayfield pf)
        {
            if (dialog != null) dialog.Reset();
            if (ReferenceEquals(playfield, pf))
            {
                playfield = null;
            }
        }

        private void OnUpdate()
        {
            if (closeFromChat)
            {
                closeFromChat = false;
                IPlayer player = modApi.Application.LocalPlayer;
                if (player != null && (closeChatSender == 0 || closeChatSender == player.Id))
                    if (web != null) web.CloseDialogue();
            }
            if (web != null) web.Update();
            if (dialog != null) dialog.Update();
            if (web != null && web.TakeOpenRequest())
            {
                Log("server requested rename viewer");
                OpenRename();
            }
            if (openFromChat)
            {
                openFromChat = false;
                IPlayer player = modApi.Application.LocalPlayer;
                if (player != null && (renameChatSender == 0 || renameChatSender == player.Id))
                {
                    Log("opening rename for local player " + player.Id);
                    OpenRename();
                }
                else Log("rename ignored: local player unavailable or sender differs");
            }
            DateTime now = DateTime.UtcNow;
            if (now < nextCheck) return;
            nextCheck = now.AddSeconds(1);
            if (string.IsNullOrEmpty(queuePath)) return;

            try
            {
                string openPath = Path.Combine(modDir, "open_rename.txt");
                if (File.Exists(openPath))
                {
                    File.Delete(openPath);
                    OpenRename();
                }
                if (!File.Exists(queuePath)) return;

                // Move the queue away so new commands written by a script are not lost.
                string processing = queuePath + ".processing";
                if (File.Exists(processing)) File.Delete(processing);
                try
                {
                    File.Move(queuePath, processing);
                }
                catch (IOException)
                {
                    return; // script is writing right now; try again next second
                }

                string[] lines = File.ReadAllLines(processing, Encoding.UTF8);
                File.Delete(processing);
                if (lines.Length == 0) return;

                StringBuilder results = new StringBuilder();
                results.AppendLine("# " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                foreach (string raw in lines)
                {
                    string line = (raw ?? "").Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    string result = ProcessLine(line);
                    results.AppendLine(result);
                    Log(result);
                }

                try
                {
                    File.WriteAllText(resultPath, results.ToString(), Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    LogError("result file write failed: " + ex.Message);
                }
            }
            catch (Exception ex)
            {
                LogError("queue error: " + ex.Message);
            }
        }

        private void OpenRename()
        {
            DateTime now = DateTime.UtcNow;
            if (now - lastRenameOpen < TimeSpan.FromSeconds(3)) return;
            lastRenameOpen = now;
            if (web == null || !web.Open())
                if (dialog != null) dialog.Open();
        }

        // <entityId>|<x>|<y>|<z>|<name>
        private string ProcessLine(string line)
        {
            string[] parts = line.Split(new[] { '|' }, 5);
            if (parts.Length != 5)
            {
                return "FAIL " + line + " | expected: entityId|x|y|z|new name";
            }

            int entityId, x, y, z;
            if (!int.TryParse(parts[0].Trim(), out entityId) ||
                !int.TryParse(parts[1].Trim(), out x) ||
                !int.TryParse(parts[2].Trim(), out y) ||
                !int.TryParse(parts[3].Trim(), out z))
            {
                return "FAIL " + line + " | entityId and x,y,z must be whole numbers";
            }

            string newName = parts[4] ?? "";
            string head = "[" + entityId + " " + x + "," + y + "," + z + "] ";

            try
            {
                IPlayfield pf = modApi.ClientPlayfield ?? playfield;
                if (pf == null)
                {
                    return "FAIL " + line + " | no playfield is loaded yet";
                }
                if (pf.Entities == null)
                {
                    return "FAIL " + line + " | playfield has no entity list";
                }

                IEntity entity;
                if (!pf.Entities.TryGetValue(entityId, out entity) || entity == null)
                {
                    return "FAIL " + line + " | entity " + entityId + " is not in the current playfield";
                }

                IStructure structure = entity.Structure;
                if (structure == null)
                {
                    return "FAIL " + line + " | entity " + entityId + " has no structure (not a vessel/base?)";
                }

                // Verify that a block exists at the position, and use the parent block
                // position for multi-block devices (same position the game uses for the name).
                IBlock block = structure.GetBlock(x, y, z);
                if (block == null)
                {
                    return "FAIL " + line + " | no block at " + x + "," + y + "," + z;
                }
                int blockType, shape, rotation;
                bool active;
                block.Get(out blockType, out shape, out rotation, out active);
                if (blockType == 0)
                {
                    return "FAIL " + line + " | no block at " + x + "," + y + "," + z + " (air)";
                }

                IBlock parent = block.ParentBlock ?? block;
                object posValue = GetBlockPosition(parent);
                if (posValue == null)
                {
                    return "FAIL " + line + " | cannot read the internal block position";
                }

                string before = structure.GetBlock(x, y, z).CustomName;
                string detail;
                if (!SetCustomName(structure, posValue, newName, out detail))
                {
                    return "FAIL " + line + " | " + detail;
                }

                string after = structure.GetBlock(x, y, z).CustomName;
                return "OK " + line + " | old='" + (before ?? "") + "' new='" + (after ?? "") + "'";
            }
            catch (Exception ex)
            {
                Exception inner = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                LogError(head + inner.GetType().Name + ": " + inner.Message);
                return "FAIL " + line + " | " + inner.GetType().Name + ": " + inner.Message;
            }
        }

        // BlockBridge has a private Vector3i field "blockPos"; ParentBlock gives the
        // parent block bridge of a multi-block device.
        private static object GetBlockPosition(IBlock block)
        {
            if (block == null) return null;
            FieldInfo posField = block.GetType()
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(f => f.FieldType.Name == "Vector3i");
            if (posField == null) return null;
            return posField.GetValue(block);
        }

        // Sets the name in the structure's DriveSerializer name table.
        private static bool SetCustomName(IStructure structure, object posValue, string newName, out string detail)
        {
            detail = "";
            if (structure == null)
            {
                detail = "structure is null";
                return false;
            }

            // StructureBridge.ecc -> EntityChunkCluster
            object ecc = ReadFieldOfType(structure, "EntityChunkCluster");
            if (ecc == null)
            {
                detail = "structure implementation '" + structure.GetType().FullName + "' has no EntityChunkCluster field (not supported in this mode)";
                return false;
            }

            object memoryCollection = ReadFieldOfType(ecc, "MemoryCollection");
            if (memoryCollection == null)
            {
                detail = "structure data (MemoryCollection) not found";
                return false;
            }

            object viewHelper = ReadFieldOfType(memoryCollection, "ViewHelper");
            if (viewHelper == null)
            {
                detail = "structure view (ViewHelper) not found";
                return false;
            }

            object driveSerializer = ReadFieldOfType(viewHelper, "DriveSerializer");
            if (driveSerializer == null)
            {
                detail = "device name table (DriveSerializer) not found";
                return false;
            }

            FieldInfo groupsField = driveSerializer.GetType()
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(f => f.FieldType.IsGenericType &&
                                     f.FieldType.GetGenericTypeDefinition() == typeof(List<>) &&
                                     f.FieldType.GetGenericArguments()[0].Name == "MemoryLoader");
            if (groupsField == null)
            {
                detail = "device name groups list not found";
                return false;
            }

            IList groups = groupsField.GetValue(driveSerializer) as IList;
            if (groups == null)
            {
                detail = "device name groups list is null";
                return false;
            }

            // 1) Update an existing entry for this position.
            foreach (object group in groups)
            {
                IList positions;
                IList names;
                if (!GetGroupLists(group, out positions, out names)) continue;
                int count = Math.Min(positions.Count, names.Count);
                for (int i = 0; i < count; i++)
                {
                    if (object.Equals(positions[i], posValue))
                    {
                        names[i] = newName;
                        return true;
                    }
                }
            }

            // 2) No entry yet: add one to the default (empty-name) group, else the first group.
            Type groupType = groupsField.FieldType.GetGenericArguments()[0];
            object target = null;
            foreach (object group in groups)
            {
                if (GetGroupName(group) == "")
                {
                    target = group;
                    break;
                }
            }
            if (target == null && groups.Count > 0) target = groups[0];
            if (target == null)
            {
                try
                {
                    target = Activator.CreateInstance(groupType, new object[] { "" });
                }
                catch (Exception)
                {
                    target = Activator.CreateInstance(groupType);
                }
                groups.Add(target);
            }

            // Game's own way to add a new position entry: MemoryLoader.CleanComponent(pos)
            // adds the position, a null name and the tracking entry.
            MethodInfo addMethod = groupType
                .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(m => m.Name == "CleanComponent" &&
                                     m.GetParameters().Length == 1 &&
                                     m.GetParameters()[0].ParameterType == posValue.GetType());
            if (addMethod == null)
            {
                detail = "cannot find the method that adds a device name entry";
                return false;
            }
            addMethod.Invoke(target, new object[] { posValue });

            IList p2, n2;
            if (!GetGroupLists(target, out p2, out n2))
            {
                detail = "cannot read the device name lists after adding an entry";
                return false;
            }
            int last = Math.Min(p2.Count, n2.Count) - 1;
            for (int i = 0; i <= last; i++)
            {
                if (object.Equals(p2[i], posValue))
                {
                    n2[i] = newName;
                    return true;
                }
            }

            detail = "new name entry was not added";
            return false;
        }

        internal static object ReadFieldOfType(object instance, string typeName)
        {
            if (instance == null) return null;
            FieldInfo f = instance.GetType()
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(x => x.FieldType.Name == typeName);
            if (f == null) return null;
            return f.GetValue(instance);
        }

        internal static string GetGroupName(object group)
        {
            FieldInfo f = group.GetType()
                .GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(x => x.FieldType == typeof(string));
            if (f == null) return null;
            return f.GetValue(group) as string;
        }

        // MemoryLoader has List<Vector3i> positions and List<string> names (both obfuscated
        // to the same field name), plus a HashSet<Vector3i>. Pick them by element type.
        internal static bool GetGroupLists(object group, out IList positions, out IList names)
        {
            positions = null;
            names = null;
            foreach (FieldInfo f in group.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!f.FieldType.IsGenericType) continue;
                Type def = f.FieldType.GetGenericTypeDefinition();
                if (def != typeof(List<>)) continue;
                Type arg = f.FieldType.GetGenericArguments()[0];
                if (arg.Name == "Vector3i") positions = f.GetValue(group) as IList;
                else if (arg == typeof(string)) names = f.GetValue(group) as IList;
            }
            return positions != null && names != null;
        }

        internal static Dictionary<string, List<VectorInt3>> ReadDeviceGroups(IStructure structure)
        {
            var result = new Dictionary<string, List<VectorInt3>>(StringComparer.Ordinal);
            object value = structure;
            foreach (string type in new[] { "EntityChunkCluster", "MemoryCollection", "ViewHelper", "DriveSerializer" })
            {
                value = ReadFieldOfType(value, type);
                if (value == null) return result;
            }
            FieldInfo field = value.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .FirstOrDefault(f => f.FieldType.IsGenericType &&
                    f.FieldType.GetGenericTypeDefinition() == typeof(List<>) &&
                    f.FieldType.GetGenericArguments()[0].Name == "MemoryLoader");
            IList groups = field == null ? null : field.GetValue(value) as IList;
            if (groups == null) return result;
            foreach (object group in groups)
            {
                if (group == null) continue;
                string name = GetGroupName(group) ?? "";
                IList positions, names;
                if (!GetGroupLists(group, out positions, out names)) continue;
                List<VectorInt3> list;
                if (!result.TryGetValue(name, out list)) result[name] = list = new List<VectorInt3>();
                foreach (object pos in positions)
                {
                    if (pos == null) continue;
                    Type type = pos.GetType();
                    FieldInfo x = type.GetField("x"), y = type.GetField("y"), z = type.GetField("z");
                    if (x == null || y == null || z == null) continue;
                    var p = new VectorInt3(Convert.ToInt32(x.GetValue(pos)),
                        Convert.ToInt32(y.GetValue(pos)), Convert.ToInt32(z.GetValue(pos)));
                    if (!list.Contains(p)) list.Add(p);
                }
            }
            return result;
        }

        internal static bool IsPlayerStructure(IEntity entity, IPlayer player)
        {
            if (entity == null || player == null || entity.Structure == null || entity.IsProxy || entity.IsPoi)
                return false;
            if (entity.Type != EntityType.BA && entity.Type != EntityType.CV &&
                entity.Type != EntityType.SV && entity.Type != EntityType.HV) return false;
            FactionData owner = entity.Faction;
            if (owner.Group == FactionGroup.Player) return owner.Id == player.Id;
            if (owner.Group != FactionGroup.Faction || player.FactionData.Group != FactionGroup.Faction ||
                owner.Id != player.FactionData.Id) return false;
            return player.FactionRole == FactionRole.Founder || player.FactionRole == FactionRole.Admin ||
                player.FactionRole == FactionRole.Member;
        }

        private void Log(string text)
        {
            try { modApi.Log("ScriptRename: " + text); } catch (Exception) { }
        }

        private void LogError(string text)
        {
            try { modApi.LogError("ScriptRename: " + text); } catch (Exception) { }
        }
    }
}

namespace ScriptRename
{
    // Kept in this source file for compatibility with single-file mod compilation.
    internal sealed class RenameDialog
    {
        private readonly IModApi api;
        private readonly Func<string, string> execute;
        private int generation, playerId, entityId, page;
        private string group = "", template = "{name}", color = "";
        private int operation;
        private Dictionary<string, List<VectorInt3>> deviceGroups = new Dictionary<string, List<VectorInt3>>();
        private List<string> preview = new List<string>();
        private List<string> labels = new List<string>();
        private Action<int, string> action;
        private Action pending;
        private DateTime pendingAt;

        internal RenameDialog(IModApi api, Func<string, string> execute)
        {
            this.api = api;
            this.execute = execute;
        }

        internal void Reset() { generation++; action = null; pending = null; preview.Clear(); }

        internal void Update()
        {
            if (pending == null || DateTime.UtcNow < pendingAt) return;
            Action next = pending;
            pending = null;
            try { next(); }
            catch (Exception ex) { api.LogError("ScriptRename dialog: " + ex.Message); Reset(); }
        }

        internal void Open()
        {
            Reset();
            IPlayer player = api.Application.LocalPlayer;
            if (player == null) { api.LogWarning("ScriptRename: no local player for dialog"); return; }
            playerId = player.Id;
            entityId = 0; group = ""; template = "{name}"; color = ""; operation = 0;
            StructureChoice();
        }

        private IPlayfield Field { get { return api.ClientPlayfield; } }
        private IStructure Structure()
        {
            IEntity e;
            return Field != null && Field.Entities != null &&
                Field.Entities.TryGetValue(entityId, out e) && e != null ? e.Structure : null;
        }

        private void Show(string title, string body, string[] buttons, string initial,
            Action<int, string> callback)
        {
            int token = ++generation;
            action = callback;
            DialogConfig config = new DialogConfig {
                TitleText = title, BodyText = body, ButtonTexts = buttons,
                ButtonIdxForEsc = -1, ButtonIdxForEnter = 0,
                MaxChars = 160, InitialContent = initial ?? "", Placeholder = "Enter text"
            };
            try
            {
                bool shown = api.GUI.ShowDialog(config,
                    delegate(int index, string link, string input, int id, int value) {
                        if (token != generation || (id != 0 && id != playerId)) return;
                        generation++;
                        pendingAt = DateTime.UtcNow.AddMilliseconds(350);
                        pending = delegate { callback(index, input ?? ""); };
                    }, 0);
                if (!shown) { Reset(); api.LogWarning("ScriptRename: dialog could not be shown"); }
            }
            catch (Exception ex) { Reset(); api.LogError("ScriptRename dialog: " + ex.Message); }
        }

        private void StructureChoice()
        {
            IPlayer player = api.Application.LocalPlayer;
            if (player == null) { Reset(); return; }
            var structures = Field == null || Field.Entities == null ? new List<IEntity>() :
                Field.Entities.Values.Where(e => ScriptRenameMod.IsPlayerStructure(e, player)).ToList();
            if (player.CurrentStructure != null && ScriptRenameMod.IsPlayerStructure(player.CurrentStructure.Entity, player) &&
                !structures.Any(e => e.Id == player.CurrentStructure.Id))
                structures.Add(player.CurrentStructure.Entity);
            structures = structures.OrderBy(e => DistanceSquared(e, player)).ThenBy(e => e.Id).ToList();
            page = 0;
            PickNearby(structures, player);
        }

        private static float DistanceSquared(IEntity entity, IPlayer player)
        {
            var a = entity.Position;
            var b = player.Position;
            float x = a.x - b.x, y = a.y - b.y, z = a.z - b.z;
            return x * x + y * y + z * z;
        }

        private void PickNearby(List<IEntity> structures, IPlayer player)
        {
            var subset = structures.Take(5).ToList();
            string body = subset.Count == 0 ? "No loaded structures found nearby." :
                string.Join("\n", subset.Select((e, i) => (i + 1) + ". " + e.Name +
                    " [" + e.Id + "] " + Math.Sqrt(DistanceSquared(e, player)).ToString("0") + " m").ToArray());
            Show("Mass Rename - nearest first", body,
                Enumerable.Range(0, 5).Select(i => i < subset.Count ? ShortLabel(subset[i].Name, i) : "-").ToArray(), "",
                delegate(int i, string input) {
                    if (i >= 0 && i < subset.Count) { entityId = subset[i].Id; GroupChoice(); }
                    else Reset();
                });
        }

        private static string ShortLabel(string name, int index)
        {
            if (string.IsNullOrEmpty(name)) return (index + 1).ToString();
            return name.Length > 22 ? name.Substring(0, 21) + "…" : name;
        }

        private void SearchStructure(string message)
        {
            Show("Find structure", message, new[] { "Search", "Back", "Cancel" }, "",
                delegate(int i, string input) {
                    if (i == 1) { StructureChoice(); return; }
                    if (i != 0) { Reset(); return; }
                    string query = input.Trim();
                    if (query.Length == 0) { SearchStructure("Enter a name to search."); return; }
                    var matches = Field == null || Field.Entities == null ? new List<IEntity>() :
                        Field.Entities.Values.Where(e => e != null && e.Structure != null &&
                            (e.Name ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                        .OrderBy(e => e.Name).ToList();
                    if (matches.Count == 0) { SearchStructure("No loaded structures match. Try again."); return; }
                    page = 0;
                    PickStructure(matches);
                });
        }

        private void PickStructure(List<IEntity> matches)
        {
            int start = page * 2;
            var subset = matches.Skip(start).Take(2).ToList();
            string body = string.Join("\n", subset.Select((e, n) => (n + 1) + ". " + e.Name + " [" + e.Id + "]").ToArray());
            Show("Structures " + (page + 1), body,
                new[] { "1", "2", "Next", "Back", "Cancel" }, "",
                delegate(int i, string input) {
                    if (i >= 0 && i < subset.Count) { entityId = subset[i].Id; GroupChoice(); }
                    else if (i == 2) { page = (page + 1) % ((matches.Count + 1) / 2); PickStructure(matches); }
                    else if (i == 3) StructureChoice();
                    else if (i == 4) Reset();
                    else PickStructure(matches);
                });
        }

        private void GroupChoice()
        {
            IStructure s = Structure();
            if (s == null) { StructureChoice(); return; }
            deviceGroups = ScriptRenameMod.ReadDeviceGroups(s);
            var groups = deviceGroups.Keys.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            page = 0;
            PickGroup(groups);
        }

        private void PickGroup(List<string> groups)
        {
            var subset = groups.Skip(page * 3).Take(3).ToList();
            string body = subset.Count == 0 ? "No group records were found in this structure." :
                string.Join("\n", subset.Select((n, i) => (i + 1) + ". " + GroupLabel(n) + " (" +
                    deviceGroups[n].Count + " devices)").ToArray());
            Show("Choose device group", body + "\nPage " + (page + 1) + "/" + Math.Max(1, (groups.Count + 2) / 3),
                new[] { subset.Count > 0 ? ShortLabel(GroupLabel(subset[0]), 0) : "-",
                    subset.Count > 1 ? ShortLabel(GroupLabel(subset[1]), 1) : "-",
                    subset.Count > 2 ? ShortLabel(GroupLabel(subset[2]), 2) : "-", "Next", "Last" }, "",
                delegate(int i, string input) {
                    if (i >= 0 && i < subset.Count) { group = subset[i]; DeviceList(0); }
                    else if (i == 3) { page = (page + 1) % Math.Max(1, (groups.Count + 2) / 3); PickGroup(groups); }
                    else if (i == 4) { page = (page + Math.Max(1, (groups.Count + 2) / 3) - 1) % Math.Max(1, (groups.Count + 2) / 3); PickGroup(groups); }
                    else Reset();
                });
        }

        private static string GroupLabel(string name)
        {
            string label = System.Text.RegularExpressions.Regex.Replace(name ?? "", @"^CPG[\s:_-]*",
                "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return string.IsNullOrEmpty(label) ? "Unnamed group" : label;
        }

        private List<VectorInt3> GroupPositions(IStructure structure)
        {
            var fresh = ScriptRenameMod.ReadDeviceGroups(structure);
            List<VectorInt3> positions;
            return fresh.TryGetValue(group, out positions) ? positions : new List<VectorInt3>();
        }

        private void DeviceList(int offset)
        {
            IStructure s = Structure();
            if (s == null) { StructureChoice(); return; }
            var positions = GroupPositions(s)
                .OrderBy(p => p.z).ThenBy(p => p.x).ThenBy(p => p.y).ToList();
            offset = Math.Max(0, Math.Min(offset, Math.Max(0, positions.Count - 5)));
            string body = group + " | " + positions.Count + " devices\n" +
                string.Join("\n", positions.Skip(offset).Take(5).Select((p, i) =>
                    (offset + i + 1) + ". (" + p.x + ", " + p.y + ", " + p.z + ")").ToArray());
            Show("Devices in " + group, body, new[] { "Up", "Down", "Help", "Continue", "Back" }, "",
                delegate(int i, string input) {
                    if (i == 0) DeviceList(offset - 1);
                    else if (i == 1) DeviceList(offset + 1);
                    else if (i == 2) Help(delegate { DeviceList(offset); });
                    else if (i == 3) OperationChoice();
                    else GroupChoice();
                });
        }

        private void Help(Action back)
        {
            Show("Naming tags", "## = number padded to 2 digits\n### = 3 digits (and so on)\n" +
                "# = number\n$SN = structure name\n$SID = structure ID\n{name} = current name\n" +
                "{n} = number\n{x} {y} {z} = block coordinates\n" +
                "$RED $GREEN $BLUE $YELLOW $WHITE = color tags\n" +
                "[-] resets color.\nExample: $RED$SN Cargo ###",
                new[] { "Back" }, "", delegate(int i, string input) { back(); });
        }

        private void GroupInput()
        {
            Show("Device name / group", "Enter the exact saved custom device name (for example RENAME).",
                new[] { "Use", "Back", "Cancel" }, group,
                delegate(int i, string input) {
                    if (i == 1) { GroupChoice(); return; }
                    if (i != 0) { Reset(); return; }
                    if (input.Trim().Length == 0) { GroupInput(); return; }
                    group = input.Trim(); OperationChoice();
                });
        }

        private void OperationChoice()
        {
            Show("Naming operation", "Choose how to change the device names.",
                new[] { "Rename", "Color", "Both", "Back", "Cancel" }, "",
                delegate(int i, string input) {
                    if (i < 0 || i > 4 || i == 4) { Reset(); return; }
                    if (i == 3) { GroupChoice(); return; }
                    operation = i;
                    if (i == 1) ColorChoice(); else TemplateInput();
                });
        }

        private void TemplateInput()
        {
            Show("Name template", "Enter a name template. Example: $SN Cargo ###",
                new[] { "Continue", "Help", "Back", "Cancel" }, template,
                delegate(int i, string input) {
                    if (i == 1) { template = input; Help(TemplateInput); return; }
                    if (i == 2) { OperationChoice(); return; }
                    if (i != 0) { Reset(); return; }
                    template = input;
                    if (operation == 2) ColorChoice(); else BuildPreview();
                });
        }

        private void ColorChoice()
        {
            Show("Name color", "Apply a color tag to the name text. Display depends on the game UI.",
                new[] { "Red", "Green", "Blue", "More", "Back" }, "",
                delegate(int i, string input) {
                    if (i == 0) { color = "#FF5555"; BuildPreview(); }
                    else if (i == 1) { color = "#55FF55"; BuildPreview(); }
                    else if (i == 2) { color = "#5599FF"; BuildPreview(); }
                    else if (i == 3) CustomColor();
                    else if (i == 4) { if (operation == 2) TemplateInput(); else OperationChoice(); }
                    else Reset();
                });
        }

        private void CustomColor()
        {
            Show("Custom color", "Enter a hex color such as #FFAA00, or none to remove color.",
                new[] { "Use", "Back", "Cancel" }, "#FFAA00",
                delegate(int i, string input) {
                    if (i == 1) { ColorChoice(); return; }
                    if (i != 0) { Reset(); return; }
                    string c = input.Trim();
                    if (string.Equals(c, "none", StringComparison.OrdinalIgnoreCase)) color = "";
                    else if (System.Text.RegularExpressions.Regex.IsMatch(c, "^#[0-9a-fA-F]{6}$")) color = c;
                    else { CustomColor(); return; }
                    BuildPreview();
                });
        }

        private void BuildPreview()
        {
            IStructure s = Structure();
            if (s == null) { StructureChoice(); return; }
            var positions = GroupPositions(s);
            preview = new List<string>();
            var display = new List<string>();
            int n = 0;
            if (positions != null) foreach (VectorInt3 pos in positions.OrderBy(p => p.x).ThenBy(p => p.y).ThenBy(p => p.z))
            {
                IBlock b = s.GetBlock(pos);
                if (b == null) continue;
                string old = b.CustomName ?? "";
                n++;
                string name = operation == 1 ? old : ExpandTemplate(template, old, n, pos, s.Entity.Name, entityId);
                if (operation != 0)
                {
                    name = System.Text.RegularExpressions.Regex.Replace(name, "</?color(?:=#[0-9a-fA-F]{6,8})?>", "",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (color.Length > 0) name = "<color=" + color + ">" + name + "</color>";
                }
                if (name.IndexOfAny(new[] { '\r', '\n', '|' }) >= 0) continue;
                preview.Add(entityId + "|" + pos.x + "|" + pos.y + "|" + pos.z + "|" + name);
                display.Add(old + " -> " + name);
            }
            page = 0;
            Preview(display);
        }

        private static string ExpandTemplate(string text, string old, int n, VectorInt3 pos, string structureName, int structureId)
        {
            // Expand tags in one pass so characters in substituted names stay literal.
            return System.Text.RegularExpressions.Regex.Replace(text ?? "",
                @"#+|\$SID|\$SN|\$(?:RED|GREEN|BLUE|YELLOW|WHITE)|\{(?:name|n|x|y|z)\}",
                delegate(System.Text.RegularExpressions.Match m) {
                    string tag = m.Value;
                    if (tag[0] == '#') return n.ToString().PadLeft(tag.Length, '0');
                    tag = tag[0] == '$' ? tag.ToUpperInvariant() : tag.ToLowerInvariant();
                    switch (tag) {
                        case "$SID": return structureId.ToString();
                        case "$SN": return structureName ?? "";
                        case "{name}": return old;
                        case "{n}": return n.ToString();
                        case "{x}": return pos.x.ToString();
                        case "{y}": return pos.y.ToString();
                        case "{z}": return pos.z.ToString();
                        case "$RED": return "[c][FF5555]";
                        case "$GREEN": return "[c][55FF55]";
                        case "$BLUE": return "[c][5599FF]";
                        case "$YELLOW": return "[c][FFFF55]";
                        case "$WHITE": return "[c][FFFFFF]";
                        default: return tag;
                    }
                }, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        private void Preview(List<string> display)
        {
            string body = "Structure ID " + entityId + " | " + group + "\nDevices: " + preview.Count +
                "\n" + string.Join("\n", display.Skip(page * 4).Take(4).ToArray());
            Show("Preview " + (page + 1), body, new[] { "Execute", "Next", "Edit", "Cancel" }, "",
                delegate(int i, string input) {
                    if (i == 0 && preview.Count > 0) { Execute(); return; }
                    if (i == 1) { page = (page + 1) % Math.Max(1, (display.Count + 3) / 4); Preview(display); }
                    else if (i == 2) OperationChoice();
                    else Reset();
                });
        }

        private void Execute()
        {
            int ok = 0, failed = 0;
            foreach (string command in preview)
            {
                // Verify membership again so changed groups are not silently renamed.
                string[] parts = command.Split(new[] { '|' }, 5);
                IStructure s = Structure();
                int x = int.Parse(parts[1]), y = int.Parse(parts[2]), z = int.Parse(parts[3]);
                IBlock b = s == null ? null : s.GetBlock(x, y, z);
                if (b == null || !GroupPositions(s).Contains(new VectorInt3(x, y, z))) { failed++; continue; }
                string result = execute(command);
                if (result.StartsWith("OK ")) ok++; else failed++;
            }
            Reset();
            Show("Mass Rename results", "Succeeded: " + ok + "\nFailed or changed: " + failed,
                new[] { "Start again", "Close" }, "",
                delegate(int i, string input) { if (i == 0) Open(); else Reset(); });
        }
    }
}
