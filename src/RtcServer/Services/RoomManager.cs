using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RtcServer.Models;

namespace RtcServer.Services;

public class RoomManager {
    public class Peer {
        public required string PeerId { get; init; }
        public required IRtcPeer Rtc { get; init; }
        public required WebSocket Ws { get; init; }

        public Outbox Outbox { get; } = new();

        public Dedup Dedup { get; } = new(8192);
    }

    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, Peer>> _rooms = new();

    public void CreateRoom(string roomId) => _rooms.TryAdd(roomId, new ConcurrentDictionary<string, Peer>());
    public bool TryAddPeer(string roomId, Peer peer) =>
        _rooms.GetOrAdd(roomId, _ => new ConcurrentDictionary<string, Peer>()).TryAdd(peer.PeerId, peer);

    public void RemovePeer(string roomId, string peerId) {
        if (_rooms.TryGetValue(roomId, out var peers)) {
            peers.TryRemove(peerId, out _);
            if (peers.IsEmpty) _rooms.TryRemove(roomId, out _);
        }
    }

    public IEnumerable<Peer> GetPeers(string roomId, string? exceptPeerId = null) =>
        _rooms.TryGetValue(roomId, out var peers)
            ? peers.Values.Where(p => p.PeerId != exceptPeerId)
            : Enumerable.Empty<Peer>();

    public Peer? GetPeer(string roomId, string peerId) {
        if (_rooms.TryGetValue(roomId, out var peers) && peers.TryGetValue(peerId, out var peer)) {
            return peer;
        }
        return null;
    }

    public Peer? FindPeerById(string peerId) {
        foreach (var room in _rooms.Values) {
            if (room.TryGetValue(peerId, out var peer)) {
                return peer;
            }
        }
        return null;
    }

    public async Task DisconnectPeerAsync(string peerId) {
        foreach (var room in _rooms) {
            if (room.Value.TryGetValue(peerId, out var peer)) {
                room.Value.TryRemove(peerId, out _);
                if (room.Value.IsEmpty) _rooms.TryRemove(room.Key, out _);
                
                try {
                    await SendDisconnectMessageAsync(peer);
                } catch (Exception) {
                }
                
                try {
                    await peer.Rtc.DisposeAsync();
                } catch (Exception) {
                }
                
                try {
                    await peer.Ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Replaced by new connection", CancellationToken.None);
                } catch (Exception) {
                }
                break;
            }
        }
    }

    private static async Task SendDisconnectMessageAsync(Peer peer) {
        if (peer.Ws.State != WebSocketState.Open) return;
        
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        
        var disconnectMsg = new WsEnvelope(WsTypes.Disconnect, new DisconnectMessage("PeerId already connected"));
        var buffer = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(disconnectMsg, json));
        
        await peer.Ws.SendAsync(buffer, WebSocketMessageType.Text, true, CancellationToken.None);
    }
}