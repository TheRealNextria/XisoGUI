// XisoExtractor.cs — native C# port of the extract logic from extract-xiso
// (https://github.com/XboxDev/extract-xiso). Works on original Xbox (XGD1) and
// Xbox 360 (XGD2/XGD3) images, including full redump-style dumps.
//
// Portions of this code are derived from extract-xiso, copyright in@fishtank.com,
// used under its BSD-style license (see https://github.com/XboxDev/extract-xiso/blob/master/LICENSE.TXT).
// Provided without any warranty.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace XisoGUI
{
    public sealed class XisoException : Exception
    {
        public XisoException(string message) : base(message) { }
    }

    public sealed class XisoExtractor
    {
        // ---- Format constants (same as extract-xiso.c) ----
        private const int SectorSize = 2048;
        private const long HeaderOffset = 0x10000;
        private const int DwordSize = 4;
        private const ushort PadShort = 0xFFFF;
        private const byte AttrDirectory = 0x10;
        private const int CopyBufferSize = 0x00200000; // 2 MiB
        private static readonly byte[] HeaderMagic = Encoding.ASCII.GetBytes("MICROSOFT*XBOX*MEDIA");
        private const string SystemUpdateName = "$SystemUpdate";

        // Where the XDVDFS game partition starts inside the image, in the order extract-xiso tries them:
        //   0x00000000  plain/trimmed xiso (game partition only)
        //   0x0FD90000  Xbox 360 XGD2 full dump
        //   0x02080000  Xbox 360 XGD3 full dump
        //   0x18300000  original Xbox XGD1 full (redump) dump
        private static readonly (long Offset, string Name)[] Partitions =
        {
            (0x00000000, "XISO (trimmed)"),
            (0x0FD90000, "Xbox 360 (XGD2)"),
            (0x02080000, "Xbox 360 (XGD3)"),
            (0x18300000, "Xbox (XGD1)"),
        };

        // Filenames are stored as raw 8-bit bytes; Latin-1 maps every byte 1:1.
        private static readonly Encoding NameEncoding = Encoding.Latin1;

        public bool SkipSystemUpdate { get; set; } = true;
        public bool Verbose { get; set; }

        /// <summary>Log lines (called from the worker thread).</summary>
        public Action<string>? Log { get; set; }

        /// <summary>Progress in bytes: (done, total). Called from the worker thread.</summary>
        public Action<long, long>? Progress { get; set; }

        private int _warnings;

        private void Warn(string message)
        {
            _warnings++;
            Log?.Invoke("WARNING: " + message);
        }

        private sealed record Entry(string RelativePath, uint StartSector, uint Size, bool IsDirectory);

        private sealed class Node
        {
            public long Offset;      // byte offset of the entry, relative to directory start
            public ushort Left;      // in dwords
            public ushort Right;     // in dwords
            public uint StartSector;
            public uint Size;
            public byte Attributes;
            public string Name = "";
            public long EndOffset;   // byte offset right after the filename (relative)
        }

        public sealed class Result
        {
            public string ImageType { get; init; } = "";
            public int Files { get; init; }
            public int Directories { get; init; }
            public long Bytes { get; init; }
            /// <summary>Number of problems that did not stop extraction (e.g. truncated files).</summary>
            public int Warnings { get; init; }
        }

        /// <summary>
        /// Extract all files of <paramref name="isoPath"/> into <paramref name="outputDir"/>
        /// (equivalent to: extract-xiso [-s] -d outputDir isoPath).
        /// </summary>
        public Result Extract(string isoPath, string outputDir, CancellationToken ct)
        {
            using var iso = new FileStream(isoPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                                           bufferSize: 64 * 1024, FileOptions.SequentialScan);
            using var reader = new BinaryReader(iso, Encoding.ASCII, leaveOpen: true);

            var (partition, typeName, rootSector, rootSize) = ReadHeader(iso, reader, Path.GetFileName(isoPath));
            Log?.Invoke($"> Image type: {typeName}");

            _warnings = 0;
            var outRoot = Path.GetFullPath(outputDir);
            Directory.CreateDirectory(outRoot);

            // Pass 1: read the full directory tree, so we know the totals for the progress bar.
            var entries = new List<Entry>();
            if (rootSector != 0 || rootSize != 0)
            {
                ReadDirectory(iso, reader, partition, rootSector, rootSize, "", skipped: false,
                              entries, depth: 0, ct);
            }
            else
            {
                Log?.Invoke("> Image contains no files.");
            }

            long totalBytes = 0;
            int fileCount = 0, dirCount = 0;
            foreach (var e in entries)
            {
                if (e.IsDirectory) dirCount++;
                else { fileCount++; totalBytes += e.Size; }
            }
            Log?.Invoke($"> {fileCount} file(s), {dirCount} folder(s), {FormatBytes(totalBytes)}");
            EnsureFreeSpace(outRoot, totalBytes, fileCount);

            // Pass 2: create folders and copy files.
            var buffer = new byte[CopyBufferSize];
            long done = 0;
            Progress?.Invoke(0, totalBytes);

            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                var target = SafeCombine(outRoot, e.RelativePath);

                if (e.IsDirectory)
                {
                    Directory.CreateDirectory(target);
                    if (Verbose) Log?.Invoke($"creating {e.RelativePath}{Path.DirectorySeparatorChar}");
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (Verbose) Log?.Invoke($"extracting {e.RelativePath} ({e.Size:N0} bytes)");

                long position = partition + (long)e.StartSector * SectorSize;
                long remaining = e.Size;
                long written = 0;
                bool completed = false;

                try
                {
                    using (var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None,
                                                       bufferSize: 1, FileOptions.SequentialScan))
                    {
                        if (remaining > 0) output.SetLength(remaining);
                        iso.Position = position;

                        while (remaining > 0)
                        {
                            ct.ThrowIfCancellationRequested();
                            int want = (int)Math.Min(remaining, buffer.Length);
                            int read = iso.Read(buffer, 0, want);
                            if (read <= 0) break;
                            output.Write(buffer, 0, read);
                            remaining -= read;
                            written += read;
                            done += read;
                            Progress?.Invoke(done, totalBytes);
                        }

                        if (remaining > 0)
                        {
                            output.SetLength(written);
                            done += remaining; // keep the progress total consistent
                            Warn($"File {e.RelativePath} is truncated. Reported size: {e.Size:N0} bytes, read size: {written:N0} bytes!");
                        }
                    }
                    completed = true;
                }
                finally
                {
                    // Don't leave a half-written file behind when stopped or on error.
                    if (!completed)
                    {
                        try { File.Delete(target); } catch { }
                    }
                }
            }

            Progress?.Invoke(totalBytes, totalBytes);
            return new Result { ImageType = typeName, Files = fileCount, Directories = dirCount, Bytes = totalBytes, Warnings = _warnings };
        }

        /// <summary>Quick check of an image: its format name, or null if it isn't a readable Xbox ISO.</summary>
        public static string? DetectImageType(string isoPath)
        {
            try
            {
                using var iso = new FileStream(isoPath, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
                using var reader = new BinaryReader(iso, Encoding.ASCII, leaveOpen: true);
                return ReadHeader(iso, reader, Path.GetFileName(isoPath)).typeName;
            }
            catch
            {
                return null;
            }
        }

        // ---------------------------------------------------------------------------------------

        private static (long partition, string typeName, uint rootSector, uint rootSize)
            ReadHeader(FileStream iso, BinaryReader reader, string isoName)
        {
            var magic = new byte[HeaderMagic.Length];

            foreach (var (offset, name) in Partitions)
            {
                long headerPos = offset + HeaderOffset;
                if (headerPos + SectorSize > iso.Length) continue;

                iso.Position = headerPos;
                if (iso.Read(magic, 0, magic.Length) != magic.Length) continue;
                if (!magic.AsSpan().SequenceEqual(HeaderMagic)) continue;

                // Header layout: magic[20], root sector (u32), root size (u32), filetime (u64),
                // unused[0x7C8], magic[20] again.
                uint rootSector = reader.ReadUInt32();
                uint rootSize = reader.ReadUInt32();
                iso.Position += 8 + 0x7C8;
                if (iso.Read(magic, 0, magic.Length) != magic.Length || !magic.AsSpan().SequenceEqual(HeaderMagic))
                    throw new XisoException($"{isoName} appears to be corrupt (header tail mismatch).");

                return (offset, name, rootSector, rootSize);
            }

            throw new XisoException($"{isoName} does not appear to be a valid Xbox / Xbox 360 ISO image.");
        }

        /// <summary>
        /// Walk one XDVDFS directory table (a binary tree of entries, offsets in dwords) in order:
        /// left subtree, entry, right subtree. Mirrors traverse_xiso() in extract-xiso.c, including
        /// the sector-padding skip and the linked-list compatibility fix for old/odd images.
        /// </summary>
        private void ReadDirectory(FileStream iso, BinaryReader reader, long partition, uint dirSector, uint dirSize,
                                   string relPath, bool skipped, List<Entry> entries, int depth, CancellationToken ct)
        {
            if (depth > 64) throw new XisoException("Directory nesting is too deep; the image appears to be corrupt.");

            long dirStart = partition + (long)dirSector * SectorSize;
            long tableLimit = RoundUpToSector(Math.Max(dirSize, 1u));
            if (dirStart + tableLimit > iso.Length)
            {
                var where = relPath.Length == 0 ? "the root folder" : relPath;
                if (dirStart + 14 > iso.Length)
                {
                    Warn($"The folder table of {where} lies beyond the end of the image; its contents are missing (incomplete ISO?).");
                    return;
                }
                Warn($"The folder table of {where} is cut off at the end of the image; some entries may be missing.");
                tableLimit = iso.Length - dirStart;
            }

            bool llCompat = true;               // until we see a left child, treat as possible linked list
            var visited = new HashSet<long>();  // protects against loops in corrupt images
            var stack = new Stack<Node>();
            long? next = 0;

            while (true)
            {
                // Descend along left children.
                while (next.HasValue)
                {
                    ct.ThrowIfCancellationRequested();
                    var node = ReadNode(iso, reader, dirStart, next.Value, tableLimit, visited);
                    if (node == null) break;
                    stack.Push(node);
                    if (node.Left != 0)
                    {
                        llCompat = false;
                        next = (long)node.Left * DwordSize;
                    }
                    else next = null;
                }

                if (stack.Count == 0) break;
                var cur = stack.Pop();

                // Process the entry itself.
                var childRel = relPath.Length == 0 ? cur.Name : relPath + Path.DirectorySeparatorChar + cur.Name;
                if ((cur.Attributes & AttrDirectory) != 0)
                {
                    bool childSkipped = skipped || (SkipSystemUpdate && cur.Name.Contains(SystemUpdateName, StringComparison.Ordinal));
                    if (!childSkipped)
                        entries.Add(new Entry(childRel, cur.StartSector, 0, IsDirectory: true));

                    if (cur.Size > 0)
                        ReadDirectory(iso, reader, partition, cur.StartSector, cur.Size, childRel, childSkipped,
                                      entries, depth + 1, ct);
                }
                else
                {
                    bool fileSkipped = skipped || (SkipSystemUpdate && relPath.Contains(SystemUpdateName, StringComparison.Ordinal));
                    if (!fileSkipped)
                        entries.Add(new Entry(childRel, cur.StartSector, cur.Size, IsDirectory: false));
                }

                // Continue with the right subtree.
                if (cur.Right != 0)
                {
                    long r = cur.Right;
                    if (llCompat)
                    {
                        // Compatibility for images built as linked lists: never jump past the next sector.
                        long sector = cur.EndOffset / SectorSize;
                        if (r * DwordSize / SectorSize > sector)
                            r = sector * (SectorSize / DwordSize) + (SectorSize / DwordSize);
                    }
                    next = r * DwordSize;
                }
                else next = null;
            }
        }

        private static Node? ReadNode(FileStream iso, BinaryReader reader, long dirStart, long offset,
                                      long tableLimit, HashSet<long> visited)
        {
            bool skippedPadding = false;
            while (true)
            {
                if (offset < 0 || offset + 14 > tableLimit)
                {
                    if (offset == 0 || skippedPadding) return null; // empty table / padding ran to the end
                    throw new XisoException("Directory entry points outside its table; the image appears to be corrupt.");
                }
                if (!visited.Add(offset))
                    throw new XisoException("Loop detected in a directory table; the image appears to be corrupt.");

                iso.Position = dirStart + offset;
                ushort left = reader.ReadUInt16();

                if (left == PadShort)
                {
                    // 0xFFFF padding: an empty directory, or the rest of this sector is unused.
                    if (offset == 0) return null;
                    offset = offset + (SectorSize - offset % SectorSize);
                    skippedPadding = true;
                    continue;
                }

                var node = new Node
                {
                    Offset = offset,
                    Left = left,
                    Right = reader.ReadUInt16(),
                    StartSector = reader.ReadUInt32(),
                    Size = reader.ReadUInt32(),
                    Attributes = reader.ReadByte(),
                };
                int nameLen = reader.ReadByte();
                var nameBytes = reader.ReadBytes(nameLen);
                if (nameBytes.Length != nameLen)
                    throw new XisoException("Unexpected end of file while reading a directory entry.");

                node.Name = NameEncoding.GetString(nameBytes);
                node.EndOffset = offset + 14 + nameLen;

                // Same security check as extract-xiso, plus characters Windows can't store.
                if (nameLen == 0 || node.Name == "." || node.Name == ".." ||
                    node.Name.IndexOfAny(new[] { '/', '\\' }) >= 0)
                    throw new XisoException($"Filename '{node.Name}' contains invalid character(s), aborting.");
                if (node.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new XisoException($"Filename '{node.Name}' cannot be stored on Windows.");

                return node;
            }
        }

        private static void EnsureFreeSpace(string outRoot, long totalBytes, int fileCount)
        {
            DriveInfo drive;
            try
            {
                var root = Path.GetPathRoot(outRoot);
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return; // UNC/network: can't check reliably
                drive = new DriveInfo(root);
                if (!drive.IsReady) return;
            }
            catch { return; }

            // Allow for cluster slack: up to 4 KiB per file, plus 64 MiB headroom.
            long needed = totalBytes + fileCount * 4096L + 64L * 1024 * 1024;
            long available = drive.AvailableFreeSpace;
            if (available < needed)
                throw new XisoException(
                    $"Not enough free space on {drive.Name}: need about {FormatBytes(needed)}, only {FormatBytes(available)} available.");
        }

        private static string SafeCombine(string root, string relative)
        {
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new XisoException($"Refusing to write outside the output folder: {relative}");
            return full;
        }

        private static long RoundUpToSector(long size) => (size + SectorSize - 1) / SectorSize * SectorSize;

        public static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return u == 0 ? $"{bytes} B" : $"{v:0.##} {units[u]}";
        }
    }
}
