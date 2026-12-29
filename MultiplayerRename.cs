using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Eleon.Modding;

namespace ScriptRename
{
    internal sealed class MultiplayerRename
    {
        private readonly IModApi api;
        private readonly Queue<Work> waiting = new Queue<Work>();
        private int openRequested;
        private sealed class Batch
        {
            internal string[] Results;
            internal int Remaining;
            internal Action<string> Complete;
        }
        private sealed class Work
        {
            internal int Index;
            internal string Command;
            internal Batch Batch;
        }

        internal MultiplayerRename(IModApi api)
        {
            this.api = api;
            if (Enabled) api.Network.RegisterReceiverForPlayfieldPackets(Receive);
        }
        internal bool Enabled { get { return api.Application.Mode == ApplicationMode.Client; } }
        private void Receive(string sender, string playfield, byte[] data)
        {
            int id; string text;
            if (RenamePackets.Decode(data, out id, out text) && id == -1 && text == "open")
                Interlocked.Exchange(ref openRequested, 1);
        }
        internal bool TakeOpenRequest() { return Interlocked.Exchange(ref openRequested, 0) == 1; }
        internal void Submit(List<string> commands, Action<string> complete)
        {
            if (commands.Count == 0) { complete("No changes."); return; }
            var batch = new Batch { Results = new string[commands.Count], Remaining = commands.Count, Complete = complete };
            for (int i = 0; i < commands.Count; i++)
                waiting.Enqueue(new Work { Index = i, Command = commands[i], Batch = batch });
        }
        private void Finish(Work work, string result)
        {
            work.Batch.Results[work.Index] = result;
            if (--work.Batch.Remaining == 0) work.Batch.Complete(string.Join("\n", work.Batch.Results));
        }
        private string Apply(string command)
        {
            try
            {
                string[] parts = command.Split(new[] { '|' }, 5);
                int entityId, x, y, z;
                IEntity entity;
                IPlayfield pf = api.ClientPlayfield;
                if (parts.Length != 5 || !int.TryParse(parts[0], out entityId) || !int.TryParse(parts[1], out x) ||
                    !int.TryParse(parts[2], out y) || !int.TryParse(parts[3], out z)) return "FAIL: invalid command";
                if (pf == null || pf.Entities == null || !pf.Entities.TryGetValue(entityId, out entity) ||
                    !ScriptRenameMod.IsPlayerStructure(entity, api.Application.LocalPlayer)) return "FAIL: structure unavailable or not owned";
                IBlock block = entity.Structure.GetBlock(x, y, z);
                if (block == null) return "FAIL: device unavailable";
                return NativeDeviceNames.Submit(block, parts[4]);
            }
            catch (Exception ex) { return "FAIL: " + (ex.InnerException ?? ex).Message; }
        }
        internal void Update()
        {
            if (!Enabled) return;
            // Limit native control-panel updates per frame during large batches.
            for (int i = 0; i < 4 && waiting.Count > 0; i++)
            {
                Work work = waiting.Dequeue();
                Finish(work, Apply(work.Command) + " — " + work.Command);
            }
        }
    }
}
