using System.Text;

namespace DdoddoConvert.Core.Engines.Hangul;

/// <summary>
/// Reads streams out of an OLE compound file (the container of HWP 5 documents), read-only.
/// Only what HWP needs: the directory, the FAT and mini FAT chains, streams by path ("BodyText/Section0").
/// </summary>
internal sealed class Cfb
{
    const uint EndOfChain = 0xFFFFFFFE, FreeSect = 0xFFFFFFFF, NoStream = 0xFFFFFFFF;

    readonly byte[] data;
    readonly int sectorSize, miniSectorSize;
    readonly uint miniCutoff;
    readonly uint[] fat;
    readonly uint[] miniFat;
    readonly byte[] miniStream;
    readonly Dictionary<string, Entry> streams = new(StringComparer.OrdinalIgnoreCase);

    sealed record Entry(string Name, int Type, uint Left, uint Right, uint Child, uint Start, long Size);

    public static bool IsCfb(ReadOnlySpan<byte> head) =>
        head.Length >= 8 && head[..8].SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

    public Cfb(byte[] data)
    {
        this.data = data;
        if (!IsCfb(data)) throw new InvalidDataException("not a compound file");
        sectorSize = 1 << U16(0x1E);
        miniSectorSize = 1 << U16(0x20);
        if (sectorSize is not (512 or 4096) || miniSectorSize != 64) throw new InvalidDataException("bad sector size");
        miniCutoff = U32(0x38);

        // FAT sector list: 109 entries in the header, then the DIFAT chain.
        var fatSectors = new List<uint>();
        for (int i = 0; i < 109; i++) { uint s = U32(0x4C + i * 4); if (s < 0xFFFFFFFA) fatSectors.Add(s); }
        uint difat = U32(0x44);
        int per = sectorSize / 4 - 1;
        for (int guard = 0; difat < 0xFFFFFFFA && guard < 100000; guard++)
        {
            int off = Offset(difat);
            for (int i = 0; i < per; i++) { uint s = U32(off + i * 4); if (s < 0xFFFFFFFA) fatSectors.Add(s); }
            difat = U32(off + per * 4);
        }
        var fatList = new List<uint>(fatSectors.Count * sectorSize / 4);
        foreach (var s in fatSectors)
        {
            int off = Offset(s);
            for (int i = 0; i < sectorSize / 4; i++) fatList.Add(U32(off + i * 4));
        }
        fat = [.. fatList];

        // Directory.
        var dirBytes = ReadChain(U32(0x30), long.MaxValue);
        var entries = new List<Entry>();
        for (int off = 0; off + 128 <= dirBytes.Length; off += 128)
        {
            int nameLen = BitConverter.ToUInt16(dirBytes, off + 64);
            string name = nameLen >= 2 ? Encoding.Unicode.GetString(dirBytes, off, Math.Min(64, nameLen) - 2) : "";
            long size = sectorSize == 512 ? BitConverter.ToUInt32(dirBytes, off + 120) : BitConverter.ToInt64(dirBytes, off + 120);
            entries.Add(new(name, dirBytes[off + 66], BitConverter.ToUInt32(dirBytes, off + 68), BitConverter.ToUInt32(dirBytes, off + 72),
                BitConverter.ToUInt32(dirBytes, off + 76), BitConverter.ToUInt32(dirBytes, off + 116), size));
        }
        if (entries.Count == 0 || entries[0].Type != 5) throw new InvalidDataException("no root entry");

        var root = entries[0];
        miniStream = ReadChain(root.Start, root.Size);
        var mf = ReadChain(U32(0x3C), (long)U32(0x40) * sectorSize);
        miniFat = new uint[mf.Length / 4];
        for (int i = 0; i < miniFat.Length; i++) miniFat[i] = BitConverter.ToUInt32(mf, i * 4);

        Walk(entries, root.Child, "", 0);
    }

    void Walk(List<Entry> entries, uint index, string prefix, int depth)
    {
        // Siblings form a red-black tree: visit it without recursion on the sibling links (they can be long).
        var stack = new Stack<uint>();
        var seen = new HashSet<uint>();
        stack.Push(index);
        while (stack.Count > 0)
        {
            uint i = stack.Pop();
            if (i == NoStream || i >= entries.Count || !seen.Add(i) || depth > 32) continue;
            var e = entries[(int)i];
            stack.Push(e.Left);
            stack.Push(e.Right);
            string path = prefix + e.Name;
            if (e.Type == 2) streams[path] = e;
            else if (e.Type == 1) Walk(entries, e.Child, path + "/", depth + 1);
        }
    }

    public bool Has(string path) => streams.ContainsKey(path);

    public IEnumerable<string> Names => streams.Keys;

    public byte[]? Read(string path)
    {
        if (!streams.TryGetValue(path, out var e)) return null;
        if (e.Size < miniCutoff)
        {
            var result = new byte[e.Size];
            uint s = e.Start;
            for (long pos = 0; pos < e.Size && s < 0xFFFFFFFA && s < miniFat.Length; s = miniFat[s])
            {
                int off = (int)s * miniSectorSize;
                int n = (int)Math.Min(miniSectorSize, e.Size - pos);
                if (off + n > miniStream.Length) throw new InvalidDataException("mini stream out of range");
                Buffer.BlockCopy(miniStream, off, result, (int)pos, n);
                pos += n;
            }
            return result;
        }
        return ReadChain(e.Start, e.Size);
    }

    byte[] ReadChain(uint start, long size)
    {
        using var ms = new MemoryStream();
        int guard = 0;
        for (uint s = start; s != EndOfChain && s != FreeSect && s < fat.Length && ms.Length < size; s = fat[s])
        {
            if (++guard > fat.Length) throw new InvalidDataException("FAT loop");
            int off = Offset(s);
            int n = (int)Math.Min(sectorSize, Math.Min(size - ms.Length, data.Length - off));
            if (n <= 0) break;
            ms.Write(data, off, n);
        }
        return ms.ToArray();
    }

    int Offset(uint sector)
    {
        long off = (sector + 1L) * sectorSize;
        if (off >= data.Length) throw new InvalidDataException("sector out of range");
        return (int)off;
    }

    ushort U16(int off) => BitConverter.ToUInt16(data, off);
    uint U32(int off) => BitConverter.ToUInt32(data, off);
}
