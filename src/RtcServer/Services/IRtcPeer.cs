namespace RtcServer.Services;

public interface IRtcPeer : IAsyncDisposable {
    event Action<string, ReadOnlyMemory<byte>>? OnReliable;
    event Action<string, ReadOnlyMemory<byte>>? OnFast;

    Task<string> HandleOfferAsync(string sdp);                 
    Task AddIceAsync(string candidate, string? sdpMid, int? sdpMLineIndex);

    Task SendReliableAsync(ReadOnlyMemory<byte> payload);
    Task SendFastAsync(ReadOnlyMemory<byte> payload);
}