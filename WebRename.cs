using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Eleon.Modding;

namespace ScriptRename
{
    internal sealed class WebRename
    {
        private readonly IModApi api;
        private readonly Func<string, string> execute;
        private readonly ConcurrentQueue<Job> jobs = new ConcurrentQueue<Job>();
        private readonly Dictionary<string, HashSet<string>> allowed = new Dictionary<string, HashSet<string>>();
        private HttpListener listener;
        private Thread worker;
        private volatile string data = "[]";
        private string html;
        private string url;
        private object dialogueOwner;
        private Type dialogueType;
        private const string RenameState = "ScriptRename_Viewer";
        private object registeredStates;
        private readonly MultiplayerRename multiplayer;
        private readonly Dictionary<string, string> localLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private sealed class Job
        {
            public string Text;
            public string Result;
            public readonly ManualResetEvent Done = new ManualResetEvent(false);
        }

        internal WebRename(IModApi api, Func<string, string> execute, string directory)
        {
            this.api = api;
            this.execute = execute;
            multiplayer = new MultiplayerRename(api);
            try
            {
                string path = Path.Combine(directory, "device_names.tsv");
                if (File.Exists(path))
                    foreach (string line in File.ReadAllLines(path))
                    {
                        int separator = line.IndexOf('\t');
                        if (separator > 0 && separator < line.Length - 1)
                            localLabels[line.Substring(0, separator)] = line.Substring(separator + 1);
                    }
            }
            catch (Exception ex) { api.LogWarning("ScriptRename: device label cache: " + ex.Message); }
        }

        internal bool TakeOpenRequest() { return multiplayer.TakeOpenRequest(); }

        internal bool Open()
        {
            try
            {
                Refresh();
                if (listener == null) Start();
                Type type = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("DialogueSystem", false)).FirstOrDefault(t => t != null);
                object instance = type == null ? null : type.GetProperty("Instance", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).GetValue(null, null);
                MethodInfo running = type == null ? null : type.GetMethod("IsRunning", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (instance != null && running != null && !(bool)running.Invoke(instance, null))
                    TryStartRenameDialogue(type, instance, running);
                if (instance == null || running == null || !(bool)running.Invoke(instance, null))
                {
                    api.LogWarning("ScriptRename: in-game dialogue unavailable; using native dialog.");
                    Stop();
                    return false;
                }
                MethodInfo method = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                    .First(m => m.Name == "API_OpenHtmlWindow" && m.GetParameters().Length == 9);
                method.Invoke(instance, new object[] { "Mass Rename", url, 0.08f, 0.08f, 0.84f, 0.84f, true, null, true });
                api.Log("ScriptRename: HTML viewer requested");
                return true;
            }
            catch (Exception ex)
            {
                api.LogWarning("ScriptRename: HTML viewer unavailable: " + (ex.InnerException ?? ex).Message);
                Stop();
                return false;
            }
        }

        private void TryStartRenameDialogue(Type type, object instance, MethodInfo running)
        {
            try
            {
                EnsureRenameState(type, instance);
                MethodInfo start = type.GetMethod("Start", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (start == null) return;
                ParameterInfo[] p = start.GetParameters();
                if (p.Length != 9) return;
                object output = MakeCallback(p[4].ParameterType, "DialogueOutput");
                object title = MakeCallback(p[5].ParameterType, "DialogueText");
                object restart = MakeCallback(p[8].ParameterType, "DialogueText");
                bool started = (bool)start.Invoke(instance, new object[] {
                    RenameState, api.ClientPlayfield == null ? "" : api.ClientPlayfield.Name,
                    -1, Activator.CreateInstance(p[3].ParameterType), output, title, null, null, restart
                });
                if (started && (bool)running.Invoke(instance, null))
                {
                    dialogueOwner = instance;
                    dialogueType = type;
                    api.Log("ScriptRename: dedicated viewer dialogue started");
                }
            }
            catch (Exception ex)
            {
                api.LogWarning("ScriptRename: scenario dialogue test failed: " + (ex.InnerException ?? ex).Message);
            }
        }

        // Register a minimal, action-free state in the active scenario's dialogue table.
        // Internal game types can change between builds, so failure uses the browser fallback.
        private void EnsureRenameState(Type type, object instance)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            FieldInfo field = type.GetField("States", flags);
            var states = field == null ? null : field.GetValue(instance) as System.Collections.IDictionary;
            if (states == null) throw new InvalidOperationException("Dialogue state table unavailable");
            if (states.Contains(RenameState)) return;
            Type stateType = field.FieldType.GetGenericArguments()[1];
            FieldInfo endField = type.GetField("cEndState", flags);
            string end = endField == null ? "End" : (string)endField.GetValue(instance);
            // Use the game's own parsed defaults for empty conditions and input fields.
            object donor = null;
            foreach (System.Collections.DictionaryEntry entry in states)
            {
                object candidate = entry.Value;
                if (candidate == null) continue;
                bool empty = true;
                foreach (string name in new[] { "Execute", "OptionsExecute", "OptionsIf", "NextStates", "NextIf",
                    "Variables", "VariableTypes", "VariableIdTypes", "VariableValues", "RequiredStates" })
                {
                    var list = stateType.GetField(name, flags).GetValue(candidate) as System.Collections.IList;
                    if (list != null && list.Cast<object>().Any(v => v != null && !string.IsNullOrWhiteSpace(v as string)))
                    { empty = false; break; }
                }
                if (!empty || stateType.GetField("Input", flags).GetValue(candidate) != null ||
                    !string.IsNullOrEmpty(stateType.GetField("Functions", flags).GetValue(candidate) as string) ||
                    !string.IsNullOrEmpty(stateType.GetField("Globals", flags).GetValue(candidate) as string)) continue;
                var options = stateType.GetField("Options", flags).GetValue(candidate) as System.Collections.IList;
                var targets = stateType.GetField("OptionsNextState", flags).GetValue(candidate) as System.Collections.IList;
                if (options == null || targets == null || options.Count != 1 || targets.Count != 1) continue;
                object target = targets[0];
                string destination = target == null ? null : target.GetType().GetField("StateName", flags).GetValue(target) as string;
                if (!string.Equals(destination, end, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(destination, "End", StringComparison.OrdinalIgnoreCase)) continue;
                donor = candidate;
                break;
            }
            if (donor == null) throw new InvalidOperationException("No simple dialogue state available");
            object state = typeof(object).GetMethod("MemberwiseClone", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(donor, null);
            foreach (FieldInfo f in stateType.GetFields(flags))
            {
                var original = f.GetValue(donor) as System.Collections.IList;
                if (original == null) continue;
                var copy = (System.Collections.IList)Activator.CreateInstance(f.FieldType);
                foreach (object item in original) copy.Add(item);
                f.SetValue(state, copy);
            }
            stateType.GetField("Name", flags).SetValue(state, RenameState);
            stateType.GetField("OutputText", flags).SetValue(state, "Mass Rename");
            stateType.GetField("NPCName", flags).SetValue(state, "Mass Rename");
            var clonedOptions = (System.Collections.IList)stateType.GetField("Options", flags).GetValue(state);
            clonedOptions[0] = "Close";
            states.Add(RenameState, state);
            registeredStates = states;
        }

        private static object MakeCallback(Type delegateType, string method)
        {
            return Delegate.CreateDelegate(delegateType, typeof(WebRename).GetMethod(method,
                BindingFlags.NonPublic | BindingFlags.Static));
        }

        private static void DialogueOutput(string a, string b, List<string> options, bool flag) { }
        private static void DialogueText(string text) { }

        internal void CloseDialogue()
        {
            if (dialogueOwner == null || dialogueType == null) return;
            try
            {
                MethodInfo close = dialogueType.GetMethod("API_CloseHtmlWindow");
                if (close != null) close.Invoke(dialogueOwner, null);
                MethodInfo end = dialogueType.GetMethod("endDialogue", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (end != null) end.Invoke(dialogueOwner, new object[] { false });
            }
            catch (Exception ex) { api.LogWarning("ScriptRename: close dialogue: " + (ex.InnerException ?? ex).Message); }
            finally { dialogueOwner = null; dialogueType = null; }
        }

        private static string Json(string value)
        {
            var b = new StringBuilder("\"");
            foreach (char c in value ?? "") b.Append("\\u").Append(((int)c).ToString("x4"));
            return b.Append('"').ToString();
        }

        private void Refresh()
        {
            allowed.Clear();
            var displayNames = new Dictionary<int, string>();
            Type blockValueType = Type.GetType("Assembly-CSharp.DirectoryQueue, Assembly-CSharp", false);
            ConstructorInfo blockValueConstructor = blockValueType == null ? null : blockValueType.GetConstructor(
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(uint) }, null);
            var mapping = api.Application.GetBlockAndItemMapping();
            var blockNames = (mapping ?? new Dictionary<string, int>()).GroupBy(k => k.Value)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(k => localLabels.ContainsKey(k.Key))
                    .ThenBy(k => k.Key.Length).First().Key);
            var b = new StringBuilder("[");
            IPlayfield pf = api.ClientPlayfield;
            IPlayer player = api.Application.LocalPlayer;
            if (pf != null && pf.Entities != null)
            {
                var entities = pf.Entities.Values.Where(e => ScriptRenameMod.IsPlayerStructure(e, player))
                    .OrderBy(e => Distance(e, player)).ToList();
                bool firstEntity = true;
                foreach (IEntity e in entities)
                {
                    var groups = ScriptRenameMod.ReadDeviceGroups(e.Structure);
                    if (!firstEntity) b.Append(',');
                    firstEntity = false;
                    b.Append("{\"id\":").Append(e.Id).Append(",\"name\":").Append(Json(e.Name))
                        .Append(",\"distance\":").Append((int)Math.Sqrt(Distance(e, player))).Append(",\"groups\":[");
                    bool firstGroup = true;
                    foreach (var group in groups.OrderBy(g => g.Key))
                    {
                        if (!firstGroup) b.Append(',');
                        firstGroup = false;
                        b.Append("{\"name\":").Append(Json(group.Key)).Append(",\"devices\":[");
                        bool firstDevice = true;
                        foreach (VectorInt3 pos in group.Value)
                        {
                            IBlock block = e.Structure.GetBlock(pos);
                            if (block == null) continue;
                            int blockType, shape, rotation;
                            bool active;
                            block.Get(out blockType, out shape, out rotation, out active);
                            string defaultName;
                            if (!displayNames.TryGetValue(blockType, out defaultName))
                            {
                                defaultName = null;
                                string internalName;
                                if (blockNames.TryGetValue(blockType, out internalName))
                                    localLabels.TryGetValue(internalName, out defaultName);
                                try
                                {
                                    if (string.IsNullOrWhiteSpace(defaultName) && blockValueConstructor != null && api.PDA != null && blockType > 0)
                                        defaultName = api.PDA.GetBlockName(blockValueConstructor.Invoke(new object[] { (uint)blockType }));
                                }
                                catch (Exception) { }
                                if (string.IsNullOrWhiteSpace(defaultName))
                                {
                                    if (!blockNames.TryGetValue(blockType, out defaultName)) defaultName = "Block " + blockType;
                                    else defaultName = Regex.Replace(defaultName, "([a-z0-9])([A-Z])", "$1 $2");
                                }
                                displayNames[blockType] = defaultName;
                            }
                            string key = e.Id + "|" + pos.x + "|" + pos.y + "|" + pos.z;
                            if (!allowed.ContainsKey(key)) allowed[key] = new HashSet<string>();
                            allowed[key].Add(group.Key);
                            if (!firstDevice) b.Append(',');
                            firstDevice = false;
                            b.Append("{\"x\":").Append(pos.x).Append(",\"y\":").Append(pos.y).Append(",\"z\":").Append(pos.z)
                                .Append(",\"name\":").Append(Json(block.CustomName))
                                .Append(",\"defaultName\":").Append(Json(defaultName)).Append('}');
                        }
                        b.Append("]}");
                    }
                    b.Append("]}");
                }
            }
            data = b.Append(']').ToString();
        }

        private static float Distance(IEntity e, IPlayer p)
        {
            if (p == null) return 0;
            var a = e.Position; var b = p.Position;
            float x = a.x - b.x, y = a.y - b.y, z = a.z - b.z;
            return x*x + y*y + z*z;
        }

        private void Start()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("ScriptRename.MassRename.html"))
            using (var reader = new StreamReader(stream)) html = reader.ReadToEnd();
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            url = "http://127.0.0.1:" + port + "/";
            listener = new HttpListener();
            listener.Prefixes.Add(url);
            listener.Start();
            worker = new Thread(Serve) { IsBackground = true };
            worker.Start();
        }

        private void Serve()
        {
            HttpListener current = listener;
            while (current != null && current.IsListening)
            {
                try
                {
                    HttpListenerContext context = current.GetContext();
                    string response;
                    if (context.Request.Url.AbsolutePath == "/data") response = data;
                    else if (context.Request.Url.AbsolutePath == "/apply" && context.Request.HttpMethod == "POST")
                    {
                        string body;
                        using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8)) body = reader.ReadToEnd();
                        var job = new Job { Text = body };
                        jobs.Enqueue(job);
                        response = job.Done.WaitOne(600000) ? job.Result : "Timed out waiting for the game; check the devices before retrying.";
                    }
                    else response = html;
                    byte[] bytes = Encoding.UTF8.GetBytes(response ?? "");
                    context.Response.ContentType = context.Request.Url.AbsolutePath == "/" ? "text/html; charset=utf-8" : "text/plain; charset=utf-8";
                    context.Response.ContentLength64 = bytes.Length;
                    context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                    context.Response.Close();
                }
                catch (Exception) { if (!current.IsListening) return; }
            }
        }

        internal void Update()
        {
            multiplayer.Update();
            Job job;
            while (jobs.TryDequeue(out job))
            {
                var results = new List<string>();
                var remote = new List<string>();
                try
                {
                    foreach (string line in (job.Text ?? "").Split('\n'))
                    {
                        string command = line.TrimEnd('\r');
                        string[] parts = command.Split(new[] { '|' }, 5);
                        HashSet<string> groups;
                        if (parts.Length != 5 || !allowed.TryGetValue(string.Join("|", parts.Take(4).ToArray()), out groups))
                        { results.Add("FAIL: target is not in the displayed list"); continue; }
                        int id, x, y, z;
                        if (!int.TryParse(parts[0], out id) || !int.TryParse(parts[1], out x) ||
                            !int.TryParse(parts[2], out y) || !int.TryParse(parts[3], out z)) continue;
                        IEntity e;
                        if (api.ClientPlayfield == null || !api.ClientPlayfield.Entities.TryGetValue(id, out e) ||
                            !ScriptRenameMod.IsPlayerStructure(e, api.Application.LocalPlayer))
                        { results.Add("FAIL: structure unloaded"); continue; }
                        var fresh = ScriptRenameMod.ReadDeviceGroups(e.Structure);
                        if (!fresh.Any(g => groups.Contains(g.Key) && g.Value.Contains(new VectorInt3(x, y, z))))
                        { results.Add("FAIL: group membership changed"); continue; }
                        if (multiplayer.Enabled) remote.Add(command);
                        else results.Add(execute(command));
                    }
                }
                catch (Exception ex) { results.Add("FAIL: " + ex.Message); }
                if (remote.Count > 0)
                {
                    Job pending = job;
                    multiplayer.Submit(remote, reply => {
                        results.Add(reply);
                        pending.Result = string.Join("\n", results.ToArray());
                        pending.Done.Set();
                    });
                }
                else
                {
                    job.Result = string.Join("\n", results.ToArray());
                    job.Done.Set();
                }
            }
        }

        internal void Stop()
        {
            CloseDialogue();
            var states = registeredStates as System.Collections.IDictionary;
            if (states != null && states.Contains(RenameState)) states.Remove(RenameState);
            registeredStates = null;
            if (listener != null) { try { listener.Close(); } catch (Exception) { } listener = null; }
            allowed.Clear();
        }
    }
}
