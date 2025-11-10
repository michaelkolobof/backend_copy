namespace RtcServer.Services;

public sealed class Outbox {
    record Pending(byte[] Payload, DateTime SentAt, int Attempts);
    
    readonly Dictionary<ulong, Pending> _map = new();
    
    readonly TimeSpan[] _delays = { TimeSpan.FromMilliseconds(80), 160.ms(), 320.ms(), 640.ms(), 1200.ms() };
    
    public void Track(ulong id, byte[] payload) => _map[id] = new(payload, DateTime.UtcNow, 0);
    
    public IEnumerable<(ulong id, byte[] payload)> DueResends() {
        var now = DateTime.UtcNow;
        foreach (var (id,p) in _map.ToArray()) {
            var delay = _delays[Math.Min(p.Attempts, _delays.Length-1)];
            if (now - p.SentAt >= delay) {
                _map[id] = p with { SentAt = now, Attempts = p.Attempts+1 };
                yield return (id, p.Payload);
            }
        }
    }
    
    public void Ack(ulong id) => _map.Remove(id);
}
public sealed class Dedup {
    readonly int _cap; readonly LinkedList<ulong> _order = new(); readonly HashSet<ulong> _seen = new();
    
    public Dedup(int cap = 8192) { _cap = cap; }
    
    public bool FirstTime(ulong id) {
        if (_seen.Contains(id)) return false;
        _seen.Add(id); _order.AddLast(id);
        if (_order.Count > _cap) { var old = _order.First!.Value; _order.RemoveFirst(); _seen.Remove(old); }
        return true;
    }
}
static class Text { public static TimeSpan ms(this int v)=>TimeSpan.FromMilliseconds(v); }