using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using STATSTG = System.Runtime.InteropServices.ComTypes.STATSTG;

namespace RvtParamSwapper.Core.Binary
{
    public sealed class OleStreamInfo
    {
        public string Path { get; set; } = string.Empty;
        public long Size { get; set; }
    }

    public sealed class OleContainerSummary
    {
        public string FilePath { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public List<OleStreamInfo> Streams { get; set; } = new List<OleStreamInfo>();
        public BasicFileInfoData? BasicFileInfo { get; set; }
    }

    /// <summary>
    /// Native Windows OLE2 / MS-CFB stream reader and transactional writer via ole32.dll StgOpenStorageEx.
    /// Never mutates the original source .rvt/.rte/.rfa file in-place.
    /// </summary>
    public static class OleStreamManager
    {
        private const int WriteChunkSize = 65536;

        private const uint StgmRead = 0x00000000;
        private const uint StgmReadWrite = 0x00000002;
        private const uint StgmCreate = 0x00001000;
        private const uint StgmShareDenyWrite = 0x00000020;
        private const uint StgmShareDenyNone = 0x00000040;
        private const uint StgmShareExclusive = 0x00000010;
        private const uint StgmTransacted = 0x00010000;
        private const uint StgfMtStorage = 0;
        private const uint StgfMtDocfile = 5;
        private const int StgcDefault = 0;
        private const int StgEShareViolation = unchecked((int)0x80030020);
        private const int StgELockViolation = unchecked((int)0x80030021);

        private static readonly Guid IidIStorage = new Guid("0000000B-0000-0000-C000-000000000046");

        private const int StgtyStorage = 1;
        private const int StgtyStream = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct STGOPTIONS
        {
            public ushort usVersion;
            public ushort reserved;
            public uint ulSectorSize;
            public IntPtr pwcsTemplateFile;
        }

        [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int StgOpenStorageEx(
            string pwcsName,
            uint grfMode,
            uint stgfmt,
            uint grfAttrs,
            IntPtr pStgOptions,
            IntPtr pSecurityDescriptor,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppObjectOpen);

        [DllImport("ole32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int StgCreateStorageEx(
            string pwcsName,
            uint grfMode,
            uint stgfmt,
            uint grfAttrs,
            IntPtr pStgOptions,
            IntPtr pSecurityDescriptor,
            [In] ref Guid riid,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppObjectOpen);

        [ComImport]
        [Guid("0000000B-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IStorage
        {
            [PreserveSig]
            int CreateStream(string pwcsName, uint grfMode, uint reserved1, uint reserved2, out IStream ppstm);

            [PreserveSig]
            int OpenStream(string pwcsName, IntPtr reserved1, uint grfMode, uint reserved2, out IStream ppstm);

            [PreserveSig]
            int CreateStorage(string pwcsName, uint grfMode, uint reserved1, uint reserved2, out IStorage ppstg);

            [PreserveSig]
            int OpenStorage(string pwcsName, IStorage? pstgPriority, uint grfMode, IntPtr snbExclude, uint reserved, out IStorage ppstg);

            [PreserveSig]
            int CopyTo(uint ciidExclude, IntPtr rgiidExclude, IntPtr snbExclude, IStorage pstgDest);

            [PreserveSig]
            int MoveElementTo(string pwcsName, IStorage pstgDest, string pwcsNewName, uint grfFlags);

            [PreserveSig]
            int Commit(uint grfCommitFlags);

            [PreserveSig]
            int Revert();

            [PreserveSig]
            int EnumElements(uint reserved1, IntPtr reserved2, uint reserved3, out IEnumSTATSTG ppenum);

            [PreserveSig]
            int DestroyElement(string pwcsName);

            [PreserveSig]
            int RenameElement(string pwcsOldName, string pwcsNewName);

            [PreserveSig]
            int SetElementTimes(string pwcsName, IntPtr pctime, IntPtr patime, IntPtr pmtime);

            [PreserveSig]
            int SetClass(ref Guid clsid);

            [PreserveSig]
            int SetStateBits(uint grfStateBits, uint grfMask);

            [PreserveSig]
            int Stat(out STATSTG pstatstg, uint grfStatFlag);
        }

        [ComImport]
        [Guid("0000000D-0000-0000-C000-000000000046")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IEnumSTATSTG
        {
            [PreserveSig]
            int Next(
                uint celt,
                [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] STATSTG[] rgelt,
                out uint pceltFetched);

            [PreserveSig]
            int Skip(uint celt);

            [PreserveSig]
            int Reset();

            [PreserveSig]
            int Clone(out IEnumSTATSTG ppenum);
        }

        public static OleContainerSummary InspectContainer(string rvtPath)
        {
            if (string.IsNullOrWhiteSpace(rvtPath)) throw new ArgumentException("RVT path must not be empty.", nameof(rvtPath));
            if (!File.Exists(rvtPath)) throw new FileNotFoundException($"RVT file not found: {rvtPath}", rvtPath);

            var fileInfo = new FileInfo(rvtPath);
            var streams = new List<OleStreamInfo>();
            BasicFileInfoData? basicInfo = null;

            IStorage root = OpenStorageReadOnly(rvtPath);
            try
            {
                EnumerateStreamsRecursive(root, string.Empty, streams);
                streams.Sort((a, b) => string.CompareOrdinal(a.Path, b.Path));

                var bfEntry = streams.FirstOrDefault(s => string.Equals(s.Path, "BasicFileInfo", StringComparison.Ordinal));
                if (bfEntry != null)
                {
                    byte[] bfBytes = ReadStreamFromStorage(root, "BasicFileInfo");
                    basicInfo = BasicFileInfoParser.Parse(bfBytes);
                }
            }
            finally
            {
                ReleaseCom(root);
            }

            return new OleContainerSummary
            {
                FilePath = rvtPath,
                FileSize = fileInfo.Length,
                Streams = streams,
                BasicFileInfo = basicInfo
            };
        }

        public static byte[] ReadStream(string rvtPath, string streamPath)
        {
            if (string.IsNullOrWhiteSpace(rvtPath)) throw new ArgumentException("RVT path must not be empty.", nameof(rvtPath));
            if (!File.Exists(rvtPath)) throw new FileNotFoundException($"RVT file not found: {rvtPath}", rvtPath);

            IStorage root = OpenStorageReadOnly(rvtPath);
            try
            {
                return ReadStreamFromStorage(root, streamPath);
            }
            finally
            {
                ReleaseCom(root);
            }
        }

        /// <summary>
        /// Open the OLE2 container once and process streams sequentially without holding all raw bytes in RAM.
        /// </summary>
        public static void ForEachStreamReadOnly(
            string rvtPath,
            IEnumerable<string> streamPaths,
            Action<string, byte[]> visitor)
        {
            if (visitor == null) throw new ArgumentNullException(nameof(visitor));
            if (!File.Exists(rvtPath)) throw new FileNotFoundException($"RVT file not found: {rvtPath}", rvtPath);

            IStorage root = OpenStorageReadOnly(rvtPath);
            try
            {
                foreach (var sp in streamPaths)
                {
                    byte[] raw = ReadStreamFromStorage(root, sp);
                    visitor(sp, raw);
                }
            }
            finally
            {
                ReleaseCom(root);
            }
        }

        /// <summary>
        /// Copy <paramref name="srcRvtPath"/> to a temp sibling and overwrite <paramref name="modifiedStreams"/>
        /// using transacted OLE2 StgOpenStorageEx, then atomically replace <paramref name="dstRvtPath"/>.
        /// Never mutates <paramref name="srcRvtPath"/> in-place.
        /// </summary>
        public static string RewriteStreamsToCopy(
            string srcRvtPath,
            string dstRvtPath,
            IReadOnlyDictionary<string, byte[]> modifiedStreams)
        {
            if (string.IsNullOrWhiteSpace(srcRvtPath)) throw new ArgumentException("Source RVT path must not be empty.", nameof(srcRvtPath));
            if (string.IsNullOrWhiteSpace(dstRvtPath)) throw new ArgumentException("Destination RVT path must not be empty.", nameof(dstRvtPath));
            if (modifiedStreams == null) throw new ArgumentNullException(nameof(modifiedStreams));

            string fullSrc = Path.GetFullPath(srcRvtPath);
            string fullDst = Path.GetFullPath(dstRvtPath);
            if (!File.Exists(fullSrc))
            {
                throw new FileNotFoundException($"Source RVT file not found: {fullSrc}", fullSrc);
            }
            if (string.Equals(fullSrc, fullDst, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Refusing in-place mutation: source and destination resolve to {fullSrc}");
            }

            string dstDir = Path.GetDirectoryName(fullDst) ?? Directory.GetCurrentDirectory();
            Directory.CreateDirectory(dstDir);
            string dstStem = Path.GetFileNameWithoutExtension(fullDst);
            string runId = Guid.NewGuid().ToString("N");
            string tmpStagedPath = Path.Combine(dstDir, $".{dstStem}_{runId}_staged.tmp");
            string tmpCompactedPath = Path.Combine(dstDir, $".{dstStem}_{runId}_compact.tmp");

            try
            {
                File.Copy(fullSrc, tmpStagedPath, overwrite: true);
                string readyPath = tmpStagedPath;

                if (modifiedStreams.Count > 0)
                {
                    WriteStreamsInPlaceOnStagedCopy(tmpStagedPath, modifiedStreams);

                    // Compact the transacted container into a fresh MS-CFB docfile so dead FREE sectors,
                    // trailing FirstDirSector, and 2x FAT bloat are eliminated (matching Revit SaveToStorage).
                    uint sectorSize = ReadCfbSectorSize(fullSrc);
                    CompactContainerCopy(tmpStagedPath, tmpCompactedPath, sectorSize);
                    File.Delete(tmpStagedPath);
                    readyPath = tmpCompactedPath;
                }

                if (File.Exists(fullDst))
                {
                    File.Delete(fullDst);
                }
                File.Move(readyPath, fullDst);
                return fullDst;
            }
            catch
            {
                foreach (string p in new[] { tmpStagedPath, tmpCompactedPath })
                {
                    try
                    {
                        if (File.Exists(p))
                        {
                            File.Delete(p);
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup
                    }
                }
                throw;
            }
        }

        public static (uint SectorSize, uint NumFatSectors, uint FirstDirectorySector, int FreeSectorsCount, int TotalDataSectors) InspectCfbLayout(string rvtPath)
        {
            if (string.IsNullOrWhiteSpace(rvtPath)) throw new ArgumentException("RVT path must not be empty.", nameof(rvtPath));
            if (!File.Exists(rvtPath)) throw new FileNotFoundException($"RVT file not found: {rvtPath}", rvtPath);

            using var fs = new FileStream(rvtPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length < 512)
            {
                throw new InvalidDataException($"File '{rvtPath}' is too small to be a valid OLE2 CFB container.");
            }

            byte[] hdr = new byte[512];
            int read = ReadExact(fs, hdr, 0, 512);
            if (read < 512)
            {
                throw new EndOfStreamException($"Incomplete CFB header in '{rvtPath}'.");
            }

            ushort sectorShift = (ushort)(hdr[30] | (hdr[31] << 8));
            uint sectorSize = sectorShift == 9 ? 512u : 4096u;
            uint numFatSectors = ReadUInt32LE(hdr, 44);
            uint firstDirSector = ReadUInt32LE(hdr, 48);

            int headerSkip = sectorSize == 4096u ? 4096 : 512;
            int totalDataSectors = fs.Length > headerSkip ? (int)((fs.Length - headerSkip) / sectorSize) : 0;

            var difatSectors = new List<uint>();
            for (int i = 0; i < 109; i++)
            {
                uint sec = ReadUInt32LE(hdr, 76 + i * 4);
                if (sec != 0xFFFFFFFFu)
                {
                    difatSectors.Add(sec);
                }
            }

            uint nextDifat = ReadUInt32LE(hdr, 68);
            uint numDifat = ReadUInt32LE(hdr, 72);
            byte[] secBuf = new byte[sectorSize];
            uint difatCount = 0;
            while (nextDifat < 0xFFFFFFFAu && difatCount < numDifat)
            {
                long off = headerSkip + (long)nextDifat * sectorSize;
                if (off + sectorSize > fs.Length) break;
                fs.Seek(off, SeekOrigin.Begin);
                if (ReadExact(fs, secBuf, 0, (int)sectorSize) < (int)sectorSize) break;
                int entriesPerDifat = (int)(sectorSize / 4) - 1;
                for (int i = 0; i < entriesPerDifat; i++)
                {
                    uint sec = ReadUInt32LE(secBuf, i * 4);
                    if (sec != 0xFFFFFFFFu)
                    {
                        difatSectors.Add(sec);
                    }
                }
                nextDifat = ReadUInt32LE(secBuf, entriesPerDifat * 4);
                difatCount++;
            }

            int freeCount = 0;
            int entriesPerFat = (int)(sectorSize / 4);
            int fatIdx = 0;
            foreach (uint fatSec in difatSectors)
            {
                long off = headerSkip + (long)fatSec * sectorSize;
                if (off + sectorSize > fs.Length) break;
                fs.Seek(off, SeekOrigin.Begin);
                if (ReadExact(fs, secBuf, 0, (int)sectorSize) < (int)sectorSize) break;
                for (int i = 0; i < entriesPerFat; i++)
                {
                    if (fatIdx >= totalDataSectors) break;
                    if (ReadUInt32LE(secBuf, i * 4) == 0xFFFFFFFFu)
                    {
                        freeCount++;
                    }
                    fatIdx++;
                }
            }

            return (sectorSize, numFatSectors, firstDirSector, freeCount, totalDataSectors);
        }

        private static uint ReadCfbSectorSize(string containerPath)
        {
            using var fs = new FileStream(containerPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            byte[] hdr = new byte[32];
            if (ReadExact(fs, hdr, 0, 32) < 32)
            {
                return 4096u;
            }
            ushort sectorShift = (ushort)(hdr[30] | (hdr[31] << 8));
            return sectorShift == 9 ? 512u : 4096u;
        }

        private static void CompactContainerCopy(string srcPath, string dstPath, uint sectorSize)
        {
            const uint srcMode = StgmRead | StgmShareExclusive;
            const uint dstMode = StgmCreate | StgmReadWrite | StgmShareExclusive;

            Guid iid = IidIStorage;
            int srcHr = StgOpenStorageEx(srcPath, srcMode, StgfMtDocfile, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out object? srcObj);
            if (srcHr != 0 || srcObj is not IStorage srcRoot)
            {
                throw new IOException(
                    $"Failed to open staged OLE2 container '{srcPath}' for compaction (HRESULT=0x{srcHr:X8}).",
                    srcHr != 0 ? Marshal.GetExceptionForHR(srcHr) : null);
            }

            IStorage? dstRoot = null;
            IntPtr optsPtr = IntPtr.Zero;
            try
            {
                if (sectorSize >= 4096u)
                {
                    var opts = new STGOPTIONS
                    {
                        usVersion = 1,
                        reserved = 0,
                        ulSectorSize = sectorSize,
                        pwcsTemplateFile = IntPtr.Zero
                    };
                    optsPtr = Marshal.AllocHGlobal(Marshal.SizeOf<STGOPTIONS>());
                    Marshal.StructureToPtr(opts, optsPtr, false);
                }

                int dstHr = StgCreateStorageEx(dstPath, dstMode, StgfMtDocfile, 0, optsPtr, IntPtr.Zero, ref iid, out object? dstObj);
                if (dstHr != 0 || dstObj is not IStorage createdRoot)
                {
                    throw new IOException(
                        $"Failed to create compacted OLE2 container '{dstPath}' (HRESULT=0x{dstHr:X8}).",
                        dstHr != 0 ? Marshal.GetExceptionForHR(dstHr) : null);
                }
                dstRoot = createdRoot;

                int copyHr = srcRoot.CopyTo(0, IntPtr.Zero, IntPtr.Zero, dstRoot);
                if (copyHr != 0)
                {
                    Marshal.ThrowExceptionForHR(copyHr);
                }

                srcRoot.Stat(out STATSTG srcStat, 1 /* STATFLAG_NONAME */);
                if (srcStat.clsid != Guid.Empty)
                {
                    Guid clsid = srcStat.clsid;
                    dstRoot.SetClass(ref clsid);
                }

                int commitHr = dstRoot.Commit(StgcDefault);
                if (commitHr != 0)
                {
                    Marshal.ThrowExceptionForHR(commitHr);
                }
            }
            finally
            {
                if (optsPtr != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(optsPtr);
                }
                ReleaseCom(dstRoot);
                ReleaseCom(srcRoot);
            }
        }

        private static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = stream.Read(buffer, offset + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        private static uint ReadUInt32LE(byte[] buf, int off) =>
            (uint)(buf[off] | (buf[off + 1] << 8) | (buf[off + 2] << 16) | (buf[off + 3] << 24));

        private static void WriteStreamsInPlaceOnStagedCopy(string containerPath, IReadOnlyDictionary<string, byte[]> modifiedStreams)
        {
            const uint rootMode = StgmReadWrite | StgmShareExclusive | StgmTransacted;
            const uint subMode = StgmReadWrite | StgmShareExclusive | StgmTransacted;
            const uint streamMode = StgmReadWrite | StgmShareExclusive;

            Guid iid = IidIStorage;
            int hr = StgOpenStorageEx(containerPath, rootMode, StgfMtStorage, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out object? rootObj);
            if (hr != 0 || rootObj is not IStorage rootStg)
            {
                throw new IOException(
                    $"Failed to open OLE2 container '{containerPath}' via StgOpenStorageEx (HRESULT=0x{hr:X8}).",
                    hr != 0 ? Marshal.GetExceptionForHR(hr) : null);
            }

            var storageCache = new Dictionary<string, IStorage>(StringComparer.Ordinal)
            {
                [string.Empty] = rootStg
            };

            try
            {
                foreach (var kvp in modifiedStreams)
                {
                    string[] parts = SplitStreamPath(kvp.Key);
                    string parentKey = string.Empty;
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        string nextKey = parentKey.Length == 0 ? parts[i] : $"{parentKey}/{parts[i]}";
                        if (!storageCache.ContainsKey(nextKey))
                        {
                            IStorage parentStg = storageCache[parentKey];
                            int subHr = parentStg.OpenStorage(parts[i], null, subMode, IntPtr.Zero, 0, out IStorage subStg);
                            if (subHr != 0 || subStg == null)
                            {
                                throw new KeyNotFoundException(
                                    $"Storage '{nextKey}' not found or could not be opened in '{containerPath}' (HRESULT=0x{subHr:X8}).");
                            }
                            storageCache[nextKey] = subStg;
                        }
                        parentKey = nextKey;
                    }

                    IStorage targetParent = storageCache[parentKey];
                    string streamName = parts[parts.Length - 1];
                    int stHr = targetParent.OpenStream(streamName, IntPtr.Zero, streamMode, 0, out IStream stream);
                    if (stHr != 0 || stream == null)
                    {
                        throw new KeyNotFoundException(
                            $"Stream '{kvp.Key}' not found or could not be opened in '{containerPath}' (HRESULT=0x{stHr:X8}).");
                    }

                    try
                    {
                        stream.Seek(0, 0 /* STREAM_SEEK_SET */, IntPtr.Zero);
                        stream.SetSize(0);

                        byte[] payload = kvp.Value ?? Array.Empty<byte>();
                        if (payload.Length > 0)
                        {
                            byte[] chunk = new byte[Math.Min(WriteChunkSize, payload.Length)];
                            IntPtr writtenPtr = Marshal.AllocHGlobal(sizeof(int));
                            try
                            {
                                int offset = 0;
                                while (offset < payload.Length)
                                {
                                    int toWrite = Math.Min(WriteChunkSize, payload.Length - offset);
                                    Buffer.BlockCopy(payload, offset, chunk, 0, toWrite);
                                    Marshal.WriteInt32(writtenPtr, 0);
                                    stream.Write(chunk, toWrite, writtenPtr);
                                    int actualWritten = Marshal.ReadInt32(writtenPtr);
                                    if (actualWritten != toWrite)
                                    {
                                        throw new IOException(
                                            $"Short write on OLE2 stream '{kvp.Key}': wrote {actualWritten} of {toWrite} bytes.");
                                    }
                                    offset += toWrite;
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(writtenPtr);
                            }
                        }

                        stream.Commit(StgcDefault);
                    }
                    finally
                    {
                        ReleaseCom(stream);
                    }
                }

                // Commit storages bottom-up (deepest sub-storages first, root last)
                foreach (var key in storageCache.Keys.OrderByDescending(CountDepth))
                {
                    int commitHr = storageCache[key].Commit(StgcDefault);
                    if (commitHr != 0)
                    {
                        Marshal.ThrowExceptionForHR(commitHr);
                    }
                }
            }
            finally
            {
                foreach (var key in storageCache.Keys.OrderByDescending(CountDepth))
                {
                    ReleaseCom(storageCache[key]);
                }
                storageCache.Clear();
            }
        }

        private static IStorage OpenStorageReadOnly(string rvtPath)
        {
            const uint readMode = StgmRead | StgmShareDenyWrite;
            Guid iid = IidIStorage;
            int hr = StgOpenStorageEx(rvtPath, readMode, StgfMtStorage, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out object? obj);
            if (hr == StgEShareViolation || hr == StgELockViolation)
            {
                // Fallback for files held by background sync/preview (e.g. GoogleDriveFS or Revit read handle)
                const uint transactedReadMode = StgmRead | StgmTransacted | StgmShareDenyNone;
                hr = StgOpenStorageEx(rvtPath, transactedReadMode, StgfMtStorage, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out obj);
            }
            if (hr != 0 || obj is not IStorage stg)
            {
                throw new IOException(
                    $"Failed to open OLE2 container '{rvtPath}' in read-only mode (HRESULT=0x{hr:X8}).",
                    hr != 0 ? Marshal.GetExceptionForHR(hr) : null);
            }
            return stg;
        }

        private static byte[] ReadStreamFromStorage(IStorage root, string streamPath)
        {
            string[] parts = SplitStreamPath(streamPath);
            const uint readStreamMode = StgmRead | StgmShareExclusive;
            const uint readStorageMode = StgmRead | StgmShareExclusive;

            var openedStorages = new List<IStorage>();
            IStorage current = root;
            try
            {
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    int subHr = current.OpenStorage(parts[i], null, readStorageMode, IntPtr.Zero, 0, out IStorage sub);
                    if (subHr != 0 || sub == null)
                    {
                        throw new KeyNotFoundException($"Storage '{parts[i]}' not found in path '{streamPath}' (HRESULT=0x{subHr:X8}).");
                    }
                    openedStorages.Add(sub);
                    current = sub;
                }

                int stHr = current.OpenStream(parts[parts.Length - 1], IntPtr.Zero, readStreamMode, 0, out IStream stream);
                if (stHr != 0 || stream == null)
                {
                    throw new KeyNotFoundException($"Stream '{streamPath}' does not exist in container (HRESULT=0x{stHr:X8}).");
                }

                try
                {
                    stream.Stat(out STATSTG stat, 1 /* STATFLAG_NONAME */);
                    long sizeLong = stat.cbSize;
                    if (sizeLong <= 0)
                    {
                        return Array.Empty<byte>();
                    }
                    if (sizeLong > int.MaxValue)
                    {
                        throw new IOException($"Stream '{streamPath}' exceeds 2 GB ({sizeLong} bytes).");
                    }

                    int size = (int)sizeLong;
                    byte[] result = new byte[size];
                    byte[] chunk = new byte[Math.Min(WriteChunkSize, size)];
                    IntPtr readPtr = Marshal.AllocHGlobal(sizeof(int));
                    try
                    {
                        int offset = 0;
                        while (offset < size)
                        {
                            int toRead = Math.Min(chunk.Length, size - offset);
                            Marshal.WriteInt32(readPtr, 0);
                            stream.Read(chunk, toRead, readPtr);
                            int actualRead = Marshal.ReadInt32(readPtr);
                            if (actualRead <= 0)
                            {
                                break;
                            }
                            Buffer.BlockCopy(chunk, 0, result, offset, actualRead);
                            offset += actualRead;
                        }
                        if (offset != size)
                        {
                            Array.Resize(ref result, offset);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(readPtr);
                    }
                    return result;
                }
                finally
                {
                    ReleaseCom(stream);
                }
            }
            finally
            {
                for (int i = openedStorages.Count - 1; i >= 0; i--)
                {
                    ReleaseCom(openedStorages[i]);
                }
            }
        }

        private static void EnumerateStreamsRecursive(IStorage storage, string prefix, List<OleStreamInfo> results)
        {
            int enumHr = storage.EnumElements(0, IntPtr.Zero, 0, out IEnumSTATSTG enumStat);
            if (enumHr != 0 || enumStat == null)
            {
                Marshal.ThrowExceptionForHR(enumHr);
                return;
            }

            const uint subStorageMode = StgmRead | StgmShareExclusive;
            try
            {
                STATSTG[] items = new STATSTG[1];
                while (enumStat.Next(1, items, out uint fetched) == 0 && fetched == 1)
                {
                    STATSTG item = items[0];
                    string name = item.pwcsName ?? string.Empty;
                    string fullPath = prefix.Length == 0 ? name : $"{prefix}/{name}";

                    if (item.type == StgtyStream)
                    {
                        results.Add(new OleStreamInfo
                        {
                            Path = fullPath,
                            Size = item.cbSize
                        });
                    }
                    else if (item.type == StgtyStorage)
                    {
                        int subHr = storage.OpenStorage(name, null, subStorageMode, IntPtr.Zero, 0, out IStorage sub);
                        if (subHr == 0 && sub != null)
                        {
                            try
                            {
                                EnumerateStreamsRecursive(sub, fullPath, results);
                            }
                            finally
                            {
                                ReleaseCom(sub);
                            }
                        }
                    }
                }
            }
            finally
            {
                ReleaseCom(enumStat);
            }
        }

        private static string[] SplitStreamPath(string streamPath)
        {
            if (string.IsNullOrWhiteSpace(streamPath))
            {
                throw new ArgumentException("Stream path must not be empty.", nameof(streamPath));
            }
            var parts = streamPath.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                throw new ArgumentException($"Invalid empty stream path: '{streamPath}'.", nameof(streamPath));
            }
            return parts;
        }

        private static int CountDepth(string key)
        {
            if (string.IsNullOrEmpty(key)) return 0;
            int count = 1;
            for (int i = 0; i < key.Length; i++)
            {
                if (key[i] == '/') count++;
            }
            return count;
        }

        private static void ReleaseCom(object? comObj)
        {
#if NET5_0_OR_GREATER
            if (!OperatingSystem.IsWindows()) return;
#endif
            if (comObj != null && Marshal.IsComObject(comObj))
            {
                try
                {
                    Marshal.FinalReleaseComObject(comObj);
                }
                catch
                {
                    // Ignore already-released RCW
                }
            }
        }
    }
}
