using System.Text;

namespace AiGuardrail.Tests;

internal static class TestData
{
    public static string PathOf(string relative) =>
        Path.Combine(AppContext.BaseDirectory, "Data", relative.Replace('/', Path.DirectorySeparatorChar));

    public static byte[] Bytes(string relative) => File.ReadAllBytes(PathOf(relative));

    public static string Text(string relative) => File.ReadAllText(PathOf(relative));
}

/// <summary>Temporary data root, deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "aig-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Minimal protobuf writer to build OTLP protobuf payloads in tests.</summary>
internal sealed class ProtoWriter
{
    private readonly MemoryStream _ms = new();

    public byte[] ToArray() => _ms.ToArray();

    public ProtoWriter Varint(int field, ulong value) => Tag(field, 0).Raw(value);

    public ProtoWriter Fixed64(int field, ulong value)
    {
        Tag(field, 1);
        _ms.Write(BitConverter.GetBytes(value));
        return this;
    }

    public ProtoWriter Double(int field, double value) => Fixed64(field, (ulong)BitConverter.DoubleToInt64Bits(value));

    public ProtoWriter Bytes(int field, byte[] value)
    {
        Tag(field, 2).Raw((ulong)value.Length);
        _ms.Write(value);
        return this;
    }

    public ProtoWriter String(int field, string value) => Bytes(field, Encoding.UTF8.GetBytes(value));

    public ProtoWriter Message(int field, Action<ProtoWriter> build)
    {
        var inner = new ProtoWriter();
        build(inner);
        return Bytes(field, inner.ToArray());
    }

    /// <summary>KeyValue with a string AnyValue.</summary>
    public ProtoWriter Attr(int field, string key, string value) =>
        Message(field, kv => kv.String(1, key).Message(2, v => v.String(1, value)));

    /// <summary>KeyValue with an int AnyValue.</summary>
    public ProtoWriter Attr(int field, string key, long value) =>
        Message(field, kv => kv.String(1, key).Message(2, v => v.Varint(3, (ulong)value)));

    private ProtoWriter Tag(int field, int wire) => Raw((ulong)((field << 3) | wire));

    private ProtoWriter Raw(ulong value)
    {
        while (value >= 0x80)
        {
            _ms.WriteByte((byte)(value | 0x80));
            value >>= 7;
        }

        _ms.WriteByte((byte)value);
        return this;
    }
}
