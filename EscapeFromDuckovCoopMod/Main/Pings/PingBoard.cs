namespace EscapeFromDuckovCoopMod;

internal sealed class PingMark
{
    internal SquadPingRpc Message;
    internal float Created;
    internal string Name, Label;
    internal readonly HashSet<string> Replies = new();
    internal readonly HashSet<string> DeclinedBy = new();
    internal PingReply LastReply;
    internal string ReplyName, LastResponder;
    internal float ReplyTime;

    internal bool Reply(string responder, string name, bool decline, float now)
    {
        if (responder == Message.Owner || string.IsNullOrEmpty(responder)) return false;
        if (!(decline ? DeclinedBy : Replies).Add(responder)) return false;
        (decline ? Replies : DeclinedBy).Remove(responder);
        LastReply = decline ? PingReply.Declined : PingReply.Received;
        LastResponder = responder;
        ReplyName = name;
        ReplyTime = now;
        return true;
    }
}

internal readonly struct PingView
{
    internal readonly PingMark Mark;
    internal readonly Vector3 Position;
    internal readonly PingKind Kind;
    internal readonly string Name, Label, ReplyName;
    internal readonly int ItemTypeId, Count, Acks, Declines;
    internal readonly byte ItemLevel;
    internal readonly bool Mine, Acknowledged, Declined;
    internal readonly float Age, Remaining, ReplyAge;
    internal readonly PingReply LastReply;

    internal PingView(PingMark mark, string self, float now, float duration, int count)
    {
        Mark = mark;
        Position = mark.Message.Position;
        Kind = mark.Message.Kind;
        Name = mark.Name;
        Label = mark.Label;
        ItemTypeId = mark.Message.ItemTypeId;
        ItemLevel = mark.Message.ItemLevel;
        Count = count;
        Acks = mark.Replies.Count;
        Declines = mark.DeclinedBy.Count;
        Mine = mark.Message.Owner == self;
        Acknowledged = mark.Replies.Contains(self);
        Declined = mark.DeclinedBy.Contains(self);
        ReplyName = mark.ReplyName;
        LastReply = mark.LastReply;
        ReplyAge = now - mark.ReplyTime;
        Age = now - mark.Created;
        Remaining = duration - Age;
    }
}

// The host retains both slots for the longest selectable lifetime. Hiding
// pings or choosing a shorter lifetime is strictly a local preference.
internal sealed class PingBoard
{
    private readonly List<PingMark> _marks = new();
    internal IReadOnlyList<PingMark> Marks => _marks;

    internal void Clear() => _marks.Clear();

    internal void Forget(string owner)
    {
        for (var i = _marks.Count - 1; i >= 0; --i)
        {
            var mark = _marks[i];
            if (mark.Message.Owner == owner) _marks.RemoveAt(i);
            else
            {
                mark.Replies.Remove(owner);
                mark.DeclinedBy.Remove(owner);
                if (mark.LastResponder == owner) mark.LastReply = PingReply.None;
            }
        }
    }

    internal void Expire(float now)
    {
        for (var i = _marks.Count - 1; i >= 0; --i)
            if (now - _marks[i].Created >= CoopGeneralSettings.MaxPingSeconds) _marks.RemoveAt(i);
    }

    internal bool Apply(SquadPingRpc message, float now, string responderName = null)
    {
        Expire(now);
        for (var i = _marks.Count - 1; i >= 0; --i)
        {
            var mark = _marks[i];
            var old = mark.Message;
            if (old.Owner != message.Owner || old.Id != message.Id || old.Scene != message.Scene) continue;
            if (message.IsReply)
                return mark.Reply(message.Responder, responderName, message.Action == PingAction.Decline, now);
            if (message.Action == PingAction.Cancel)
            {
                _marks.RemoveAt(i);
                return true;
            }
            // The second tap upgrades the first point in place. Older
            // cancellation/acknowledgement events never target its successor.
            if (old.Urgent || message.Kind != PingKind.Danger) return false;
            _marks.RemoveAt(i);
            break;
        }
        if (message.Action != PingAction.Place) return false;
        for (var i = _marks.Count - 1; i >= 0; --i)
        {
            var old = _marks[i].Message;
            if (old.Owner == message.Owner && old.Urgent == message.Urgent) _marks.RemoveAt(i);
        }
        _marks.Add(new PingMark { Message = message, Created = now });
        return true;
    }

    internal void Collect(List<PingView> views, string scene, string self, float now,
        float normalSeconds, float dangerSeconds)
    {
        views.Clear();
        for (var i = _marks.Count - 1; i >= 0; --i)
        {
            var mark = _marks[i];
            var p = mark.Message;
            var lifetime = p.Urgent ? dangerSeconds : normalSeconds;
            if (p.Scene != scene || now - mark.Created >= lifetime) continue;
            // Merge only like targets, so a weapon near an exit never
            // obscures it. Keep separate records for cancellation and expiry.
            int j = 0;
            for (; j < views.Count; j++)
            {
                var v = views[j];
                if (p.Kind != v.Kind || p.ItemTypeId != v.ItemTypeId || p.ItemLevel != v.ItemLevel ||
                    p.LandmarkKey != v.Mark.Message.LandmarkKey ||
                    (p.Position - v.Position).sqrMagnitude > 1.5f * 1.5f) continue;
                views[j] = new PingView(p.Owner == self ? mark : v.Mark, self, now, lifetime, v.Count + 1);
                break;
            }
            if (j == views.Count) views.Add(new PingView(mark, self, now, lifetime, 1));
        }
        if (views.Count > 1) views.Sort(ComparePriority);
    }

    private static int ComparePriority(PingView a, PingView b)
    {
        static int Rank(PingView v) => (v.Mine ? 4 : 0) + (v.Mark.Message.Urgent ? 2 : v.Kind == PingKind.Rescue ? 1 : 0);
        var rank = Rank(b).CompareTo(Rank(a));
        return rank != 0 ? rank : a.Age.CompareTo(b.Age);
    }
}
