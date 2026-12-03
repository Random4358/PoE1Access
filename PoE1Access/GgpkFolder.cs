using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PoE1Access;

/// <summary>
/// The files of one folder inside the game's Content.ggpk, where the Korean client keeps what
/// Steam's has as loose files. Opened read-only and shared with the running game. A record is its
/// length (4 bytes), its tag (4) and its contents: "GGPK", at the start, points to the root folder;
/// "PDIR" lists a folder's entries (a name hash, 4 bytes, and the record's position, 8); "FILE"
/// ends with the file. The last two have a 32-byte hash and then their name. Checked 3 Dec 2026
/// on version 3.
/// </summary>
internal sealed class GgpkFolder : IDisposable
{
    private readonly FileStream _file;
    private readonly BinaryReader _read;
    private readonly Dictionary<string, (long At, int Length)> _files = new Dictionary<string, (long, int)>(StringComparer.OrdinalIgnoreCase);

    public int Count => _files.Count;

    /// <summary>Throws when the file, or the folder in it, cannot be read.</summary>
    public GgpkFolder(string ggpk, params string[] folders)
    {
        _file = new FileStream(ggpk, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 512);
        _read = new BinaryReader(_file);
        try
        {
            _read.ReadInt32();
            if (Tag() != "GGPK") throw new InvalidDataException("not a GGPK file");
            int version = _read.ReadInt32();
            if (version != 3) throw new InvalidDataException("GGPK version " + version);
            // The root folder and the free space, in either order.
            long a = _read.ReadInt64(), b = _read.ReadInt64();
            long[] entries = Folder(a, out _) ?? Folder(b, out _) ?? throw new InvalidDataException("no root folder");
            foreach (string name in folders)
                entries = Inside(entries, name) ?? throw new InvalidDataException("no folder " + name);
            foreach (long at in entries) AddFile(at);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>The file's contents, or null if the folder does not have it.</summary>
    public byte[] Read(string name)
    {
        if (!_files.TryGetValue(name, out var f)) return null;
        _file.Position = f.At;
        byte[] bytes = _read.ReadBytes(f.Length);
        return bytes.Length == f.Length ? bytes : null;
    }

    private long[] Inside(long[] entries, string wanted)
    {
        foreach (long at in entries)
        {
            long[] inner = Folder(at, out string name);
            if (inner != null && name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) return inner;
        }
        return null;
    }

    // The positions of a folder's entries, or null when the record is not a folder.
    private long[] Folder(long at, out string name)
    {
        name = "";
        _file.Position = at;
        _read.ReadInt32();
        if (Tag() != "PDIR") return null;
        int nameLength = _read.ReadInt32(), count = _read.ReadInt32();
        name = Name(nameLength);
        var entries = new long[count];
        for (int i = 0; i < count; i++)
        {
            _read.ReadUInt32();
            entries[i] = _read.ReadInt64();
        }
        return entries;
    }

    private void AddFile(long at)
    {
        _file.Position = at;
        int length = _read.ReadInt32();
        if (Tag() != "FILE") return;
        string name = Name(_read.ReadInt32());
        _files[name] = (_file.Position, (int)(at + length - _file.Position));
    }

    private string Tag() => Encoding.ASCII.GetString(_read.ReadBytes(4));

    private string Name(int length)
    {
        _file.Position += 32;
        return Encoding.Unicode.GetString(_read.ReadBytes(length * 2)).TrimEnd('\0');
    }

    public void Dispose() => _file.Dispose();
}
