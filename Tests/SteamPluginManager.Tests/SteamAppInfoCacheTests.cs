using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using SteamPluginManager.Services.Steam;

namespace SteamPluginManager.Tests;

public sealed class SteamAppInfoCacheTests
{
    [Theory]
    [InlineData(0x07564427u, 40)]
    [InlineData(0x07564428u, 60)]
    [InlineData(0x07564429u, 60)]
    public void ReadsEditsAndPreservesOtherApplicationBytes(uint version, int metadataSize)
    {
        using var directory = new TemporaryDirectory();
        string source = Path.Combine(directory.Path, "appinfo.vdf");
        string output = Path.Combine(directory.Path, "appinfo-edited.vdf");
        byte[] untouchedRecord = CreateFixture(source, version, metadataSize);

        using (var cache = new SteamAppInfoCache(source))
        {
            var application = cache.ReadApplication(101);
            Assert.NotNull(application);
            var body = application!.Value.Root.FindObject("appinfo");
            Assert.NotNull(body);
            body!.SetText("added_by_test", "value");

            var launchEntry = body.FindObject("config")!
                .FindObject("launch")!
                .FindObject("0")!;
            launchEntry.SetText("arguments", "-edited");

            cache.WriteCopy(output, new Dictionary<int, KeyValueObject>
            {
                [101] = application.Value.Root
            });
        }

        using var updated = new SteamAppInfoCache(output);
        var changed = updated.ReadApplication(101);
        Assert.NotNull(changed);
        Assert.Equal(17u, changed!.Value.ChangeNumber);
        var changedBody = changed.Value.Root.FindObject("appinfo")!;
        Assert.Equal("value", changedBody.FindText("added_by_test"));
        Assert.Equal("-edited", changedBody.FindObject("config")!
            .FindObject("launch")!.FindObject("0")!.FindText("arguments"));

        var untouched = updated.Entries[202];
        byte[] outputBytes = File.ReadAllBytes(output);
        byte[] outputUntouchedRecord = outputBytes
            .Skip(checked((int)untouched.Offset))
            .Take(8 + untouched.Size)
            .ToArray();
        Assert.Equal(untouchedRecord, outputUntouchedRecord);

        if (version >= 0x07564428)
        {
            var changedEntry = updated.Entries[101];
            byte[] metadata = outputBytes
                .Skip(checked((int)changedEntry.Offset + 8))
                .Take(metadataSize)
                .ToArray();
            byte[] blob = ExtractBlob(outputBytes, changedEntry.Offset, metadataSize, changedEntry.Size);
            Assert.Equal(SHA1.HashData(blob), metadata.Skip(40).Take(20));
        }
    }

    [Fact]
    public void RejectsUnsupportedAppInfoVersions()
    {
        using var directory = new TemporaryDirectory();
        string source = Path.Combine(directory.Path, "unsupported.vdf");
        File.WriteAllBytes(source, new byte[] { 1, 2, 3, 4, 1, 0, 0, 0 });

        Assert.Throws<SteamAppInfoFormatException>(() => new SteamAppInfoCache(source));
    }

    [Theory]
    [InlineData(561620, 0x7A)]
    [InlineData(582010, 0x12)]
    public void GetShardIndex_MatchesSteamMurmurHash3Finalizer(int appId, byte expectedShard)
    {
        Assert.Equal(expectedShard, SteamAppInfoCache.GetShardIndex(appId));
    }

    [Fact]
    public void Version42_ReadsEditsAndPreservesOtherApplicationBytes()
    {
        using var directory = new TemporaryDirectory();
        string source = Path.Combine(directory.Path, "appinfo_12.vdf");
        string output = Path.Combine(directory.Path, "appinfo_12-edited.vdf");
        byte[] untouchedBlob = CreateV42Fixture(source, 0x12, out byte[] originalTrailer);

        using (var cache = new SteamAppInfoCache(source))
        {
            Assert.True(cache.IsVersion42);
            var app = cache.ReadApplication(101);
            Assert.NotNull(app);
            Assert.Equal(17u, app!.Value.ChangeNumber);
            var body = app.Value.Root.FindObject("appinfo")!;
            body.SetText("added_v42", "ok");
            body.FindObject("config")!.FindObject("launch")!.FindObject("0")!.SetText("arguments", "-v42");

            cache.WriteCopy(output, new Dictionary<int, KeyValueObject>
            {
                [101] = app.Value.Root
            });
        }

        byte[] outputBytes = File.ReadAllBytes(output);
        uint outDirSize = BinaryPrimitives.ReadUInt32LittleEndian(outputBytes.AsSpan(20, 4));
        uint outStrSize = BinaryPrimitives.ReadUInt32LittleEndian(outputBytes.AsSpan(28, 4));
        uint outIndexCrc = BinaryPrimitives.ReadUInt32LittleEndian(outputBytes.AsSpan(36, 4));
        uint outHeaderCrc = BinaryPrimitives.ReadUInt32LittleEndian(outputBytes.AsSpan(40, 4));
        Assert.Equal(SteamAppInfoCache.ComputeCrc32(outputBytes, 44, checked((int)(outDirSize + outStrSize))), outIndexCrc);
        Assert.Equal(SteamAppInfoCache.ComputeCrc32(outputBytes, 0, 40), outHeaderCrc);
        Assert.NotEqual(originalTrailer, outputBytes.Skip(36).Take(8).ToArray());

        using var updated = new SteamAppInfoCache(output);
        var changed = updated.ReadApplication(101)!;
        var changedBody = changed.Value.Root.FindObject("appinfo")!;
        Assert.Equal("ok", changedBody.FindText("added_v42"));
        Assert.Equal("-v42", changedBody.FindObject("config")!.FindObject("launch")!.FindObject("0")!.FindText("arguments"));

        var changedEntry = updated.Entries[101];
        byte[] changedSha = outputBytes.Skip(checked((int)changedEntry.Offset)).Take(20).ToArray();
        byte[] changedKv = outputBytes.Skip(checked((int)changedEntry.Offset + 20)).Take(changedEntry.Size - 20).ToArray();
        Assert.Equal(SHA1.HashData(changedKv), changedSha);

        var untouchedEntry = updated.Entries[202];
        byte[] actualUntouched = outputBytes.Skip(checked((int)untouchedEntry.Offset)).Take(untouchedEntry.Size).ToArray();
        Assert.Equal(untouchedBlob, actualUntouched);
    }

    [Fact]
    public void KeyValueObject_HandlesBinaryUInt32AndNullBytesWithoutCorruption()
    {
        byte[] rawId = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(rawId, 1999180u);

        var obj = new KeyValueObject();
        obj.Properties.Add(new KeyValueProperty("ownsdlc", 0x02, rawId));

        Assert.Null(obj.FindText("ownsdlc"));
        Assert.Equal("1999180", obj.FindScalarText("ownsdlc"));

        // Corrupted legacy FindText value must leave the existing 0x02 property untouched
        obj.SetTextPreservingUInt32("ownsdlc", "L\uFFFD\u001E\u0000");
        var preserved = Assert.Single(obj.Properties, p => p.Name == "ownsdlc");
        Assert.Equal(0x02, preserved.Kind);
        Assert.Equal(rawId, (byte[])preserved.Value);

        // Valid decimal string preserves 0x02 binary integer type
        obj.SetTextPreservingUInt32("ownsdlc", "4199890");
        var updated = Assert.Single(obj.Properties, p => p.Name == "ownsdlc");
        Assert.Equal(0x02, updated.Kind);
        Assert.Equal(4199890u, BinaryPrimitives.ReadUInt32LittleEndian((byte[])updated.Value));

        // Embedded NULs are stripped from CString properties
        obj.SetText("executable", "Launcher.exe\0bad");
        Assert.Equal("Launcher.exebad", obj.FindText("executable"));
    }

    private static byte[] CreateV42Fixture(string path, uint shardIndex, out byte[] trailer)
    {
        string[] keys = { "appinfo", "config", "launch", "0", "executable", "arguments", "type" };
        byte[] changedKv = CreateApplicationBlob(true, keys, "game.exe", "-old");
        byte[] otherKv = CreateApplicationBlob(true, keys, "other.exe", "-keep");
        byte[] changedRecord = SHA1.HashData(changedKv).Concat(changedKv).ToArray();
        byte[] otherRecord = SHA1.HashData(otherKv).Concat(otherKv).ToArray();

        using var keyStream = new MemoryStream();
        using (var keyWriter = new BinaryWriter(keyStream, Encoding.UTF8, leaveOpen: true))
        {
            foreach (string key in keys)
                WriteCString(keyWriter, Encoding.UTF8.GetBytes(key));
        }
        byte[] keyTable = keyStream.ToArray();

        byte[] dir1 = new byte[80];
        BinaryPrimitives.WriteUInt32LittleEndian(dir1.AsSpan(0, 4), 101u);
        BinaryPrimitives.WriteUInt32LittleEndian(dir1.AsSpan(4, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(dir1.AsSpan(8, 4), (uint)changedRecord.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(dir1.AsSpan(12, 4), 64u);
        BinaryPrimitives.WriteUInt32LittleEndian(dir1.AsSpan(16, 4), 17u);

        byte[] dir2 = new byte[80];
        BinaryPrimitives.WriteUInt32LittleEndian(dir2.AsSpan(0, 4), 202u);
        BinaryPrimitives.WriteUInt32LittleEndian(dir2.AsSpan(4, 4), (uint)changedRecord.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(dir2.AsSpan(8, 4), (uint)otherRecord.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(dir2.AsSpan(12, 4), 64u);
        BinaryPrimitives.WriteUInt32LittleEndian(dir2.AsSpan(16, 4), 29u);

        trailer = new byte[] { 0x68, 0xA8, 0x2A, 0xDE, 0x45, 0x04, 0x8E, 0xC7 };

        using var fs = new MemoryStream();
        using var w = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: true);
        w.Write(0x0756442Au);
        w.Write(1u);
        w.Write(shardIndex);
        w.Write(256u);
        w.Write(2u);
        w.Write(160u);
        w.Write((uint)keys.Length);
        w.Write((uint)keyTable.Length);
        w.Write((uint)(changedRecord.Length + otherRecord.Length));
        w.Write(trailer);
        w.Write(dir1);
        w.Write(dir2);
        w.Write(keyTable);
        w.Write(changedRecord);
        w.Write(otherRecord);
        w.Flush();

        File.WriteAllBytes(path, fs.ToArray());
        return otherRecord;
    }

    private static byte[] CreateFixture(string path, uint version, int metadataSize)
    {
        bool indexedKeys = version == 0x07564429;
        string[] keys =
        {
            "appinfo", "config", "launch", "0", "executable", "arguments",
            "type", "untouched", "added_by_test"
        };
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(version);
        writer.Write(1u);
        long keyTablePosition = stream.Position;
        if (indexedKeys)
            writer.Write(0L);

        byte[] changedBlob = CreateApplicationBlob(indexedKeys, keys, "game.exe", "-old");
        byte[] otherBlob = CreateApplicationBlob(indexedKeys, keys, "other.exe", "-keep");
        WriteApplication(writer, 101, 17, metadataSize, changedBlob, version);
        long otherRecordStart = stream.Position;
        WriteApplication(writer, 202, 29, metadataSize, otherBlob, version);
        int otherRecordLength = checked((int)(stream.Position - otherRecordStart));
        writer.Write(0u);

        if (indexedKeys)
        {
            long tableOffset = stream.Position;
            writer.Flush();
            stream.Position = keyTablePosition;
            writer.Write(tableOffset);
            stream.Position = tableOffset;
            writer.Write((uint)keys.Length);
            foreach (string key in keys)
                WriteCString(writer, Encoding.UTF8.GetBytes(key));
        }

        writer.Flush();
        byte[] file = stream.ToArray();
        File.WriteAllBytes(path, file);
        return file.Skip(checked((int)otherRecordStart)).Take(otherRecordLength).ToArray();
    }

    private static byte[] CreateApplicationBlob(bool indexed, IReadOnlyList<string> keys, string executable, string arguments)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);

        StartTable(writer, "appinfo", indexed, keys);
        StartTable(writer, "config", indexed, keys);
        StartTable(writer, "launch", indexed, keys);
        StartTable(writer, "0", indexed, keys);
        WriteString(writer, "executable", executable, indexed, keys);
        WriteString(writer, "arguments", arguments, indexed, keys);
        WriteString(writer, "type", "default", indexed, keys);
        writer.Write((byte)8);
        writer.Write((byte)8);
        writer.Write((byte)8);
        writer.Write((byte)8);
        writer.Write((byte)8);
        return stream.ToArray();
    }

    private static void WriteApplication(
        BinaryWriter writer,
        uint appId,
        uint changeNumber,
        int metadataSize,
        byte[] blob,
        uint version)
    {
        var metadata = new byte[metadataSize];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(36, 4), changeNumber);
        if (version >= 0x07564428)
            SHA1.HashData(blob).CopyTo(metadata, 40);

        writer.Write(appId);
        writer.Write(checked((uint)(metadata.Length + blob.Length)));
        writer.Write(metadata);
        writer.Write(blob);
    }

    private static void StartTable(BinaryWriter writer, string key, bool indexed, IReadOnlyList<string> keys)
    {
        writer.Write((byte)0);
        WriteKey(writer, key, indexed, keys);
    }

    private static void WriteString(BinaryWriter writer, string key, string value, bool indexed, IReadOnlyList<string> keys)
    {
        writer.Write((byte)1);
        WriteKey(writer, key, indexed, keys);
        WriteCString(writer, Encoding.UTF8.GetBytes(value));
    }

    private static void WriteKey(BinaryWriter writer, string key, bool indexed, IReadOnlyList<string> keys)
    {
        if (indexed)
            writer.Write((uint)Array.IndexOf(keys.ToArray(), key));
        else
            WriteCString(writer, Encoding.UTF8.GetBytes(key));
    }

    private static void WriteCString(BinaryWriter writer, byte[] bytes)
    {
        writer.Write(bytes);
        writer.Write((byte)0);
    }

    private static byte[] ExtractBlob(byte[] file, long recordOffset, int metadataSize, int recordSize)
    {
        int blobStart = checked((int)recordOffset + 8 + metadataSize);
        int blobLength = recordSize - metadataSize;
        return file.Skip(blobStart).Take(blobLength).ToArray();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), $"appinfo-test-{Guid.NewGuid():N}");

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
