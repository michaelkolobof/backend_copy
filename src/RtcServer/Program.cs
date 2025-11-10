using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebSockets;
using RtcServer.Models;
using RtcServer.Services;
using SIPSorcery.Net;

var builder = WebApplication.CreateBuilder(args);

// Load environment variables from a local .env file if present (simple parser).
static void LoadDotEnv(string path = ".env")
{
    if (!File.Exists(path)) return;
    foreach (var raw in File.ReadAllLines(path))
    {
        var line = raw.Trim();
        if (string.IsNullOrWhiteSpace(line)) continue;
        if (line.StartsWith("#")) continue;
        var idx = line.IndexOf('=');
        if (idx <= 0) continue;
        var key = line[..idx].Trim();
        var val = line[(idx + 1)..].Trim().Trim('\'', '"');
        Environment.SetEnvironmentVariable(key, val);
    }
}
LoadDotEnv();

builder.Logging.ClearProviders();
builder.Logging.AddConsole();      
builder.Logging.AddDebug();        

builder.Services.AddWebSockets(o => o.KeepAliveInterval = TimeSpan.FromSeconds(30));
builder.Services.AddSingleton<RoomManager>();
builder.Services.AddSingleton<UserManager>();

// ICE servers from environment variables (.env supported by loader above)
// STUN_URLS: comma-separated list, e.g. "stun:stun.l.google.com:19302,stun:global.stun.twilio.com:3478"
// TURN_URLS: comma-separated list, e.g. "turn:turn.example.com:3478,turns:turn.example.com:5349"
// TURN_USERNAME / TURN_PASSWORD: credentials for all TURN entries (or leave empty)
string? stunUrlsEnv = Environment.GetEnvironmentVariable("STUN_URLS");
string? turnUrlsEnv = Environment.GetEnvironmentVariable("TURN_URLS");
string? turnUser    = Environment.GetEnvironmentVariable("TURN_USERNAME");
string? turnPass    = Environment.GetEnvironmentVariable("TURN_PASSWORD");

var rtcIceServers = new List<RTCIceServer>();

if (!string.IsNullOrWhiteSpace(stunUrlsEnv))
{
    foreach (var u in stunUrlsEnv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        rtcIceServers.Add(new RTCIceServer { urls = u });
    }
}

if (!string.IsNullOrWhiteSpace(turnUrlsEnv))
{
    foreach (var u in turnUrlsEnv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        rtcIceServers.Add(new RTCIceServer { urls = u, username = turnUser, credential = turnPass });
    }
}

// Fallback to a public STUN if nothing set
if (rtcIceServers.Count == 0)
{
    rtcIceServers.Add(new RTCIceServer { urls = "stun:stun.l.google.com:19302" });
}

var rtcConfig = new RTCConfiguration { iceServers = rtcIceServers };
builder.Services.AddSingleton(rtcConfig);

var app = builder.Build();
app.UseWebSockets();

var log = app.Logger;

app.Lifetime.ApplicationStarted.Register(() =>
{
    app.Logger.LogInformation("Server listening on: {Addresses}", string.Join(", ", app.Urls));
});

var loggerFactory = app.Services.GetRequiredService<ILoggerFactory>();
SIPSorcery.LogFactory.Set(loggerFactory);

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) {
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
};

app.MapGet("/", () => "WebRTC server is up");


app.Map("/ws", async (HttpContext ctx, RoomManager rooms, UserManager users, RTCConfiguration cfg, ILogger<SipSorceryPeer> peerLog) => {
    if (!ctx.WebSockets.IsWebSocketRequest) { ctx.Response.StatusCode = 400; return; }
    using var ws = await ctx.WebSockets.AcceptWebSocketAsync();

    string? roomId = null, peerId = null;
    IRtcPeer? rtc = null;

    async Task SendAsync(object obj) {
        var buf = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj, json));
        await ws.SendAsync(buf, WebSocketMessageType.Text, true, ctx.RequestAborted);
    }

    var bufRecv = new byte[64 * 1024];
    try {
        while (ws.State == WebSocketState.Open) {
            var res = await ws.ReceiveAsync(bufRecv, ctx.RequestAborted);
            if (res.MessageType == WebSocketMessageType.Close)
            {
                log.LogInformation("WS close frame: room={Room} peer={Peer} status={Status}", roomId, peerId, ws.CloseStatus);
                break;
            }

            var text = Encoding.UTF8.GetString(bufRecv.AsSpan(0, res.Count));
            var env = JsonSerializer.Deserialize<WsEnvelope>(text, json);
            if (env is null) continue;

            switch (env.Type) {
                case WsTypes.Connect:
                {
                    var data = To<Connect>(env.Data);
                    peerId = data.PeerId;
                    users.TryAddUser(peerId, ws);
                    await SendAsync(new WsEnvelope(WsTypes.Connect, new { ok = true })); 
                    break;
                }
                case WsTypes.CreateRoom: {
                    var data = To<CreateRoom>(env.Data);
                    rooms.CreateRoom(data.RoomId);
                    await SendAsync(new WsEnvelope(WsTypes.CreateRoom, new { ok = true }));
                    break;
                }
                case WsTypes.JoinRoom: {
                    var data = To<JoinRoom>(env.Data);
                    roomId = data.RoomId; peerId = data.PeerId;
                    rtc = new SipSorceryPeer(cfg, peerLog);

                    var existingPeer = rooms.FindPeerById(peerId);
                    if (existingPeer != null) {
                        log.LogInformation("Disconnecting existing peer: {PeerId}", peerId);
                        await rooms.DisconnectPeerAsync(peerId);
                    }

                    var added = rooms.TryAddPeer(roomId, new RoomManager.Peer { PeerId = peerId, Rtc = rtc, Ws = ws });
                    await SendAsync(new WsEnvelope(WsTypes.JoinRoom, new { ok = added }));
                    if (added)
                    {
                        // Broadcast PeerJoin to everyone in the room (including the newcomer)
                        var joinEnv = RtcServer.Services.Proto.Pack(
                            roomId: roomId!,
                            senderId: "server",
                            msgId: (ulong)Random.Shared.NextInt64(),
                            seq: 0,
                            reliable: true,
                            ts: (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000,
                            type: RtcServer.Proto.MessageType.MsgPeerJoin,
                            msg: new RtcServer.Proto.PeerJoin { PeerId = peerId! }
                        );
                        var joinBytes = RtcServer.Services.Proto.ToBytes(joinEnv);
                        int delivered = 0;
                        foreach (var p in rooms.GetPeers(roomId!))
                        {
                            await p.Rtc.SendReliableAsync(joinBytes);
                            delivered++;
                        }
                        log.LogInformation("JOIN broadcast: room={Room} peer={Peer} delivered={Count}", roomId, peerId, delivered);
                    }
                    break;
                }
                case WsTypes.RtcOffer: {
                    if (rtc is null) break;
                    var data = To<RtcOffer>(env.Data);
                    var answerSdp = await rtc.HandleOfferAsync(data.Sdp);
                    await SendAsync(new WsEnvelope(WsTypes.RtcAnswer, new RtcAnswer(data.RoomId, data.PeerId, answerSdp)));

                    rtc.OnReliable += async (_, payload) =>
                    {
                        log.LogInformation("RELIABLE in: room={Room} from={Peer}", roomId, peerId);

                        var senderPeer = rooms.GetPeer(roomId!, peerId!);
                        if (senderPeer is null) return;

                        var env = RtcServer.Services.Proto.FromBytes(payload);

                        if (env.Type == RtcServer.Proto.MessageType.MsgAck)
                        {
                            var ack = RtcServer.Services.Proto.Unpack(env, RtcServer.Proto.Ack.Parser);
                            senderPeer.Outbox.Ack(ack.MsgId);
                            return;
                        }

                        var first = senderPeer.Dedup.FirstTime(env.MsgId);

                        var ackEnv = RtcServer.Services.Proto.Pack(
                            env.RoomId,
                            "server",
                            env.MsgId,
                            env.Seq,
                            true,
                            ts: (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() * 1000,
                            type: RtcServer.Proto.MessageType.MsgAck,
                            new RtcServer.Proto.Ack { MsgId = env.MsgId }
                        );
                        await senderPeer.Rtc.SendReliableAsync(RtcServer.Services.Proto.ToBytes(ackEnv));

                        int relayed = 0;
                        if (first)
                        {
                            foreach (var p in rooms.GetPeers(roomId!, exceptPeerId: peerId!))
                            {
                                await p.Rtc.SendReliableAsync(payload);
                                relayed++;
                            }
                        }

                        log.LogInformation("RELIABLE out: room={Room} from={Peer} relayed={Count} first={First}", roomId, peerId, relayed, first);
                    };
                    rtc.OnFast += async (_, payload) =>
                    {
                        log.LogInformation("FAST in: room={Room} from={Peer}", roomId, peerId);

                        int relayed = 0;
                        foreach (var p in rooms.GetPeers(roomId!, exceptPeerId: peerId!))
                        {
                            await p.Rtc.SendFastAsync(payload);
                            relayed++;
                        }

                        log.LogInformation("FAST out: room={Room} from={Peer} relayed={Count}", roomId, peerId, relayed);
                    };
                    break;
                }
                case WsTypes.RtcIce: {
                    if (rtc is null) break;
                    var data = To<RtcIce>(env.Data);
                    await rtc.AddIceAsync(data.Candidate, data.SdpMid, data.SdpMLineIndex);
                    break;
                }
                case WsTypes.LeaveRoom: {
                    var data = To<LeaveRoom>(env.Data);
                    rooms.RemovePeer(data.RoomId, data.PeerId);
                    await SendAsync(new WsEnvelope(WsTypes.LeaveRoom, new { ok = true }));
                    break;
                }
            }
        }
    }
    catch (Exception ex)
    {
        log.LogError(ex, "WS loop error: room={Room} peer={Peer}", roomId, peerId);
    }
    finally {
        log.LogInformation("WS cleanup: room={Room} peer={Peer} state={State} closeStatus={CloseStatus}", roomId, peerId, ws.State, ws.CloseStatus);
        if (roomId != null && peerId != null) rooms.RemovePeer(roomId, peerId);
        if (peerId != null) users.RemoveUser(peerId);
        if (rtc != null) await rtc.DisposeAsync();
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", default); } catch { }
    }

    T To<T>(object o) => o is JsonElement el ? el.Deserialize<T>(json)! : (T)o;
});

app.Run();
