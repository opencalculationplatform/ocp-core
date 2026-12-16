using System.Text;

namespace OCP.Engine.Interop.Mathcad;

/// <summary>
/// Reads an OLE compound file (MS-CFB), the file a Mathcad Excel component embeds, and writes it
/// back with one stream changed. Everything else in it stays as it was.
/// </summary>
internal static class CompoundFile
{
    private const uint LastSector = 0xFFFFFFFA;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint FreeSector = 0xFFFFFFFF;
    private const uint FatSector = 0xFFFFFFFD;
    private const uint DifatSector = 0xFFFFFFFC;
    private const int EntrySize = 128;
    private const int HeaderEntries = 109;

    // A directory entry as read, and the content of a stream.
    private sealed record Entry(byte[] Raw, byte[]? Content);

    public static byte[]? Stream(byte[] data, string name) =>
        Load(data)?.Entries.FirstOrDefault(e => e.Content is not null && Name(e.Raw) == name)?.Content;

    /// <summary>The file with one stream's content replaced; null when it has no such stream.</summary>
    public static byte[]? WithStream(byte[] data, string name, byte[] content)
    {
        if (Load(data) is not { } file || !file.Entries.Any(e => e.Content is not null && Name(e.Raw) == name))
            return null;

        var entries = file.Entries.Select(e => e.Content is not null && Name(e.Raw) == name ? e with { Content = content } : e).ToList();
        var (sectorSize, miniSize, cutoff) = (file.SectorSize, file.MiniSize, file.Cutoff);

        var sectors = new MemoryStream();
        var fat = new List<uint>();
        uint Chain(byte[] bytes)
        {
            if (bytes.Length == 0)
                return EndOfChain;
            var first = (uint)fat.Count;
            var count = (bytes.Length + sectorSize - 1) / sectorSize;
            for (var i = 0; i < count; i++)
                fat.Add(i + 1 < count ? first + (uint)i + 1 : EndOfChain);
            sectors.Write(bytes);
            sectors.Write(new byte[count * sectorSize - bytes.Length]);
            return first;
        }

        // Small streams go in the mini stream, which is the root entry's chain.
        var mini = new MemoryStream();
        var miniFat = new List<uint>();
        var directory = new MemoryStream();
        var starts = new uint[entries.Count];
        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i].Content is not { } stream)
                continue;
            if (stream.Length >= cutoff)
            {
                starts[i] = Chain(stream);
            }
            else if (stream.Length == 0)
            {
                starts[i] = EndOfChain;
            }
            else
            {
                starts[i] = (uint)miniFat.Count;
                var count = (stream.Length + miniSize - 1) / miniSize;
                for (var s = 0; s < count; s++)
                    miniFat.Add(s + 1 < count ? starts[i] + (uint)s + 1 : EndOfChain);
                mini.Write(stream);
                mini.Write(new byte[count * miniSize - stream.Length]);
            }
        }
        var rootStart = Chain(mini.ToArray());
        var miniFatBytes = new byte[miniFat.Count * 4];
        Buffer.BlockCopy(miniFat.ToArray(), 0, miniFatBytes, 0, miniFatBytes.Length);
        var miniFatStart = Chain(miniFatBytes);

        for (var i = 0; i < entries.Count; i++)
        {
            var raw = (byte[])entries[i].Raw.Clone();
            if (i == 0)
                Stamp(raw, rootStart, (ulong)mini.Length);
            else if (entries[i].Content is { } stream)
                Stamp(raw, starts[i], (ulong)stream.Length);
            directory.Write(raw);
        }
        while (directory.Length % sectorSize != 0)
            directory.Write(UnusedEntry());
        var directoryStart = Chain(directory.ToArray());

        // The allocation tables hold entries for themselves too.
        var entriesPerSector = sectorSize / 4;
        var (fatCount, difatCount) = (0, 0);
        while (true)
        {
            var total = fat.Count + fatCount + difatCount;
            var neededFat = (total + entriesPerSector - 1) / entriesPerSector;
            var neededDifat = neededFat <= HeaderEntries ? 0 : (neededFat - HeaderEntries + entriesPerSector - 2) / (entriesPerSector - 1);
            if (neededFat == fatCount && neededDifat == difatCount)
                break;
            (fatCount, difatCount) = (neededFat, neededDifat);
        }
        var firstFat = (uint)fat.Count;
        fat.AddRange(Enumerable.Repeat(FatSector, fatCount));
        var firstDifat = (uint)fat.Count;
        fat.AddRange(Enumerable.Repeat(DifatSector, difatCount));
        while (fat.Count % entriesPerSector != 0)
            fat.Add(FreeSector);

        var header = data.AsSpan(0, sectorSize).ToArray();
        Put(header, 44, (uint)fatCount);
        Put(header, 48, directoryStart);
        Put(header, 60, miniFat.Count == 0 ? EndOfChain : miniFatStart);
        Put(header, 64, (uint)((miniFatBytes.Length + sectorSize - 1) / sectorSize));
        Put(header, 68, difatCount == 0 ? EndOfChain : firstDifat);
        Put(header, 72, (uint)difatCount);
        for (var i = 0; i < HeaderEntries; i++)
            Put(header, 76 + i * 4, i < fatCount ? firstFat + (uint)i : FreeSector);

        var output = new MemoryStream();
        output.Write(header);
        output.Write(sectors.ToArray());
        var table = new byte[fat.Count * 4];
        Buffer.BlockCopy(fat.ToArray(), 0, table, 0, table.Length);
        output.Write(table);

        // Sectors that continue the list of allocation tables, each ending in the next.
        var written = HeaderEntries;
        for (var d = 0; d < difatCount; d++)
        {
            var sector = new byte[sectorSize];
            for (var i = 0; i < entriesPerSector - 1; i++, written++)
                Put(sector, i * 4, written < fatCount ? firstFat + (uint)written : FreeSector);
            Put(sector, sectorSize - 4, d + 1 < difatCount ? firstDifat + (uint)d + 1 : EndOfChain);
            output.Write(sector);
        }
        return output.ToArray();
    }

    private static string Name(byte[] raw)
    {
        var length = BitConverter.ToUInt16(raw, 64);
        return length is < 2 or > 64 ? string.Empty : Encoding.Unicode.GetString(raw, 0, length - 2);
    }

    private static void Stamp(byte[] raw, uint start, ulong size)
    {
        Put(raw, 116, start);
        BitConverter.TryWriteBytes(raw.AsSpan(120), size);
    }

    private static void Put(byte[] target, int at, uint value) => BitConverter.TryWriteBytes(target.AsSpan(at), value);

    private static byte[] UnusedEntry()
    {
        var entry = new byte[EntrySize];
        for (var at = 68; at < 80; at += 4)
            Put(entry, at, FreeSector);
        return entry;
    }

    private static (List<Entry> Entries, int SectorSize, int MiniSize, int Cutoff)? Load(byte[] data)
    {
        if (data.Length < 512 || BitConverter.ToUInt64(data, 0) != 0xE11AB1A1E011CFD0)
            return null;
        var sectorSize = 1 << BitConverter.ToUInt16(data, 30);
        var miniSize = 1 << BitConverter.ToUInt16(data, 32);
        var fatSectors = BitConverter.ToUInt32(data, 44);
        var cutoff = BitConverter.ToUInt32(data, 56);

        var difat = new List<uint>();
        for (var i = 0; i < HeaderEntries; i++)
            difat.Add(BitConverter.ToUInt32(data, 76 + i * 4));
        var entries = sectorSize / 4;
        var next = BitConverter.ToUInt32(data, 68);
        for (var guard = 0; next < LastSector && guard < data.Length / sectorSize; guard++)
        {
            var at = (int)(next + 1) * sectorSize;
            for (var i = 0; i < entries - 1; i++)
                difat.Add(BitConverter.ToUInt32(data, at + i * 4));
            next = BitConverter.ToUInt32(data, at + (entries - 1) * 4);
        }

        var fat = new List<uint>();
        foreach (var sector in difat.Take((int)fatSectors).Where(s => s < LastSector))
        {
            for (var i = 0; i < entries; i++)
                fat.Add(BitConverter.ToUInt32(data, (int)(sector + 1) * sectorSize + i * 4));
        }

        byte[] Chain(uint start)
        {
            using var chain = new MemoryStream();
            for (var (s, guard) = (start, 0); s < LastSector && guard <= fat.Count; s = fat[(int)s], guard++)
                chain.Write(data, (int)(s + 1) * sectorSize, sectorSize);
            return chain.ToArray();
        }

        var directory = Chain(BitConverter.ToUInt32(data, 48));
        var miniFat = Chain(BitConverter.ToUInt32(data, 60));
        byte[]? root = null;
        var read = new List<Entry>();
        for (var e = 0; e + EntrySize <= directory.Length; e += EntrySize)
        {
            var raw = directory.AsSpan(e, EntrySize).ToArray();
            var type = raw[66];
            if (type == 0)
            {
                // Unused: kept only while entries still follow, as siblings count by position.
                if (Enumerable.Range((e + EntrySize) / EntrySize, (directory.Length - e - EntrySize) / EntrySize).All(i => directory[i * EntrySize + 66] == 0))
                    break;
                read.Add(new Entry(raw, null));
                continue;
            }
            var start = BitConverter.ToUInt32(raw, 116);
            var size = BitConverter.ToUInt32(raw, 120);
            root ??= Chain(start);   // the first entry is the root: its chain holds the mini stream
            if (type != 2)
            {
                read.Add(new Entry(raw, null));
                continue;
            }
            if (size > PackageParts.MaxPartBytes)
                return null;
            if (size >= cutoff)
            {
                read.Add(new Entry(raw, Chain(start).AsSpan(0, (int)size).ToArray()));
                continue;
            }
            using var mini = new MemoryStream();
            for (var (s, guard) = (start, 0); s < LastSector && guard * miniSize <= size; s = BitConverter.ToUInt32(miniFat, (int)s * 4), guard++)
                mini.Write(root, (int)s * miniSize, miniSize);
            read.Add(new Entry(raw, mini.ToArray().AsSpan(0, (int)size).ToArray()));
        }
        return (read, sectorSize, miniSize, (int)cutoff);
    }
}
