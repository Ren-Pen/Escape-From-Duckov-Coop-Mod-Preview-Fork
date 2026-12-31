using System.Diagnostics;

namespace EscapeFromDuckovCoopMod;

// Per connection. Prefer echoed report IDs. When an older host does not
// echo an ID, estimate only unambiguous matches at NetPack.PutV3cm precision.
internal sealed class SteamHitTimings
{
    private const double ExpiryMs = 2000;
    private struct Pending
    {
        internal (int Ai, int Weapon, int X, int Y, int Z) Key;
        internal uint Id;
        internal double At, QueueMs;
        internal bool Active, Ambiguous;
    }

    private readonly Pending[] _pending = new Pending[256];
    private readonly SteamHitPathWindow _path = new();
    private readonly double[] _durations = new double[512];
    private uint _serial;
    private int _confirmed, _matched, _processed;
    private int _echoes, _paired, _over250;
    private double _totalMs, _maxMs, _maxClientQueueMs, _maxClientAgeMs;
    private AiHitTrace _slowest;
    private double _turnaroundTotal, _turnaroundMax, _hostTotal, _hostMax;

    internal static double NowMs => Stopwatch.GetTimestamp() * 1000d / Stopwatch.Frequency;

    private static (int, int, int, int, int) Key(int ai, in DamageForwardPayload damage)
    {
        var p = damage.HitPoint;
        return (ai, damage.WeaponItemId, (int)Math.Round(p.x * 100f),
            (int)Math.Round(p.y * 100f), (int)Math.Round(p.z * 100f));
    }

    internal uint Report(int ai, in DamageForwardPayload damage, double nowMs, double queueMs = -1)
    {
        var key = Key(ai, in damage);
        _serial = unchecked(_serial + 1);
        if (_serial == 0) _serial = 1;
        _pending[_serial % _pending.Length] = new Pending
        {
            Id = _serial, Active = true, Key = key, At = nowMs, QueueMs = queueMs
        };
        return _serial;
    }

    internal void Confirm(int ai, in DamageForwardPayload damage, double nowMs,
        AiHitTrace trace = default, double clientAgeMs = -1, double clientOvertakeMs = -1)
    {
        if (trace.Id != 0)
        {
            _echoes++;
            ref var sent = ref _pending[trace.Id % _pending.Length];
            if (!sent.Active || sent.Id != trace.Id || sent.Key.Ai != ai || nowMs < sent.At) return;
            sent.Active = false;
            var elapsed = nowMs - sent.At;
            if (_paired < _durations.Length) _durations[_paired] = elapsed;
            _paired++;
            _totalMs += elapsed;
            if (elapsed >= 250) _over250++;
            var slowest = _paired == 1 || elapsed > _maxMs;
            _path.Observe(in trace, sent.At, nowMs, clientAgeMs, clientOvertakeMs, slowest);
            if (slowest)
            {
                _maxMs = elapsed;
                _slowest = trace;
                _maxClientQueueMs = sent.QueueMs;
                _maxClientAgeMs = clientAgeMs;
            }
            return;
        }
        _confirmed++;
        var key = Key(ai, in damage);
        // Only legacy replies require a scan. Never pair repeated pellets at the same location.
        var candidate = -1;
        for (var i = 0; i < _pending.Length; i++)
        {
            ref var p = ref _pending[i];
            if (!p.Active || p.Key != key || nowMs < p.At || nowMs - p.At > ExpiryMs) continue;
            if (candidate >= 0) p.Ambiguous = _pending[candidate].Ambiguous = true;
            candidate = i;
        }
        if (candidate < 0 || _pending[candidate].Ambiguous) return;
        _pending[candidate].Active = false;
        var ms = nowMs - _pending[candidate].At;
        _matched++;
        _turnaroundTotal += ms;
        _turnaroundMax = Math.Max(_turnaroundMax, ms);
    }

    internal void HostProcessed(double ms)
    {
        _processed++;
        _hostTotal += ms;
        _hostMax = Math.Max(_hostMax, ms);
    }

    internal string Summary(bool reset)
    {
        var s = _confirmed > 0 ? $" hitApproxMatches={_matched}/{_confirmed}" : string.Empty;
        if (_echoes > 0) s += $" hitIdMatches={_paired}/{_echoes}";
        if (_paired > 0)
        {
            s += FormattableString.Invariant($" hitAvgMs={_totalMs / _paired:F2} hitMaxMs={_maxMs:F2} hitGe250={_over250}");
            // All five fields belong to the same slowest confirmation. Queue
            // values are estimates at send time, not additive elapsed times.
            s += FormattableString.Invariant($" slowHit[id={_slowest.Id} clientQueueMs={_maxClientQueueMs:F2} hostAgeMs={_slowest.HostAgeMs:F2} hostApplyMs={_slowest.HostApplyMs:F2} hostQueueMs={_slowest.HostQueueMs:F2} clientAgeMs={_maxClientAgeMs:F2}]");
            if (_paired <= _durations.Length)
            {
                Array.Sort(_durations, 0, _paired);
                s += FormattableString.Invariant($" hitP50Ms={_durations[(_paired - 1) / 2]:F2} hitP95Ms={_durations[(_paired * 95 - 1) / 100]:F2}");
            }
            s += _path.Summary(reset);
        }
        if (_matched > 0)
            s += FormattableString.Invariant($" hitApproxAvgMs={_turnaroundTotal / _matched:F2} hitApproxMaxMs={_turnaroundMax:F2}");
        if (_processed > 0)
            s += FormattableString.Invariant($" hostApplied={_processed} hostApplyAvgMs={_hostTotal / _processed:F2} hostApplyMaxMs={_hostMax:F2}");
        if (reset)
        {
            // Outstanding reports may still receive a confirmation in the next interval.
            _confirmed = _matched = _processed = 0;
            _echoes = _paired = _over250 = 0;
            _totalMs = _maxMs = 0;
            _slowest = default;
            _turnaroundTotal = _turnaroundMax = _hostTotal = _hostMax = 0;
        }
        return s;
    }
}
