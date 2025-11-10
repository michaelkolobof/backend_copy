using Google.Protobuf;
using RtcServer.Proto;

namespace RtcServer.Services;

public static class Proto
{
    public static Envelope Pack<T>(string roomId, string senderId, ulong msgId, uint seq, bool reliable, ulong ts, MessageType type, T msg)
        where T : IMessage<T>
    {
        return new Envelope {
            RoomId   = roomId,
            SenderId = senderId,
            MsgId    = msgId,
            Seq      = seq,
            Reliable = reliable,
            Ts       = ts,
            Type     = type,
            Payload  = msg.ToByteString()
        };
    }
    
    public static T Unpack<T>(Envelope env, MessageParser<T> parser) where T : IMessage<T>
        => parser.ParseFrom(env.Payload);
    
    public static byte[] ToBytes(Envelope env)
    {
        using var ms = new MemoryStream();
        env.WriteTo(ms);
        return ms.ToArray();
    }

    public static Envelope FromBytes(ReadOnlyMemory<byte> span)
        => Envelope.Parser.ParseFrom(span.ToArray());
}