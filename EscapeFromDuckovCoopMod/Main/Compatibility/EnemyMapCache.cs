namespace EscapeFromDuckovCoopMod;

// Each page can update the map independently. Only a complete response can
// remove missing actors immediately. Lost pages expire after three polls.
internal sealed class EnemyMapCache
{
    private const float NormalLifetime = 3.25f;
    private const float MaxLifetime = 12f;
    private readonly Dictionary<int, (EnemyMapEntry Entry, uint Token, float At)> _known = new();
    private readonly List<int> _expired = new();
    private uint _serial;
    private uint _token;
    private uint _previousToken, _slowCompleteToken;
    private float _firstPageAt, _slowCompletedAt;
    private byte _pages;
    private ulong _seen;
    private float _lastPageAt;
    private bool Complete => _pages != 0 && _seen == (ulong.MaxValue >> (64 - _pages));

    // A busy host can take more than one poll to send the map. Keep the
    // current token while making progress, but don't stall on a lost page.
    internal bool Receiving(float now) => _token != 0 && _pages != 0 && !Complete && now - _lastPageAt < .5f;

    internal uint Begin()
    {
        if (++_serial == 0) ++_serial;
        _previousToken = _token;
        _pages = 0;
        _seen = 0;
        return _token = _serial;
    }

    internal void Clear()
    {
        _known.Clear();
        _expired.Clear();
        _token = _previousToken = _slowCompleteToken = 0; // Keep the serial across maps.
        _pages = 0;
        _seen = 0;
    }

    internal void Accept(in EnemyMapPageRpc packet, float now)
    {
        if (_token == 0 || packet.Token != _token || (_pages != 0 && _pages != packet.Pages)) return;
        var bit = 1UL << packet.Page;
        if ((_seen & bit) != 0) return;
        if (_seen == 0) _firstPageAt = now;
        _seen |= bit;
        _lastPageAt = now;
        _pages = packet.Pages;
        for (var i = 0; i < packet.Entries.Count; i++)
        {
            var entry = packet.Entries[i];
            _known[entry.Id] = (entry, _token, now);
        }
        if (!Complete) return;
        // Once a reply spans multiple one-second polls, give its early pages
        // time to survive until the next reply starts, even if a poll is lost.
        if (now - _firstPageAt >= 1f)
        {
            _slowCompleteToken = _token;
            _slowCompletedAt = now;
        }
        Prune(now, true);
    }

    internal void Expire(float now) => Prune(now, false);

    private void Prune(float now, bool complete)
    {
        _expired.Clear();
        var streaming = Receiving(now) && _lastPageAt - _firstPageAt >= 1f;
        foreach (var pair in _known)
        {
            var token = pair.Value.Token;
            if (complete)
            {
                if (token != _token) _expired.Add(pair.Key);
                continue;
            }
            var age = now - pair.Value.At;
            if (age <= NormalLifetime) continue;
            // A busy host rotates pages between peers. Keep the previous view
            // while its replacement arrives, but never extend an entry forever.
            if (age <= MaxLifetime)
            {
                if (streaming && (token == _token || token == _previousToken)) continue;
                if (token == _slowCompleteToken && now - _slowCompletedAt <= NormalLifetime) continue;
            }
            _expired.Add(pair.Key);
        }
        foreach (var id in _expired) _known.Remove(id);
    }

    internal bool TryGet(int id, out EnemyMapEntry entry)
    {
        var found = _known.TryGetValue(id, out var value);
        entry = value.Entry;
        return found;
    }

    internal void CopyTo(List<EnemyMapEntry> entries, HashSet<int> local)
    {
        foreach (var pair in _known)
            if (!local.Contains(pair.Key)) entries.Add(pair.Value.Entry);
    }
}
