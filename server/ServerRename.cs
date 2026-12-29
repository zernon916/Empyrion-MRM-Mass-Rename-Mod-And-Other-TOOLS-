using System;
using System.Collections.Concurrent;
using System.IO;
using System.Reflection;
using System.Text;
using Eleon.Modding;
using ScriptRename;

public sealed class ServerRenameMod : IMod
{
    private sealed class Request
    {
        internal int Player, Id;
        internal string Command;
    }
    private readonly ConcurrentQueue<Request> requests = new ConcurrentQueue<Request>();
    private readonly ConcurrentQueue<int> chatRequests = new ConcurrentQueue<int>();
    private readonly ConcurrentQueue<int> openRequests = new ConcurrentQueue<int>();
    private bool dedicated;
    private IModApi api;
    private IPlayfield playfield;
    private string queuePath, resultPath;
    private DateTime nextCheck;

    public void Init(IModApi modApi)
    {
        api = modApi;
        dedicated = api.Application.Mode == ApplicationMode.DedicatedServer;
        api.Application.Update += Update;
        if (dedicated)
        {
            api.Application.ChatMessageSent += ChatCommand;
            api.Network.RegisterReceiverForClientPackets(Receive);
            api.Log("ScriptRename: dedicated chat relay loaded");
            return;
        }
        string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        queuePath = Path.Combine(dir, "rename_commands.txt");
        resultPath = Path.Combine(dir, "rename_result.txt");
        api.Application.OnPlayfieldLoaded += Loaded;
        api.Application.OnPlayfieldUnloading += Unloading;
        api.Network.RegisterReceiverForDediPackets(ReceiveDedi);
        api.Network.RegisterReceiverForClientPackets(Receive);
        api.Log("ScriptRename: playfield server loaded");
    }

    public void Shutdown()
    {
        if (api == null) return;
        if (dedicated) api.Application.ChatMessageSent -= ChatCommand;
        api.Application.OnPlayfieldLoaded -= Loaded;
        api.Application.OnPlayfieldUnloading -= Unloading;
        api.Application.Update -= Update;
        playfield = null;
    }

    private void Loaded(IPlayfield pf) { playfield = pf; }
    private void Unloading(IPlayfield pf) { if (ReferenceEquals(playfield, pf)) playfield = null; }

    private void Receive(string sender, int playerId, byte[] data)
    {
        int id; string command;
        if (RenamePackets.Decode(data, out id, out command))
            requests.Enqueue(new Request { Player = playerId, Id = id, Command = command });
    }

    private void ChatCommand(Eleon.MessageData message)
    {
        if (message == null || message.SenderEntityId <= 0) return;
        const string prefix = "!renameapply ";
        string text = (message.Text ?? "").Trim();
        if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            if (message.Channel != Eleon.MsgChannel.Server || message.SenderType != Eleon.SenderType.Player) return;
            int separator = text.IndexOf('|', prefix.Length);
            int id;
            if (separator > prefix.Length && int.TryParse(text.Substring(prefix.Length, separator - prefix.Length), out id) && id > 0)
            {
                api.Log("ScriptRename: received server-chat request from player " + message.SenderEntityId);
                requests.Enqueue(new Request { Player = message.SenderEntityId, Id = id, Command = text.Substring(separator + 1) });
            }
            return;
        }
        if (string.Equals(text, "!rename", StringComparison.OrdinalIgnoreCase))
            chatRequests.Enqueue(message.SenderEntityId);
    }

    private void ReceiveDedi(string sender, string field, byte[] data)
    {
        int id; string text; int playerId;
        if (!RenamePackets.Decode(data, out id, out text)) return;
        if (id == -1 && int.TryParse(text, out playerId)) { openRequests.Enqueue(playerId); return; }
        int separator = text.IndexOf('\n');
        if (id > 0 && separator > 0 && int.TryParse(text.Substring(0, separator), out playerId))
            requests.Enqueue(new Request { Player = playerId, Id = id, Command = text.Substring(separator + 1) });
    }

    private void Update()
    {
        int playerId;
        if (dedicated)
        {
            Request relay;
            while (requests.TryDequeue(out relay))
            {
                var player = api.Application.GetPlayerDataFor(relay.Player);
                if (!player.HasValue || !player.Value.IsOnline || string.IsNullOrEmpty(player.Value.PlayfieldName))
                {
                    api.LogWarning("ScriptRename: player unavailable for rename relay " + relay.Player);
                    continue;
                }
                if (!api.Network.SendToPlayfieldServer("ScriptRename", player.Value.PlayfieldName,
                    RenamePackets.Encode(relay.Id, relay.Player + "\n" + relay.Command)))
                    api.LogWarning("ScriptRename: playfield relay failed for player " + relay.Player);
            }
            while (chatRequests.TryDequeue(out playerId))
            {
                var player = api.Application.GetPlayerDataFor(playerId);
                if (!player.HasValue || !player.Value.IsOnline || string.IsNullOrEmpty(player.Value.PlayfieldName)) continue;
                api.Network.SendToPlayfieldServer("ScriptRename", player.Value.PlayfieldName,
                    RenamePackets.Encode(-1, playerId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
            return;
        }
        while (openRequests.TryDequeue(out playerId))
        {
            IPlayer player;
            if (playfield != null && playfield.Players != null && playfield.Players.TryGetValue(playerId, out player) && player != null)
                api.Network.SendToPlayer("ScriptRename", playerId, RenamePackets.Encode(-1, "open"));
        }
        Request request;
        int count = 0;
        while (count++ < 32 && requests.TryDequeue(out request))
        {
            string result = Apply(request.Command, request.Player);
            api.Log("ScriptRename: player " + request.Player + " " + result);
        }
        if (DateTime.UtcNow < nextCheck) return;
        nextCheck = DateTime.UtcNow.AddSeconds(1);
        PollFile();
    }

    private static bool IsPlayerStructure(IEntity entity, IPlayer player)
    {
        if (entity == null || player == null || entity.Structure == null || entity.IsProxy || entity.IsPoi) return false;
        if (entity.Type != EntityType.BA && entity.Type != EntityType.CV &&
            entity.Type != EntityType.SV && entity.Type != EntityType.HV) return false;
        FactionData owner = entity.Faction;
        if (owner.Group == FactionGroup.Player) return owner.Id == player.Id;
        if (owner.Group != FactionGroup.Faction || player.FactionData.Group != FactionGroup.Faction ||
            owner.Id != player.FactionData.Id) return false;
        return player.FactionRole == FactionRole.Founder || player.FactionRole == FactionRole.Admin ||
            player.FactionRole == FactionRole.Member;
    }

    private string Apply(string command, int? playerId)
    {
        try
        {
            string[] parts = (command ?? "").Split(new[] { '|' }, 5);
            int id, x, y, z;
            if (parts.Length != 5 || !int.TryParse(parts[0], out id) || !int.TryParse(parts[1], out x) ||
                !int.TryParse(parts[2], out y) || !int.TryParse(parts[3], out z)) return "FAIL: invalid command";
            IEntity entity;
            if (playfield == null || playfield.Entities == null ||
                !playfield.Entities.TryGetValue(id, out entity) || entity == null || entity.Structure == null)
                return "FAIL: structure is not loaded";
            if (playerId.HasValue)
            {
                IPlayer player;
                if (playfield.Players == null || !playfield.Players.TryGetValue(playerId.Value, out player) ||
                    !IsPlayerStructure(entity, player)) return "FAIL: structure is not owned by this player or faction";
            }
            IBlock block = entity.Structure.GetBlock(x, y, z);
            if (block == null) return "FAIL: block not found";
            int type, shape, rotation; bool active;
            block.Get(out type, out shape, out rotation, out active);
            if (type == 0) return "FAIL: position is air";
            string result = Rename.RenameBlock(null, block, parts[4]);
            return result.StartsWith("OK", StringComparison.Ordinal) ? "OK " + command + " | " + result : result;
        }
        catch (Exception ex) { return "FAIL: " + (ex.InnerException ?? ex).Message; }
    }

    private void PollFile()
    {
        try
        {
            if (!File.Exists(queuePath)) return;
            string processing = queuePath + ".processing";
            if (File.Exists(processing)) return;
            try { File.Move(queuePath, processing); } catch (IOException) { return; }
            string[] lines = File.ReadAllLines(processing, Encoding.UTF8);
            var results = new StringBuilder("# " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine);
            foreach (string raw in lines)
            {
                string line = (raw ?? "").Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string result = Apply(line, null);
                results.AppendLine(result);
                api.Log("ScriptRename: " + result);
            }
            File.WriteAllText(resultPath, results.ToString(), Encoding.UTF8);
            File.Delete(processing);
        }
        catch (Exception ex) { api.LogError("ScriptRename file queue: " + ex.Message); }
    }
}
