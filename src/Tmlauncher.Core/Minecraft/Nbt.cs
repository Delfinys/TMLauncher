using System.Buffers.Binary;
using System.Text;

namespace Tmlauncher.Core.Minecraft;

/// <summary>Типы тегов NBT (big-endian), как в Minecraft.</summary>
public enum NbtType : byte
{
    End = 0,
    Byte = 1,
    Short = 2,
    Int = 3,
    Long = 4,
    Float = 5,
    Double = 6,
    ByteArray = 7,
    String = 8,
    List = 9,
    Compound = 10,
    IntArray = 11,
    LongArray = 12
}

public abstract class NbtTag
{
    public string Name { get; set; } = "";
    public abstract NbtType Type { get; }
}

public sealed class NbtByte : NbtTag
{
    public byte Value { get; set; }
    public override NbtType Type => NbtType.Byte;
}

public sealed class NbtShort : NbtTag
{
    public short Value { get; set; }
    public override NbtType Type => NbtType.Short;
}

public sealed class NbtInt : NbtTag
{
    public int Value { get; set; }
    public override NbtType Type => NbtType.Int;
}

public sealed class NbtLong : NbtTag
{
    public long Value { get; set; }
    public override NbtType Type => NbtType.Long;
}

public sealed class NbtFloat : NbtTag
{
    public float Value { get; set; }
    public override NbtType Type => NbtType.Float;
}

public sealed class NbtDouble : NbtTag
{
    public double Value { get; set; }
    public override NbtType Type => NbtType.Double;
}

public sealed class NbtByteArray : NbtTag
{
    public byte[] Value { get; set; } = Array.Empty<byte>();
    public override NbtType Type => NbtType.ByteArray;
}

public sealed class NbtString : NbtTag
{
    public string Value { get; set; } = "";
    public override NbtType Type => NbtType.String;
}

public sealed class NbtList : NbtTag
{
    public NbtType ElementType { get; set; } = NbtType.Compound;
    public List<NbtTag> Items { get; } = new();
    public override NbtType Type => NbtType.List;
}

public sealed class NbtCompound : NbtTag
{
    public List<NbtTag> Children { get; } = new();
    public override NbtType Type => NbtType.Compound;

    public NbtTag? Get(string name) =>
        Children.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    public T? Get<T>(string name) where T : NbtTag =>
        Children.OfType<T>().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    public void Remove(string name) =>
        Children.RemoveAll(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    public void Set(NbtTag tag)
    {
        Remove(tag.Name);
        Children.Add(tag);
    }
}

/// <summary>
/// Минимальный NBT-сериализатор. Нужен для `servers.dat`: в 26.2 это
/// несжатый NBT (первый байт 0x0A), а не gzip. Поддерживаются все типы,
/// которые встречаются в файле, включая строки с иконками и массивы.
/// </summary>
public static class NbtFile
{
    private const int MaxCollectionLength = 16 * 1024 * 1024;

    public static NbtCompound Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    public static NbtCompound Read(Stream stream)
    {
        var type = (NbtType)ReadByte(stream);
        if (type != NbtType.Compound)
            throw new InvalidDataException($"Корневой тег должен быть Compound, а не {type}.");

        var name = ReadString(stream);
        return (NbtCompound)ReadPayload(stream, type, name);
    }

    public static void Write(string path, NbtCompound root)
    {
        using var stream = File.Create(path);
        Write(stream, root);
    }

    public static void Write(Stream stream, NbtCompound root)
    {
        WriteByte(stream, (byte)NbtType.Compound);
        WriteString(stream, root.Name);
        WritePayload(stream, root);
    }

    private static NbtTag CreateTag(NbtType type) => type switch
    {
        NbtType.Byte => new NbtByte(),
        NbtType.Short => new NbtShort(),
        NbtType.Int => new NbtInt(),
        NbtType.Long => new NbtLong(),
        NbtType.Float => new NbtFloat(),
        NbtType.Double => new NbtDouble(),
        NbtType.ByteArray => new NbtByteArray(),
        NbtType.String => new NbtString(),
        NbtType.List => new NbtList(),
        NbtType.Compound => new NbtCompound(),
        _ => throw new InvalidDataException($"Неподдерживаемый тип NBT: {type}.")
    };

    private static NbtTag ReadPayload(Stream stream, NbtType type, string name)
    {
        var tag = CreateTag(type);
        tag.Name = name;

        switch (type)
        {
            case NbtType.Byte:
                ((NbtByte)tag).Value = ReadByte(stream);
                break;
            case NbtType.Short:
                ((NbtShort)tag).Value = ReadInt16(stream);
                break;
            case NbtType.Int:
                ((NbtInt)tag).Value = ReadInt32(stream);
                break;
            case NbtType.Long:
                ((NbtLong)tag).Value = ReadInt64(stream);
                break;
            case NbtType.Float:
                ((NbtFloat)tag).Value = ReadSingle(stream);
                break;
            case NbtType.Double:
                ((NbtDouble)tag).Value = ReadDouble(stream);
                break;
            case NbtType.ByteArray:
                ((NbtByteArray)tag).Value = ReadBytes(stream, ReadLength(stream));
                break;
            case NbtType.String:
                ((NbtString)tag).Value = ReadString(stream);
                break;
            case NbtType.List:
            {
                var list = (NbtList)tag;
                var elementType = (NbtType)ReadByte(stream);
                var count = ReadLength(stream);
                list.ElementType = elementType;
                if (elementType != NbtType.End)
                {
                    for (var i = 0; i < count; i++)
                        list.Items.Add(ReadPayload(stream, elementType, ""));
                }
                break;
            }
            case NbtType.Compound:
            {
                var compound = (NbtCompound)tag;
                while (true)
                {
                    var childType = (NbtType)ReadByte(stream);
                    if (childType == NbtType.End)
                        break;
                    var childName = ReadString(stream);
                    compound.Children.Add(ReadPayload(stream, childType, childName));
                }
                break;
            }
            case NbtType.IntArray:
            {
                var count = ReadLength(stream);
                for (var i = 0; i < count; i++)
                    ReadInt32(stream);
                break;
            }
            case NbtType.LongArray:
            {
                var count = ReadLength(stream);
                for (var i = 0; i < count; i++)
                    ReadInt64(stream);
                break;
            }
            default:
                throw new InvalidDataException($"Неподдерживаемый тип NBT: {type}.");
        }

        return tag;
    }

    private static void WritePayload(Stream stream, NbtTag tag)
    {
        switch (tag)
        {
            case NbtByte value:
                WriteByte(stream, value.Value);
                break;
            case NbtShort value:
                WriteInt16(stream, value.Value);
                break;
            case NbtInt value:
                WriteInt32(stream, value.Value);
                break;
            case NbtLong value:
                WriteInt64(stream, value.Value);
                break;
            case NbtFloat value:
                WriteSingle(stream, value.Value);
                break;
            case NbtDouble value:
                WriteDouble(stream, value.Value);
                break;
            case NbtByteArray value:
                WriteInt32(stream, value.Value.Length);
                stream.Write(value.Value);
                break;
            case NbtString value:
                WriteString(stream, value.Value);
                break;
            case NbtList value:
            {
                WriteByte(stream, (byte)value.ElementType);
                WriteInt32(stream, value.Items.Count);
                if (value.ElementType != NbtType.End)
                {
                    foreach (var item in value.Items)
                        WritePayload(stream, item);
                }
                break;
            }
            case NbtCompound value:
            {
                foreach (var child in value.Children)
                {
                    WriteByte(stream, (byte)child.Type);
                    WriteString(stream, child.Name);
                    WritePayload(stream, child);
                }
                WriteByte(stream, (byte)NbtType.End);
                break;
            }
            default:
                throw new InvalidDataException($"Неподдерживаемый тип NBT: {tag.Type}.");
        }
    }

    private static int ReadLength(Stream stream)
    {
        var length = ReadInt32(stream);
        if (length < 0 || length > MaxCollectionLength)
            throw new InvalidDataException($"Некорректная длина NBT: {length}.");
        return length;
    }

    private static byte ReadByte(Stream stream)
    {
        var value = stream.ReadByte();
        if (value < 0)
            throw new EndOfStreamException();
        return (byte)value;
    }

    private static short ReadInt16(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[2];
        stream.ReadExactly(buffer);
        return BinaryPrimitives.ReadInt16BigEndian(buffer);
    }

    private static int ReadInt32(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[4];
        stream.ReadExactly(buffer);
        return BinaryPrimitives.ReadInt32BigEndian(buffer);
    }

    private static long ReadInt64(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[8];
        stream.ReadExactly(buffer);
        return BinaryPrimitives.ReadInt64BigEndian(buffer);
    }

    private static float ReadSingle(Stream stream) =>
        BitConverter.Int32BitsToSingle(ReadInt32(stream));

    private static double ReadDouble(Stream stream) =>
        BitConverter.Int64BitsToDouble(ReadInt64(stream));

    private static byte[] ReadBytes(Stream stream, int count)
    {
        var buffer = new byte[count];
        stream.ReadExactly(buffer);
        return buffer;
    }

    private static string ReadString(Stream stream)
    {
        Span<byte> lengthBuffer = stackalloc byte[2];
        stream.ReadExactly(lengthBuffer);
        var length = BinaryPrimitives.ReadUInt16BigEndian(lengthBuffer);
        if (length == 0)
            return "";

        var buffer = new byte[length];
        stream.ReadExactly(buffer);
        return Encoding.UTF8.GetString(buffer);
    }

    private static void WriteByte(Stream stream, byte value) => stream.WriteByte(value);

    private static void WriteInt16(Stream stream, short value)
    {
        Span<byte> buffer = stackalloc byte[2];
        BinaryPrimitives.WriteInt16BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteSingle(Stream stream, float value) =>
        WriteInt32(stream, BitConverter.SingleToInt32Bits(value));

    private static void WriteDouble(Stream stream, double value) =>
        WriteInt64(stream, BitConverter.DoubleToInt64Bits(value));

    private static void WriteString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > ushort.MaxValue)
            throw new InvalidDataException("Строка NBT слишком длинная.");

        Span<byte> lengthBuffer = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(lengthBuffer, (ushort)bytes.Length);
        stream.Write(lengthBuffer);
        stream.Write(bytes);
    }
}
