namespace EscapeFromDuckovCoopMod;

// Each page can update the map independently. Only a complete response can
// remove missing actors immediately. Lost pages expire after three polls.
internal sealed class EnemyMapCache
{
    private readonly Dictionary<int, (EnemyMapEntry Entry, uint Token, float At)> _known = new();
    private readonly List<int> _expired = new();
    private uint _serial;
    private uint _token;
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
        _pages = 0;
        _seen = 0;
        return _token = _serial;
    }

    internal void Clear()
    {
        _known.Clear();
        _expired.Clear();
        _token = 0; // Never accept a previous map's response after a reset.
    }

    internal void Accept(in EnemyMapPageRpc packet, float now)
    {
        if (_token == 0 || packet.Token != _token || (_pages != 0 && _pages != packet.Pages)) return;
        var bit = 1UL << packet.Page;
        if ((_seen & bit) != 0) return;
        _seen |= bit;
        _lastPageAt = now;
        _pages = packet.Pages;
        for (var i = 0; i < packet.Entries.Count; i++)
        {
            var entry = packet.Entries[i];
            _known[entry.Id] = (entry, _token, now);
        }
        if (Complete) Prune(now, true);
    }

    internal void Expire(float now) => Prune(now, false);

    private void Prune(float now, bool complete)
    {
        _expired.Clear();
        foreach (var pair in _known)
            if (complete ? pair.Value.Token != _token : now - pair.Value.At > 3.25f)
                _expired.Add(pair.Key);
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
