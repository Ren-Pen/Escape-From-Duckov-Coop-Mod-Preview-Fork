using System.Globalization;

namespace EscapeFromDuckovCoopMod;

// The two machines have unrelated clock origins. Differences from a local
// interval minimum cancel the constant offset. Never report one-way latency.
internal sealed class SteamHitPathWindow
{
    private int _count, _overtakeSamples, _up20, _down20, _slow, _slowOvertaken;
    private double _minUp, _minDown, _slowUp, _slowDown;
    private double _slowUpOvertake, _slowDownOvertake;
    private bool _slowValid, _slowOrderValid;

    internal void Observe(in AiHitTrace trace, double sent, double confirmed, double clientAge,
        double clientOvertake, bool slowest)
    {
        if (slowest) _slowValid = _slowOrderValid = false;
        if (!trace.IncludePath) return;
        if (trace.HostOvertakeMs >= 0 && clientOvertake >= 0)
        {
            _overtakeSamples++;
            if (trace.HostOvertakeMs >= 20) _up20++;
            if (clientOvertake >= 20) _down20++;
            if (confirmed - sent >= 250)
            {
                _slow++;
                if (trace.HostOvertakeMs >= 20 || clientOvertake >= 20) _slowOvertaken++;
            }
            if (slowest)
            {
                _slowOrderValid = true;
                _slowUpOvertake = trace.HostOvertakeMs;
                _slowDownOvertake = clientOvertake;
            }
        }
        if (trace.HostAgeMs < 0 || trace.HostApplyMs < 0 || clientAge < 0 ||
            trace.HostElapsedMs < trace.HostAgeMs + trace.HostApplyMs) return;

        var up = trace.HostElapsedMs - trace.HostApplyMs - trace.HostAgeMs - sent;
        var down = confirmed - clientAge - trace.HostElapsedMs;
        _minUp = _count == 0 ? up : Math.Min(_minUp, up);
        _minDown = _count == 0 ? down : Math.Min(_minDown, down);
        _count++;
        if (!slowest) return;
        _slowValid = true;
        _slowUp = up;
        _slowDown = down;
    }

    internal string Summary(bool reset)
    {
        var text = string.Empty;
        if (_overtakeSamples > 0)
            text += $" orderSamples={_overtakeSamples} upOvertakeGe20={_up20} downOvertakeGe20={_down20} slowOvertaken={_slowOvertaken}/{_slow}";
        if (_slowOrderValid)
            text += $" slowUpOvertakeMs={Ms(_slowUpOvertake)} slowDownOvertakeMs={Ms(_slowDownOvertake)}";
        if (_count > 0) text += $" pathSamples={_count}";
        if (_count >= 2 && _slowValid)
            text += $" slowUpExtraMs={Ms(_slowUp - _minUp)} slowDownExtraMs={Ms(_slowDown - _minDown)}";
        if (reset)
        {
            _count = _overtakeSamples = _up20 = _down20 = _slow = _slowOvertaken = 0;
            _slowValid = _slowOrderValid = false;
        }
        return text;
    }

    private static string Ms(double value) => value.ToString("F2", CultureInfo.InvariantCulture);
}
