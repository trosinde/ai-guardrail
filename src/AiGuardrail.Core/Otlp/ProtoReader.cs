using System.Buffers.Binary;
using System.Text;

namespace AiGuardrail.Core.Otlp;

/// <summary>
/// Minimal protobuf wire-format reader: just enough to walk the OTLP messages.
/// Unknown fields are skipped, so newer OTLP versions still decode.
/// </summary>
internal ref struct ProtoReader
{
    private const int MaxDepth = 32;
    private readonly ReadOnlySpan<byte> _data;
    private readonly int _depth;
    private int _pos;

    public ProtoReader(ReadOnlySpan<byte> data, int depth = 0)
    {
        if (depth > MaxDepth)
        {
            throw new OtlpFormatException("OTLP message nested too deeply.");
        }

        _data = data;
        _depth = depth;
        _pos = 0;
    }

    public int FieldNumber { get; private set; }

    public int WireType { get; private set; }

    /// <summary>Advances to the next field; false at the end of the message.</summary>
    public bool Next()
    {
        if (_pos >= _data.Length)
        {
            return false;
        }

        var tag = ReadVarint();
        FieldNumber = (int)(tag >> 3);
        WireType = (int)(tag & 7);
        if (FieldNumber == 0)
        {
            throw new OtlpFormatException("Invalid protobuf field number 0.");
        }

        return true;
    }

    public ulong ReadVarint()
    {
        ulong result = 0;
        for (var shift = 0; shift < 64; shift += 7)
        {
            if (_pos >= _data.Length)
            {
                throw new OtlpFormatException("Truncated protobuf varint.");
            }

            var b = _data[_pos++];
            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }
        }

        throw new OtlpFormatException("Protobuf varint too long.");
    }

    public ulong ReadFixed64()
    {
        EnsureWireType(1);
        var v = BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        return v;
    }

    public uint ReadFixed32()
    {
        EnsureWireType(5);
        return BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    }

    public double ReadDouble() => BitConverter.Int64BitsToDouble((long)ReadFixed64());

    public ReadOnlySpan<byte> ReadBytes()
    {
        EnsureWireType(2);
        var length = ReadVarint();
        if (length > int.MaxValue)
        {
            throw new OtlpFormatException("Protobuf field too long.");
        }

        return Take((int)length);
    }

    public string ReadString() => Encoding.UTF8.GetString(ReadBytes());

    public ProtoReader ReadMessage() => new(ReadBytes(), _depth + 1);

    /// <summary>Reads a varint-encoded field (int32, int64, uint, bool, enum).</summary>
    public ulong ReadVarintField()
    {
        EnsureWireType(0);
        return ReadVarint();
    }

    public void Skip()
    {
        switch (WireType)
        {
            case 0:
                ReadVarint();
                break;
            case 1:
                Take(8);
                break;
            case 2:
                var length = ReadVarint();
                if (length > int.MaxValue)
                {
                    throw new OtlpFormatException("Protobuf field too long.");
                }

                Take((int)length);
                break;
            case 5:
                Take(4);
                break;
            default:
                throw new OtlpFormatException($"Unsupported protobuf wire type {WireType}.");
        }
    }

    private void EnsureWireType(int expected)
    {
        if (WireType != expected)
        {
            throw new OtlpFormatException($"Protobuf field {FieldNumber} has wire type {WireType}, expected {expected}.");
        }
    }

    private ReadOnlySpan<byte> Take(int count)
    {
        if (count < 0 || _pos + count > _data.Length)
        {
            throw new OtlpFormatException("Truncated protobuf message.");
        }

        var slice = _data.Slice(_pos, count);
        _pos += count;
        return slice;
    }
}
