namespace RtcServer.Models;

public record WsEnvelope(string Type, object Data);

public record Connect(string PeerId);
public record CreateRoom(string RoomId);
public record JoinRoom(string RoomId, string PeerId);
public record LeaveRoom(string RoomId, string PeerId);
public record Joined(string RoomId, string PeerId);

public record RtcOffer(string RoomId, string PeerId, string Sdp);
public record RtcAnswer(string RoomId, string PeerId, string Sdp);
public record RtcIce(string RoomId, string PeerId, string Candidate, string? SdpMid, int? SdpMLineIndex);
public record DisconnectMessage(string Reason);

public static class WsTypes {
    public const string Connect = "connect";
    public const string CreateRoom = "createRoom";
    public const string JoinRoom   = "joinRoom";
    public const string LeaveRoom  = "leaveRoom";
    public const string RtcOffer   = "rtc.offer";
    public const string RtcAnswer  = "rtc.answer";
    public const string RtcIce     = "rtc.ice";
    public const string Disconnect = "disconnect";
}