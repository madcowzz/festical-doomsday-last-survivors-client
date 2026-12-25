using System.Text;

namespace FesticalDoomsday.Client.Backend;

/// <summary>
/// One framed message decoded out of a capture file, kept in capture order so a
/// feature can be studied from a recording without the game running.
/// </summary>
public sealed record CaptureDumpFrame(
    int StreamId,
    string From,
    string To,
    ushort Opcode,
    string Name,
    byte[] Body,
    int PackageDepth = 0);

/// <summary>
/// Diagnostic helper: decode every framed message of a capture file into
/// (stream, direction, opcode, game name, body). Built on the same
/// <see cref="LiveCapture"/> reassembly the login extractor uses, so the dump
/// matches what the client actually sees on the wire. Also exposes the
/// canonical protobuf check the CLI dump uses for nested messages.
/// </summary>
public static class CaptureDump
{
    private const int MaxPackageDepth = 4;

    private static readonly string[] ClientToServerPrefixes = ["KMsgCl2", "MsgCL2"];
    private static readonly string[] ServerToClientPrefixes =
        ["KMsgGs2Cl", "KMsgLS2CL", "KMsgLs2Cl", "MsgGS2CL", "MsgLS2CL"];

    public static List<CaptureDumpFrame> Decode(string pcapPath, Action<string>? log = null)
    {
        var tshark = LiveCapture.FindTshark();
        var streams = LiveCapture.ReadStreams(tshark, pcapPath);
        var frames = new List<CaptureDumpFrame>();
        foreach (var (streamId, stream) in streams.OrderBy(item => item.Key))
        {
            DecodeDirection(streamId, stream.RunsA, stream.A, stream.B, frames, log);
            DecodeDirection(streamId, stream.RunsB, stream.B, stream.A, frames, log);
        }

        return frames;
    }

    private static void DecodeDirection(int streamId, List<byte[]> runs,
        (string Ip, int Port) from, (string Ip, int Port) to,
        List<CaptureDumpFrame> frames, Action<string>? log)
    {
        foreach (var blob in runs)
        {
            foreach (var (opcode, body) in LiveCapture.DecodeStream(blob, log))
                AddFrame(streamId, from, to, opcode, body, frames, depth: 0);
        }
    }

    private static void AddFrame(int streamId, (string Ip, int Port) from, (string Ip, int Port) to,
        ushort opcode, byte[] body, List<CaptureDumpFrame> frames, int depth)
    {
        // A compressPackage wraps the downstream messages of a burst. Unpack it
        // so the inner opcodes are visible instead of being counted as noise.
        if (opcode == Protocol.CompressPackage && depth < MaxPackageDepth)
        {
            var inner = TryUnpack(body);
            if (inner is not null)
            {
                foreach (var (innerOpcode, innerBody) in inner)
                    AddFrame(streamId, from, to, innerOpcode, innerBody, frames, depth + 1);
                return;
            }
        }

        frames.Add(new CaptureDumpFrame(
            streamId,
            $"{from.Ip}:{from.Port}",
            $"{to.Ip}:{to.Port}",
            opcode,
            OpcodeName(opcode),
            body,
            depth));
    }

    private static List<(ushort Opcode, byte[] Body)>? TryUnpack(byte[] body)
    {
        try
        {
            var inner = Protocol.UnpackPackage(body, out _);
            return inner.Count > 0 ? inner : null;
        }
        catch (ProtocolError)
        {
            return null;
        }
    }

    /// <summary>Game message name for an opcode as seen on the wire, or empty.</summary>
    public static string OpcodeName(ushort opcode)
    {
        if (TryName(opcode, out var name))
            return name;
        if (TryName(ProtocolLayout.ResolveCompiledOpcode(opcode), out var resolved))
            return resolved;
        return string.Empty;
    }

    private static bool TryName(ushort opcode, out string name)
    {
        if (Opcodes.Names.TryGetValue(opcode, out var found) && !string.IsNullOrEmpty(found))
        {
            name = found;
            return true;
        }

        name = string.Empty;
        return false;
    }

    /// <summary>
    /// Client/server direction inferred from the game message name
    /// (Cl2Gs = client to server, Gs2Cl/Ls2Cl = server to client).
    /// </summary>
    public static string Direction(CaptureDumpFrame frame)
    {
        if (HasAnyPrefix(frame.Name, ClientToServerPrefixes))
            return "C->S";
        if (HasAnyPrefix(frame.Name, ServerToClientPrefixes))
            return "S->C";
        return "?->?";
    }

    private static bool HasAnyPrefix(string text, string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>Human readable, trimmed single-line text of a bytes payload.</summary>
    public static string Printable(byte[] data)
    {
        const int limit = 64;
        var builder = new StringBuilder();
        for (var i = 0; i < data.Length && i < limit; i++)
        {
            var b = data[i];
            if (b is >= 0x20 and < 0x7F)
                builder.Append((char)b);
            else
                return string.Empty;
        }

        if (data.Length > limit)
            builder.Append("...");
        return builder.ToString();
    }

    /// <summary>
    /// Parse a payload only when it is canonical protobuf: it must parse, hold
    /// at least one field and re-encode to the exact same bytes. Used to decide
    /// whether a bytes field is a nested message or opaque data.
    /// </summary>
    public static bool TryParseMessage(byte[] data, out List<PbField> fields)
    {
        fields = new List<PbField>();
        if (data.Length == 0)
            return false;
        try
        {
            fields = Protocol.Parse(data);
        }
        catch (ProtocolError)
        {
            return false;
        }

        return fields.Count > 0 && Reencode(fields).AsSpan().SequenceEqual(data);
    }

    private static byte[] Reencode(IReadOnlyList<PbField> fields)
    {
        using var stream = new MemoryStream();
        foreach (var field in fields)
        {
            switch (field.Kind)
            {
                case PbKind.Varint:
                    stream.Write(Protocol.EncVarint((ulong)(uint)field.Number << 3));
                    stream.Write(Protocol.EncVarint(field.Varint));
                    break;
                case PbKind.Bytes:
                    stream.Write(Protocol.EncVarint(((ulong)(uint)field.Number << 3) | 2));
                    stream.Write(Protocol.EncVarint((ulong)field.Data.Length));
                    stream.Write(field.Data);
                    break;
                case PbKind.Fixed64:
                    stream.Write(Protocol.EncVarint(((ulong)(uint)field.Number << 3) | 1));
                    stream.Write(field.Data);
                    break;
                case PbKind.Fixed32:
                    stream.Write(Protocol.EncVarint(((ulong)(uint)field.Number << 3) | 5));
                    stream.Write(field.Data);
                    break;
            }
        }

        return stream.ToArray();
    }
}
