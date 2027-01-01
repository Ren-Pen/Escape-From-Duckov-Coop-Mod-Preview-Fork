namespace EscapeFromDuckovCoopMod;

public sealed partial class AISyncService
{
    // Pace reliable chunks by their serialized size and leave room for gameplay.
    private float SnapshotBytesPerSecond => Service.playerStatuses.Count > 1 ? 24 * 1024f : 48 * 1024f;
    private readonly Dictionary<NetPeer, float> _nextChunkSend = new();
    // Reset is only present in the first wire chunk. Keep the originating
    // pass on every queued chunk so recovery can preempt a partial poll.
    private enum SnapshotPass { Broadcast, Incremental, Vehicles, Full }
    private readonly Dictionary<NetPeer, Queue<(int[] Ids, bool Reset, SnapshotPass Pass, bool First)>> _serverSnapshotChunks = new();

    // A snapshot is always self-contained. Suppress repeats only for a limited
    // time: an observer may have discarded an out-of-range or stale entry.
    private sealed class SnapshotHistory
    {
        internal readonly Dictionary<int, (int Signature, float Sent)> Entries = new();
        internal bool HasBaseline;
    }
    private readonly Dictionary<NetPeer, SnapshotHistory> _snapshotHistory = new();

    private void ForgetSnapshot(NetPeer peer, int id)
    {
        if (peer != null && _snapshotHistory.TryGetValue(peer, out var history)) history.Entries.Remove(id);
    }

    private void ForgetSnapshots(int id)
    {
        foreach (var history in _snapshotHistory.Values) history.Entries.Remove(id);
    }

    private bool HasFreshSnapshot(NetPeer peer, int id, out int signature)
    {
        signature = 0;
        if (!_snapshotHistory.TryGetValue(peer, out var history) ||
            !history.Entries.TryGetValue(id, out var last) ||
            Time.unscaledTime - last.Sent >= AISyncTuningSettings.MaxSnapshotInterval) return false;
        signature = last.Signature;
        return true;
    }

    private void RememberSnapshots(NetPeer peer, List<AISnapshotEntry> entries, bool reset)
    {
        if (!_snapshotHistory.TryGetValue(peer, out var history))
            _snapshotHistory[peer] = history = new SnapshotHistory();
        if (reset)
        {
            history.Entries.Clear();
            history.HasBaseline = true;
        }
        var now = Time.unscaledTime;
        foreach (var snapshot in entries)
            history.Entries[snapshot.Id] = (ComputeSnapshotSignature(in snapshot), now);
    }

    private IEnumerable<AISyncEntry> Server_SnapshotEntries(bool vehiclesOnly = false) => CoopSyncDatabase.AI.Entries
        .Where(entry => !vehiclesOnly || entry != null && entry.IsVehicle)
        .OrderByDescending(entry => entry != null && HasNativeArea(entry.CharacterPresetKey));

    private void SendSnapshotChunk(NetPeer peer, List<int> ids, bool reset, SnapshotPass pass = SnapshotPass.Broadcast)
    {
        if (!IsServer || peer == null || ids == null || ids.Count == 0) return;
        if (!_serverSnapshotChunks.TryGetValue(peer, out var chunks))
            _serverSnapshotChunks[peer] = chunks = new();
        chunks.Enqueue((ids.ToArray(), reset, pass, chunks.Count == 0));
    }

    private void Server_FlushSnapshotChunks()
    {
        foreach (var peer in _serverSnapshotChunks.Keys.ToArray())
        {
            if (peer.ConnectionState != ConnectionState.Connected)
            {
                _serverSnapshotChunks.Remove(peer);
                _snapshotHistory.Remove(peer);
                _nextChunkSend.Remove(peer);
                continue;
            }
            // Leave capacity for interactions while a large AI snapshot is still being delivered.
            var queued = Service.netManager.GetReliableQueueLength(peer);
            if (queued >= ReliableBacklog) continue;
            var chunks = _serverSnapshotChunks[peer];
            if (chunks.Count == 0)
            {
                if (queued <= 0) _serverSnapshotChunks.Remove(peer);
                continue;
            }
            if (_nextChunkSend.TryGetValue(peer, out var due) && Time.unscaledTime < due) continue;
            var chunk = chunks.Dequeue();
            var entries = new List<AISnapshotEntry>(chunk.Ids.Length);
            foreach (var id in chunk.Ids)
            {
                if (!CoopSyncDatabase.AI.TryGet(id, out var entry) || entry == null) continue;
                var snapshot = BuildSnapshotEntry(entry);
                if (chunk.Pass == SnapshotPass.Incremental && !snapshot.IsVehicle && HasFreshSnapshot(peer, id, out var previous) &&
                    previous == ComputeSnapshotSignature(in snapshot)) continue;
                entries.Add(snapshot);
            }
            // Answer the first chunk even if every entry is unchanged, so
            // the client won't mistake a quiet map for a lost response.
            if (entries.Count == 0 && !chunk.First) continue;
            // Health, buffs and pose may have changed while this peer was congested.
            Server_SendSnapshotChunk(peer, entries, chunk.Reset);
        }
    }
}
