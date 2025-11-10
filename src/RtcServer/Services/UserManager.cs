using System.Collections.Concurrent;
using System.Net.WebSockets;

namespace RtcServer.Services;

public class UserManager
{
    private readonly ConcurrentDictionary<string, WebSocket> _users = new();

    public bool TryAddUser(string peerId, WebSocket ws) => _users.TryAdd(peerId, ws);

    public bool RemoveUser(string peerId) => _users.TryRemove(peerId, out _);

    public bool HasUser(string peerId) => _users.ContainsKey(peerId);

    public WebSocket? GetUserSocket(string peerId)
    {
        return _users.TryGetValue(peerId, out var socket) ? socket : null;
    }

    public IReadOnlyCollection<string> GetAllPeerIds() => _users.Keys.ToList();
}




