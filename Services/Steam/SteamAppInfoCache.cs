using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using SteamPluginManager.Models;

namespace SteamPluginManager.Services.Steam
{
    internal sealed class SteamAppInfoFormatException : Exception
    {
        public SteamAppInfoFormatException(string message) : base(message) { }
    }

    internal sealed class SteamAppInfoCache : IDisposable
    {
        private const uint Version27 = 0x07564427;
        private const uint Version28 = 0x07564428;
        private const uint Version29 = 0x07564429;
        private const uint Version42 = 0x0756442A;
        private const int Sha1BinaryOffset = 40;
        private const int ChangeNumberOffset = 36;
        private const int V42HeaderSize = 44;
        private const int V42DirectoryEntrySize = 80;
        private const int V42ChangeNumberOffset = 0x10;
        private const int BinarySha1Size = 20;
        private const int MaximumStringBytes = 32 * 1024 * 1024;
        private const int MaximumDepth = 128;

        private readonly FileStream _input;
        private readonly List<byte[]> _keyBytes = new();
        private readonly List<string> _keyNames = new();
        private readonly Dictionary<string, uint> _keyIndices = new(StringComparer.Ordinal);
        private readonly Dictionary<int, AppEntry> _entries = new();
        private readonly List<V42DirectoryRecord> _v42Directory = new();
        private readonly long _dataStart;
        private readonly uint _v42ShardIndex;
        private readonly uint _v42ShardCount;
        private static readonly uint[] Crc32Table = BuildCrc32Table();

        public uint Version { get; }
        public uint Universe { get; }
        public bool IsVersion42 => Version == Version42;
        public int MetadataSize => Version >= Version28 ? 60 : 40;
        public bool UsesIndexedKeys => Version >= Version29;
        public IReadOnlyDictionary<int, AppEntry> Entries => _entries;

        public static byte GetShardIndex(int appId)
        {
            uint h = unchecked((uint)appId);
            h ^= h >> 16;
            h *= 0x85EBCA6Bu;
            h ^= h >> 13;
            h *= 0xC2B2AE35u;
            h ^= h >> 16;
            return (byte)(h & 0xFFu);
        }

        public SteamAppInfoCache(string path)
        {
            _input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            try
            {
                Version = ReadUInt32(_input);
                Universe = ReadUInt32(_input);
                if (Version is not (Version27 or Version28 or Version29 or Version42))
                    throw new SteamAppInfoFormatException($"Steam appinfo format 0x{Version:X8} is not supported.");

                if (IsVersion42)
                {
                    _v42ShardIndex = ReadUInt32(_input);
                    _v42ShardCount = ReadUInt32(_input);
                    uint entryCount = ReadUInt32(_input);
                    uint dirSize = ReadUInt32(_input);
                    uint stringCount = ReadUInt32(_input);
                    uint stringTableSize = ReadUInt32(_input);
                    uint dataSize = ReadUInt32(_input);
                    _ = ReadExact(_input, 8); // IndexCRC (0x24) + HeaderCRC (0x28)

                    if (dirSize != entryCount * V42DirectoryEntrySize)
                        throw new SteamAppInfoFormatException("The v42 appinfo directory size is invalid.");

                    long strStart = checked(V42HeaderSize + dirSize);
                    _dataStart = checked(strStart + stringTableSize);
                    if (_dataStart + dataSize > _input.Length)
                        throw new SteamAppInfoFormatException("The v42 appinfo header extends beyond the file.");

                    ReadV42Directory(entryCount, dataSize);
                    ReadV42KeyTable(strStart, stringCount, stringTableSize);
                    return;
                }

                if (UsesIndexedKeys)
                {
                    long tableOffset = ReadInt64(_input);
                    if (tableOffset < 16 || tableOffset >= _input.Length)
                        throw new SteamAppInfoFormatException("The appinfo key table offset is invalid.");

                    long resume = _input.Position;
                    ReadKeyTable(tableOffset);
                    _input.Position = resume;
                }

                _dataStart = _input.Position;
                BuildEntryIndex();
            }
            catch
            {
                _input.Dispose();
                throw;
            }
        }

        public (KeyValueObject Root, uint ChangeNumber)? ReadApplication(int appId)
        {
            if (!_entries.TryGetValue(appId, out var entry))
                return null;

            _input.Position = IsVersion42
                ? entry.Offset + BinarySha1Size
                : entry.Offset + 8 + MetadataSize;
            long blobEnd = IsVersion42
                ? entry.Offset + entry.Size
                : entry.Offset + 8 + entry.Size;

            var root = ReadObject(_input, blobEnd, depth: 0);
            if (_input.Position > blobEnd)
                throw new InvalidDataException($"Appinfo entry {appId} exceeds its recorded size.");

            return (root, entry.ChangeNumber);
        }

        public void WriteCopy(string destination, IReadOnlyDictionary<int, KeyValueObject> replacements)
        {
            var outputKeys = new List<byte[]>(_keyBytes);
            var outputIndices = new Dictionary<string, uint>(_keyIndices, StringComparer.Ordinal);

            uint Intern(string key)
            {
                if (outputIndices.TryGetValue(key, out uint index))
                    return index;
                index = checked((uint)outputKeys.Count);
                outputKeys.Add(Encoding.UTF8.GetBytes(key));
                outputIndices.Add(key, index);
                return index;
            }

            if (IsVersion42)
            {
                WriteCopyV42(destination, replacements, outputKeys, Intern);
                return;
            }

            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            WriteUInt32(output, Version);
            WriteUInt32(output, Universe);
            long keyTablePosition = output.Position;
            if (UsesIndexedKeys)
                WriteInt64(output, 0);

            foreach (var entry in _entries.Values.OrderBy(item => item.Offset))
            {
                _input.Position = entry.Offset + 8;
                byte[] metadata = ReadExact(_input, MetadataSize);

                if (replacements.TryGetValue(entry.AppId, out var replacement))
                {
                    using var blob = new MemoryStream();
                    WriteObject(blob, replacement, Intern, depth: 0);
                    byte[] blobBytes = blob.ToArray();
                    if (Version >= Version28)
                        SHA1.HashData(blobBytes).CopyTo(metadata, Sha1BinaryOffset);

                    WriteUInt32(output, checked((uint)entry.AppId));
                    WriteUInt32(output, checked((uint)(metadata.Length + blobBytes.Length)));
                    output.Write(metadata);
                    output.Write(blobBytes);
                }
                else
                {
                    WriteUInt32(output, checked((uint)entry.AppId));
                    WriteUInt32(output, checked((uint)entry.Size));
                    output.Write(metadata);
                    CopyBytes(_input, output, entry.Size - MetadataSize);
                }
            }

            WriteUInt32(output, 0);
            if (UsesIndexedKeys)
            {
                long tableOffset = output.Position;
                WriteUInt32(output, checked((uint)outputKeys.Count));
                foreach (byte[] key in outputKeys)
                    WriteCString(output, key);

                output.Position = keyTablePosition;
                WriteInt64(output, tableOffset);
            }
            output.Flush(flushToDisk: true);
        }

        private void WriteCopyV42(
            string destination,
            IReadOnlyDictionary<int, KeyValueObject> replacements,
            List<byte[]> outputKeys,
            Func<string, uint> intern)
        {
            using var dataStream = new MemoryStream();
            var updatedDir = new List<byte[]>(_v42Directory.Count);

            foreach (var record in _v42Directory)
            {
                byte[] dirBytes = (byte[])record.RawBytes.Clone();
                uint newOffset = checked((uint)dataStream.Position);
                uint newSize;

                if (replacements.TryGetValue(record.AppId, out var replacement))
                {
                    using var blob = new MemoryStream();
                    WriteObject(blob, replacement, intern, depth: 0);
                    byte[] blobBytes = blob.ToArray();
                    byte[] sha1 = SHA1.HashData(blobBytes);
                    dataStream.Write(sha1);
                    dataStream.Write(blobBytes);
                    newSize = checked((uint)(sha1.Length + blobBytes.Length));
                }
                else
                {
                    _input.Position = _dataStart + record.DataOffset;
                    CopyBytes(_input, dataStream, record.DataSize);
                    newSize = checked((uint)record.DataSize);
                }

                BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(4, 4), newOffset);
                BinaryPrimitives.WriteUInt32LittleEndian(dirBytes.AsSpan(8, 4), newSize);
                updatedDir.Add(dirBytes);
            }

            using var indexStream = new MemoryStream();
            foreach (byte[] dirBytes in updatedDir)
                indexStream.Write(dirBytes);
            using var keyTableStream = new MemoryStream();
            foreach (byte[] key in outputKeys)
                WriteCString(keyTableStream, key);
            keyTableStream.Position = 0;
            keyTableStream.CopyTo(indexStream);

            byte[] indexBytes = indexStream.ToArray();
            uint indexCrc = ComputeCrc32(indexBytes, 0, indexBytes.Length);

            byte[] header = new byte[V42HeaderSize];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), Version);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4, 4), Universe);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8, 4), _v42ShardIndex);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12, 4), _v42ShardCount);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16, 4), checked((uint)updatedDir.Count));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20, 4), checked((uint)(updatedDir.Count * V42DirectoryEntrySize)));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(24, 4), checked((uint)outputKeys.Count));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28, 4), checked((uint)keyTableStream.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(32, 4), checked((uint)dataStream.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36, 4), indexCrc);
            uint headerCrc = ComputeCrc32(header, 0, 40);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40, 4), headerCrc);

            using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            output.Write(header);
            output.Write(indexBytes);

            dataStream.Position = 0;
            dataStream.CopyTo(output);

            output.Flush(flushToDisk: true);
        }

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int j = 0; j < 8; j++)
                    c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
                table[i] = c;
            }
            return table;
        }

        internal static uint ComputeCrc32(byte[] data, int offset, int length)
        {
            uint crc = 0xFFFFFFFFu;
            int end = offset + length;
            for (int i = offset; i < end; i++)
                crc = Crc32Table[(crc ^ data[i]) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }

        private void ReadV42Directory(uint entryCount, uint dataSize)
        {
            _input.Position = V42HeaderSize;
            for (uint i = 0; i < entryCount; i++)
            {
                byte[] raw = ReadExact(_input, V42DirectoryEntrySize);
                uint rawAppId = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0, 4));
                uint relOffset = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4, 4));
                uint relSize = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(8, 4));
                uint changeNumber = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(V42ChangeNumberOffset, 4));

                if (rawAppId > int.MaxValue || relSize < BinarySha1Size || (ulong)relOffset + relSize > dataSize)
                    throw new SteamAppInfoFormatException("A v42 appinfo directory entry is invalid.");

                int appId = (int)rawAppId;
                _v42Directory.Add(new V42DirectoryRecord(appId, (int)relOffset, (int)relSize, raw));
                _entries[appId] = new AppEntry(appId, _dataStart + relOffset, (int)relSize, changeNumber);
            }
        }

        private void ReadV42KeyTable(long strStart, uint stringCount, uint stringTableSize)
        {
            if (stringCount > 2_000_000)
                throw new SteamAppInfoFormatException("The appinfo key table is unexpectedly large.");

            long strEnd = strStart + stringTableSize;
            _input.Position = strStart;
            for (uint i = 0; i < stringCount; i++)
            {
                byte[] raw = ReadCString(_input, strEnd);
                _keyBytes.Add(raw);
                string text = Encoding.UTF8.GetString(raw);
                _keyNames.Add(text);
                _keyIndices.TryAdd(text, i);
            }
        }

        private void ReadKeyTable(long offset)
        {
            _input.Position = offset;
            uint count = ReadUInt32(_input);
            if (count > 2_000_000)
                throw new SteamAppInfoFormatException("The appinfo key table is unexpectedly large.");

            for (uint i = 0; i < count; i++)
            {
                byte[] raw = ReadCString(_input, _input.Length);
                _keyBytes.Add(raw);
                string text = Encoding.UTF8.GetString(raw);
                _keyNames.Add(text);
                _keyIndices.TryAdd(text, i);
            }
        }

        private void BuildEntryIndex()
        {
            _input.Position = _dataStart;
            while (_input.Position + 4 <= _input.Length)
            {
                long offset = _input.Position;
                uint rawAppId = ReadUInt32(_input);
                if (rawAppId == 0)
                    return;
                if (_input.Position + 4 > _input.Length)
                    throw new SteamAppInfoFormatException("An appinfo entry is missing its size field.");

                uint rawSize = ReadUInt32(_input);
                if (rawAppId > int.MaxValue || rawSize > int.MaxValue || rawSize < MetadataSize)
                    throw new SteamAppInfoFormatException("An appinfo entry has invalid metadata.");

                long entryEnd = checked(offset + 8 + rawSize);
                if (entryEnd > _input.Length)
                    throw new SteamAppInfoFormatException("An appinfo entry extends beyond the file.");

                byte[] metadata = ReadExact(_input, MetadataSize);
                uint changeNumber = BinaryPrimitives.ReadUInt32LittleEndian(metadata.AsSpan(ChangeNumberOffset, 4));
                int appId = (int)rawAppId;
                _entries[appId] = new AppEntry(appId, offset, (int)rawSize, changeNumber);
                _input.Position = entryEnd;
            }

            throw new SteamAppInfoFormatException("The appinfo cache is missing its end marker.");
        }

        private KeyValueObject ReadObject(Stream stream, long end, int depth)
        {
            if (depth > MaximumDepth)
                throw new InvalidDataException("The appinfo key-value nesting is too deep.");

            var result = new KeyValueObject();
            while (stream.Position < end)
            {
                int marker = stream.ReadByte();
                if (marker < 0)
                    throw new EndOfStreamException("Unexpected end of appinfo key-value data.");
                if (marker is 0x08 or 0x0B)
                {
                    result.EndMarker = (byte)marker;
                    return result;
                }

                byte kind = (byte)marker;
                string name = UsesIndexedKeys
                    ? GetIndexedKey(ReadUInt32(stream), end)
                    : Encoding.UTF8.GetString(ReadCString(stream, end));

                object value = kind switch
                {
                    0x00 => ReadObject(stream, end, depth + 1),
                    0x01 => ReadCString(stream, end),
                    0x05 => ReadWideString(stream, end),
                    0x02 or 0x03 or 0x04 or 0x06 => ReadExact(stream, 4, end),
                    0x07 or 0x0A => ReadExact(stream, 8, end),
                    _ => throw new InvalidDataException($"Unsupported appinfo value type 0x{kind:X2}.")
                };
                result.Properties.Add(new KeyValueProperty(name, kind, value));
            }

            throw new InvalidDataException("An appinfo key-value object has no end marker.");
        }

        private string GetIndexedKey(uint index, long end)
        {
            EnsureCanRead(_input, end, 4);
            if (index >= _keyNames.Count)
                throw new InvalidDataException($"Appinfo refers to missing key index {index}.");
            return _keyNames[(int)index];
        }

        private static byte[] ReadWideString(Stream stream, long end)
        {
            using var result = new MemoryStream();
            while (stream.Position + 2 <= end && result.Length < MaximumStringBytes)
            {
                byte[] pair = ReadExact(stream, 2, end);
                if (pair[0] == 0 && pair[1] == 0)
                    return result.ToArray();
                result.Write(pair);
            }
            throw new InvalidDataException("A wide appinfo string is invalid or too long.");
        }

        private static byte[] ReadCString(Stream stream, long end)
        {
            using var result = new MemoryStream();
            while (stream.Position < end && result.Length < MaximumStringBytes)
            {
                int value = stream.ReadByte();
                if (value < 0)
                    break;
                if (value == 0)
                    return result.ToArray();
                result.WriteByte((byte)value);
            }
            throw new InvalidDataException("An appinfo string is missing its terminator or is too long.");
        }

        private static byte[] ReadExact(Stream stream, int count, long end)
        {
            EnsureCanRead(stream, end, count);
            byte[] result = new byte[count];
            stream.ReadExactly(result);
            return result;
        }

        private static void EnsureCanRead(Stream stream, long end, int count)
        {
            if (count < 0 || stream.Position + count > end)
                throw new InvalidDataException("Appinfo data ended unexpectedly.");
        }

        private void WriteObject(Stream stream, KeyValueObject value, Func<string, uint> intern, int depth)
        {
            if (depth > MaximumDepth)
                throw new InvalidDataException("The appinfo key-value nesting is too deep.");

            foreach (var property in value.Properties)
            {
                stream.WriteByte(property.Kind);
                if (UsesIndexedKeys)
                    WriteUInt32(stream, intern(property.Name));
                else
                    WriteCString(stream, Encoding.UTF8.GetBytes(property.Name));

                switch (property.Kind)
                {
                    case 0x00:
                        WriteObject(stream, (KeyValueObject)property.Value, intern, depth + 1);
                        break;
                    case 0x01:
                        WriteCString(stream, (byte[])property.Value);
                        break;
                    case 0x05:
                        stream.Write((byte[])property.Value);
                        stream.WriteByte(0);
                        stream.WriteByte(0);
                        break;
                    default:
                        stream.Write((byte[])property.Value);
                        break;
                }
            }
            stream.WriteByte(value.EndMarker);
        }

        private static void CopyBytes(Stream input, Stream output, int length)
        {
            byte[] buffer = new byte[81920];
            while (length > 0)
            {
                int read = input.Read(buffer, 0, Math.Min(buffer.Length, length));
                if (read == 0)
                    throw new EndOfStreamException("An appinfo blob ended unexpectedly.");
                output.Write(buffer, 0, read);
                length -= read;
            }
        }

        private static uint ReadUInt32(Stream stream) => BinaryPrimitives.ReadUInt32LittleEndian(ReadExact(stream, 4));
        private static long ReadInt64(Stream stream) => BinaryPrimitives.ReadInt64LittleEndian(ReadExact(stream, 8));

        private static byte[] ReadExact(Stream stream, int count)
        {
            byte[] bytes = new byte[count];
            stream.ReadExactly(bytes);
            return bytes;
        }

        private static void WriteUInt32(Stream stream, uint value)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
            stream.Write(bytes);
        }

        private static void WriteInt64(Stream stream, long value)
        {
            Span<byte> bytes = stackalloc byte[8];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, value);
            stream.Write(bytes);
        }

        private static void WriteCString(Stream stream, byte[] value)
        {
            stream.Write(value);
            stream.WriteByte(0);
        }

        public void Dispose() => _input.Dispose();

        internal sealed record AppEntry(int AppId, long Offset, int Size, uint ChangeNumber);
        private sealed record V42DirectoryRecord(int AppId, int DataOffset, int DataSize, byte[] RawBytes);
    }

    internal sealed class KeyValueObject
    {
        public List<KeyValueProperty> Properties { get; } = new();
        public byte EndMarker { get; set; } = 0x08;

        public KeyValueObject? FindObject(string name) =>
            Properties.FirstOrDefault(property => string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                ?.Value as KeyValueObject;

        public string? FindText(string name)
        {
            var property = Properties.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (property?.Value is not byte[] bytes)
                return null;

            return property.Kind switch
            {
                0x01 => Encoding.UTF8.GetString(bytes),
                0x05 => Encoding.Unicode.GetString(bytes),
                _ => null
            };
        }

        public string? FindScalarText(string name)
        {
            var property = Properties.FirstOrDefault(item =>
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (property?.Value is not byte[] bytes)
                return null;

            return property.Kind switch
            {
                0x01 => Encoding.UTF8.GetString(bytes),
                0x05 => Encoding.Unicode.GetString(bytes),
                0x02 when bytes.Length == 4 => BinaryPrimitives.ReadUInt32LittleEndian(bytes)
                    .ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null
            };
        }

        public KeyValueObject GetOrAddObject(string name)
        {
            if (FindObject(name) is { } existing)
                return existing;
            var created = new KeyValueObject();
            Properties.Add(new KeyValueProperty(name, 0x00, created));
            return created;
        }

        public void SetText(string name, string? value)
        {
            Remove(name);
            if (!string.IsNullOrEmpty(value))
            {
                string clean = value.Contains('\0') ? value.Replace("\0", string.Empty) : value;
                if (clean.Length > 0)
                    Properties.Add(new KeyValueProperty(name, 0x01, Encoding.UTF8.GetBytes(clean)));
            }
        }

        public void SetTextPreservingUInt32(string name, string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                Remove(name);
                return;
            }

            // Preserve existing entry if value came from the old FindText decoding of a binary uint32 (e.g. "L\uFFFD\u001E\u0000").
            if (value.Contains('\0') || value.Contains('\uFFFD'))
                return;

            var existing = Properties.FirstOrDefault(property =>
                string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing is { Kind: 0x02 } &&
                uint.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out uint numericValue))
            {
                byte[] bytes = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(bytes, numericValue);
                Remove(name);
                Properties.Add(new KeyValueProperty(name, 0x02, bytes));
                return;
            }

            SetText(name, value);
        }

        public void Remove(string name)
        {
            Properties.RemoveAll(property =>
                string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        public KeyValueObject DeepCopy()
        {
            var copy = new KeyValueObject { EndMarker = EndMarker };
            foreach (var property in Properties)
            {
                object value = property.Value switch
                {
                    KeyValueObject child => child.DeepCopy(),
                    byte[] bytes => bytes.ToArray(),
                    _ => property.Value
                };
                copy.Properties.Add(new KeyValueProperty(property.Name, property.Kind, value));
            }
            return copy;
        }
    }

    internal sealed record KeyValueProperty(string Name, byte Kind, object Value);
}
