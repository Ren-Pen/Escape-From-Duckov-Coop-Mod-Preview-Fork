using System;
using System.Globalization;
using System.Text;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace EscapeFromDuckovCoopMod;

// One window per peer, updated by the transport on the Unity thread.
// Count each initial send attempt once, independent of native retries.
internal sealed class SteamTrafficWindow
{
    private struct Counters
    {
        internal int Tx, Rx, MaxTx, MaxRx;
        internal long TxBytes, RxBytes, ReliableTxBytes;
        internal double MaxAgeMs, MaxDispatchMs;
        internal double MaxPreSendMs, MaxAppWaitMs;
        internal int PreSendSamples, PreSendGe20, AppBacklogged, Retried;
        internal bool HasAge;
    }

    // Count actual codec calls, including attempts that fall back to raw bytes.
    private struct CodecTiming
    {
        internal int Count;
        private long _totalTicks, _maxTicks;

        internal void Record(long ticks)
        {
            Count++;
            _totalTicks += ticks;
            _maxTicks = Math.Max(_maxTicks, ticks);
        }

        internal void AppendTo(StringBuilder log, string name)
        {
            if (Count == 0) return;
            var msPerTick = 1000d / Stopwatch.Frequency;
            log.Append($" {name}Count={Count} {name}AvgMs={Ms(_totalTicks * msPerTick / Count)} {name}MaxMs={Ms(_maxTicks * msPerTick)}");
        }
    }

    private readonly Counters[] _ops = new Counters[byte.MaxValue + 1];
    private int _packedTx, _packedRx;
    private long _rawTx, _wireTx, _rawRx, _wireRx;

    internal void Encoded(int raw, int wire)
    {
        _packedTx++;
        _rawTx += raw;
        _wireTx += wire;
    }

    internal void Decoded(int raw, int wire)
    {
        _packedRx++;
        _rawRx += raw;
        _wireRx += wire;
    }
    private double _lastPoll = -1, _maxPollGapMs;
    private int _polls, _limitedPolls;
    private int _loadouts, _packedLoadouts, _snapshots, _packedSnapshots;
    private long _loadoutRaw, _loadoutWire, _snapshotRaw, _snapshotWire;
    private CodecTiming _loadoutPack, _loadoutUnpack, _loadoutJob;
    private int _loadoutUnpackRejected, _loadoutForced;

    // Payload sizes before Steam framing. Keep the full SHARED_HOME opcode
    // counter separate because it includes transactions, handshakes and saves.
    internal void Loadout(int rawBytes, int wireBytes)
    {
        _loadouts++;
        if (wireBytes < rawBytes) _packedLoadouts++;
        _loadoutRaw += rawBytes;
        _loadoutWire += wireBytes;
    }

    internal void LoadoutPack(long ticks) => _loadoutPack.Record(ticks);
    internal void LoadoutUnpack(long ticks) => _loadoutUnpack.Record(ticks);
    internal void LoadoutJob(long ticks, bool forced)
    {
        _loadoutJob.Record(ticks);
        if (forced) _loadoutForced++;
    }
    internal void RejectedLoadout() => _loadoutUnpackRejected++;

    internal void Snapshot(int rawBytes, int wireBytes)
    {
        _snapshots++;
        if (wireBytes < rawBytes) _packedSnapshots++;
        _snapshotRaw += rawBytes;
        _snapshotWire += wireBytes;
    }

    // Poll group is shared by all peers. Hitting a time or message limit does
    // not prove more messages were waiting. Compare with observed receive ages.
    internal void RecordPoll(double now, bool limited)
    {
        if (_lastPoll >= 0) _maxPollGapMs = Math.Max(_maxPollGapMs, (now - _lastPoll) * 1000d);
        _lastPoll = now;
        _polls++;
        if (limited) _limitedPolls++;
    }

    internal void Sent(Op op, int bytes, bool reliable)
    {
        ref var c = ref _ops[(byte)op];
        c.Tx++;
        c.TxBytes += bytes;
        c.MaxTx = Math.Max(c.MaxTx, bytes);
        if (reliable) c.ReliableTxBytes += bytes;
    }

    internal void BeforeSend(Op op, double queueMs, bool backlogged)
    {
        ref var c = ref _ops[(byte)op];
        if (backlogged) c.AppBacklogged++;
        if (queueMs < 0) return;
        c.PreSendSamples++;
        if (queueMs >= 20) c.PreSendGe20++;
        c.MaxPreSendMs = Math.Max(c.MaxPreSendMs, queueMs);
    }

    internal void Received(Op op, int bytes, double ageMs, double dispatchMs)
    {
        ref var c = ref _ops[(byte)op];
        c.Rx++;
        c.RxBytes += bytes;
        c.MaxRx = Math.Max(c.MaxRx, bytes);
        if (ageMs >= 0)
        {
            c.HasAge = true;
            c.MaxAgeMs = Math.Max(c.MaxAgeMs, ageMs);
        }
        c.MaxDispatchMs = Math.Max(c.MaxDispatchMs, dispatchMs);
    }

    internal void Retried(Op op, double waitMs)
    {
        ref var c = ref _ops[(byte)op];
        c.Retried++;
        c.MaxAppWaitMs = Math.Max(c.MaxAppWaitMs, waitMs);
    }

    internal string Summary(bool all = true)
    {
        long tx = 0, rx = 0, sent = 0, received = 0;
        int reliable = 0, maxTx = 0, maxRx = 0, oldest = -1, slowest = -1, longestWait = -1;
        for (var i = 0; i < _ops.Length; i++)
        {
            ref var c = ref _ops[i];
            tx += c.Tx;
            rx += c.Rx;
            sent += c.TxBytes;
            received += c.RxBytes;
            if (c.ReliableTxBytes > _ops[reliable].ReliableTxBytes) reliable = i;
            if (c.MaxTx > _ops[maxTx].MaxTx) maxTx = i;
            if (c.MaxRx > _ops[maxRx].MaxRx) maxRx = i;
            if (c.HasAge && (oldest < 0 || c.MaxAgeMs > _ops[oldest].MaxAgeMs)) oldest = i;
            if (c.Rx > 0 && (slowest < 0 || c.MaxDispatchMs > _ops[slowest].MaxDispatchMs)) slowest = i;
            if (c.Retried > 0 && (longestWait < 0 || c.MaxAppWaitMs > _ops[longestWait].MaxAppWaitMs)) longestWait = i;
        }

        var log = new StringBuilder(512);
        log.Append($"txAttempt={tx}/{sent}B rx={rx}/{received}B");
        log.Append($" packedTx={_packedTx}/{_rawTx}B/{_wireTx}B packedRx={_packedRx}/{_rawRx}B/{_wireRx}B");
        log.Append($" pollGapMaxMs={Ms(_maxPollGapMs)} groupLimitedPolls={_limitedPolls}/{_polls}");
        if (_loadouts > 0)
            log.Append($" loadoutsPacked={_packedLoadouts}/{_loadouts} loadoutRawB={_loadoutRaw} loadoutWireB={_loadoutWire}");
        _loadoutPack.AppendTo(log, "loadoutPack");
        _loadoutUnpack.AppendTo(log, "loadoutUnpack");
        // Includes waiting for the next game tick, separately from CPU work.
        _loadoutJob.AppendTo(log, "loadoutJob");
        if (_loadoutJob.Count > 0) log.Append($" loadoutForced={_loadoutForced}");
        if (_loadoutUnpack.Count > 0 || _loadoutUnpackRejected > 0)
            log.Append($" loadoutUnpackRejected={_loadoutUnpackRejected}");
        if (_snapshots > 0)
            log.Append($" snapshotsPacked={_packedSnapshots}/{_snapshots} snapshotRawB={_snapshotRaw} snapshotWireB={_snapshotWire}");
        if (_ops[reliable].ReliableTxBytes > 0)
            log.Append($" topReliableTx={(Op)reliable}:{_ops[reliable].ReliableTxBytes}B");
        if (tx > 0) log.Append($" maxTx={(Op)maxTx}:{_ops[maxTx].MaxTx}B");
        if (rx > 0) log.Append($" maxRx={(Op)maxRx}:{_ops[maxRx].MaxRx}B");
        if (oldest >= 0) log.Append($" maxAgeMs={(Op)oldest}:{Ms(_ops[oldest].MaxAgeMs)}");
        if (slowest >= 0) log.Append($" maxDispatchMs={(Op)slowest}:{Ms(_ops[slowest].MaxDispatchMs)}");
        if (longestWait >= 0) log.Append($" maxAppWaitMs={(Op)longestWait}:{Ms(_ops[longestWait].MaxAppWaitMs)}");

        // Retain small combat samples. Include every high-volume opcode even
        // when it consists of many small packets, and all active ops on F10.
        for (var i = 0; i < _ops.Length; i++)
        {
            var op = (Op)i;
            ref var c = ref _ops[i];
            if (c.Tx == 0 && c.Rx == 0 && c.Retried == 0) continue;
            if (!all && c.TxBytes + c.RxBytes < 16 * 1024 &&
                op is not (Op.AI_HEALTH_REPORT or Op.AI_HEALTH_BROADCAST or Op.PLAYER_DAMAGE_FORWARD or
                    Op.LOOT_STATE or Op.SHARED_HOME or Op.AI_SNAPSHOT_CHUNK or Op.AI_STATE_BATCH or
                    Op.AI_STATE_UPDATE or Op.AI_MAP_PAGE)) continue;
            log.Append($" {op}[tx={c.Tx}/{c.TxBytes}B rx={c.Rx}/{c.RxBytes}B");
            if (c.PreSendSamples > 0 || c.AppBacklogged > 0)
                log.Append($" preSendGe20={c.PreSendGe20}/{c.PreSendSamples} preSendMaxMs={(c.PreSendSamples > 0 ? Ms(c.MaxPreSendMs) : "NA")} appBacklogged={c.AppBacklogged}");
            if (c.Rx > 0)
                log.Append($" maxAgeMs={(c.HasAge ? Ms(c.MaxAgeMs) : "NA")} maxDispatchMs={Ms(c.MaxDispatchMs)}");
            if (c.Retried > 0)
                log.Append($" retryOk={c.Retried} maxAppWaitMs={Ms(c.MaxAppWaitMs)}");
            log.Append(']');
        }
        return log.ToString();
    }

    internal string SummaryAndReset()
    {
        var summary = Summary(all: false);
        Array.Clear(_ops, 0, _ops.Length);
        _maxPollGapMs = 0;
        _packedTx = _packedRx = 0;
        _rawTx = _wireTx = _rawRx = _wireRx = 0;
        _polls = _limitedPolls = 0;
        _loadouts = _packedLoadouts = _snapshots = _packedSnapshots = 0;
        _loadoutRaw = _loadoutWire = _snapshotRaw = _snapshotWire = 0;
        _loadoutPack = _loadoutUnpack = _loadoutJob = default;
        _loadoutUnpackRejected = _loadoutForced = 0;
        return summary;
    }

    private static string Ms(double value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
