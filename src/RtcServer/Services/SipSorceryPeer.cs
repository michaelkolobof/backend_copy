using SIPSorcery.Net;
using Microsoft.Extensions.Logging.Abstractions;

namespace RtcServer.Services;

public class SipSorceryPeer : IRtcPeer {
    private readonly RTCPeerConnection _pc;
    private RTCDataChannel? _reliable;
    private RTCDataChannel? _fast;

    public event Action<string, ReadOnlyMemory<byte>>? OnReliable;
    public event Action<string, ReadOnlyMemory<byte>>? OnFast;

    private readonly ILogger<SipSorceryPeer> _log;
    public SipSorceryPeer(RTCConfiguration config, ILogger<SipSorceryPeer>? logger = null)
    {
        _log = logger ?? NullLogger<SipSorceryPeer>.Instance;
        _pc = new RTCPeerConnection(config);

        _pc.onconnectionstatechange += (s) => _log.LogInformation("PC state: {State}", s);
        _pc.oniceconnectionstatechange += (s) => _log.LogInformation("ICE state: {State}", s);

        // client-created channels (fallback path)
        _pc.ondatachannel += (dc) =>
        {
            _log.LogInformation("DC incoming: {Label}", dc.label);
            if (dc.label == "reliable")
            {
                _reliable = dc;
                dc.onopen  += () => _log.LogInformation("DC open (incoming): reliable");
                dc.onclose += () => _log.LogInformation("DC close (incoming): reliable");
                dc.onmessage += (chan, payload, bytes) =>
                {
                    _log.LogInformation("DC msg (incoming): reliable {Len}", bytes?.Length ?? 0);
                    if (bytes != null)
                        OnReliable?.Invoke(dc.label, new ReadOnlyMemory<byte>(bytes));
                };
            }
            else if (dc.label == "fast")
            {
                _fast = dc;
                dc.onopen  += () => _log.LogInformation("DC open (incoming): fast");
                dc.onclose += () => _log.LogInformation("DC close (incoming): fast");
                dc.onmessage += (chan, payload, bytes) =>
                {
                    _log.LogInformation("DC msg (incoming): fast {Len}", bytes?.Length ?? 0);
                    if (bytes != null)
                        OnFast?.Invoke(dc.label, new ReadOnlyMemory<byte>(bytes));
                };
            }
        };
    

        // server-created channels (primary path)
        _reliable = _pc.createDataChannel("reliable", new RTCDataChannelInit { ordered = true }).Result;
        _reliable.onopen  += () => _log.LogInformation("DC open: reliable");
        _reliable.onclose += () => _log.LogInformation("DC close: reliable");
        _reliable.onmessage += (chan, payload, bytes) =>
        {
            _log.LogInformation("DC msg: reliable {Len}", bytes?.Length ?? 0);
            if (bytes != null)
                OnReliable?.Invoke("reliable", new ReadOnlyMemory<byte>(bytes));
        };

        _fast = _pc.createDataChannel("fast", new RTCDataChannelInit { ordered = false, maxRetransmits = 0 }).Result;
        _fast.onopen  += () => _log.LogInformation("DC open: fast");
        _fast.onclose += () => _log.LogInformation("DC close: fast");
        _fast.onmessage += (chan, payload, bytes) =>
        {
            _log.LogInformation("DC msg: fast {Len}", bytes?.Length ?? 0);
            if (bytes != null)
                OnFast?.Invoke("fast", new ReadOnlyMemory<byte>(bytes));
        };
    }

    public async Task<string> HandleOfferAsync(string sdp)
    {
        var offer = new RTCSessionDescriptionInit { type = RTCSdpType.offer, sdp = sdp };
        _pc.setRemoteDescription(offer);

        var tcs = new TaskCompletionSource<string>();

        _pc.onicegatheringstatechange += async (state) =>
        {
            _log.LogDebug("ICE gathering state: {State}", state);

            if (state == RTCIceGatheringState.complete)
            {
                var answer = _pc.createAnswer(null);
                await _pc.setLocalDescription(answer);
                tcs.TrySetResult(answer.sdp);
            }
        };

        // start ICE gathering
        _pc.createAnswer(null);

        return await tcs.Task;
    }

    public Task AddIceAsync(string candidate, string? sdpMid, int? sdpMLineIndex)
    {
        var ice = new RTCIceCandidateInit { candidate = candidate };
        if (!string.IsNullOrEmpty(sdpMid))         ice.sdpMid        = sdpMid;
        if (sdpMLineIndex.HasValue)                ice.sdpMLineIndex = (ushort)sdpMLineIndex.Value;

        _pc.addIceCandidate(ice);
        return Task.CompletedTask;
    }

    public Task SendReliableAsync(ReadOnlyMemory<byte> payload) {
        if (_reliable is { readyState: RTCDataChannelState.open })
            _reliable.send(payload.Span.ToArray());
        return Task.CompletedTask;
    }

    public Task SendFastAsync(ReadOnlyMemory<byte> payload) {
        if (_fast is { readyState: RTCDataChannelState.open })
            _fast.send(payload.Span.ToArray());
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _reliable?.close();
            _reliable = null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error while closing reliable DataChannel");
        }

        try
        {
            _fast?.close();
            _fast = null;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error while closing fast DataChannel");
        }

        try
        {
            _pc.close();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error while closing RTCPeerConnection");
        }

        try
        {
            (_pc as IDisposable)?.Dispose();
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error while disposing RTCPeerConnection");
        }

        return ValueTask.CompletedTask;
    }
}