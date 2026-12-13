using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using CoreSweep.Core.Models;
using Microsoft.Win32.SafeHandles;

namespace CoreSweep.Core.Scanning;

/// <summary>
/// Direct raw NTFS Master File Table ($MFT) binary scanner.
/// Reads the $MFT in large sequential chunks via Win32 volume handles,
/// storing live records in fixed-size pages.
/// </summary>
public sealed class NtfsMftScanner
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint FILE_SHARE_DELETE = 0x00000004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_SEQUENTIAL_SCAN = 0x08000000;
    private const uint FSCTL_GET_NTFS_VOLUME_DATA = 0x00090064;

    private const uint FILE_RECORD_MAGIC = 0x454C4946; // "FILE"
    private const uint ATTR_STANDARD_INFO = 0x10;
    private const uint ATTR_FILE_NAME = 0x30;
    private const uint ATTR_DATA = 0x80;
    private const uint ATTR_REPARSE_POINT = 0xC0;
    private const uint ATTR_END = 0xFFFFFFFF;

    private const uint FILE_ATTR_REPARSE_POINT = 0x0400;
    private const uint FILE_ATTR_HIDDEN = 0x0002;
    private const uint FILE_ATTR_SYSTEM = 0x0004;
    private const uint FILE_ATTR_OFFLINE = 0x1000;
    private const uint FILE_ATTR_RECALL_ON_OPEN = 0x00040000;
    private const uint FILE_ATTR_RECALL_ON_DATA_ACCESS = 0x00400000;

    [StructLayout(LayoutKind.Sequential)]
    private struct NtfsVolumeDataBuffer
    {
        public long VolumeSerialNumber;
        public long NumberSectors;
        public long TotalClusters;
        public long FreeClusters;
        public long TotalReserved;
        public uint BytesPerSector;
        public uint BytesPerCluster;
        public uint BytesPerFileRecordSegment;
        public uint ClustersPerFileRecordSegment;
        public long MftValidDataLength;
        public long MftStartLcn;
        public long Mft2StartLcn;
        public long MftZoneStart;
        public long MftZoneEnd;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        SafeFileHandle hDevice,
        uint dwIoControlCode,
        IntPtr lpInBuffer,
        uint nInBufferSize,
        out NtfsVolumeDataBuffer lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFilePointerEx(
        SafeFileHandle hFile,
        long liDistanceToMove,
        out long lpNewFilePointer,
        uint dwMoveMethod);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(
        SafeFileHandle hFile,
        byte[] lpBuffer,
        uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead,
        IntPtr lpOverlapped);

    private struct ExtensionDataRecord
    {
        public ulong BaseRecordIndex;
        public long LogicalBytes;
        public long AllocatedBytes;
        public bool HasPrimaryData;
    }

    /// <summary>
    /// Decodes NTFS non-resident attribute data-run list bytes into (LCN, ClusterCount) extents.
    /// </summary>
    public static List<(long Lcn, long ClusterCount)> DecodeDataRuns(ReadOnlySpan<byte> data)
    {
        var runs = new List<(long Lcn, long ClusterCount)>();
        int pos = 0;
        long currentLcn = 0;

        while (pos < data.Length)
        {
            byte header = data[pos++];
            if (header == 0)
                break;

            int lengthSize = header & 0x0F;
            int offsetSize = (header >> 4) & 0x0F;

            if (lengthSize is 0 or > 8 || offsetSize > 8 || pos + lengthSize + offsetSize > data.Length)
                break;

            long runLength = ReadSignedOrUnsignedLittleEndian(data.Slice(pos, lengthSize), signed: false);
            pos += lengthSize;

            if (offsetSize == 0)
            {
                // Sparse run (no physical clusters allocated)
                continue;
            }

            long lcnDelta = ReadSignedOrUnsignedLittleEndian(data.Slice(pos, offsetSize), signed: true);
            pos += offsetSize;

            currentLcn += lcnDelta;
            if (runLength > 0 && currentLcn >= 0)
            {
                runs.Add((currentLcn, runLength));
            }
        }

        return runs;
    }

    private static long ReadSignedOrUnsignedLittleEndian(ReadOnlySpan<byte> bytes, bool signed)
    {
        long value = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            value |= ((long)bytes[i]) << (8 * i);
        }

        if (signed && bytes.Length > 0 && bytes.Length < 8 && (bytes[^1] & 0x80) != 0)
        {
            value |= -1L << (bytes.Length * 8);
        }

        return value;
    }

    /// <summary>
    /// Applies NTFS Update Sequence Array (USA) sector end fixups to a single FILE record buffer.
    /// </summary>
    public static bool ApplyUsaFixup(Span<byte> record, int bytesPerSector)
    {
        if (record.Length < 48 || bytesPerSector < 512)
            return false;

        ushort usaOffset = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(4, 2));
        ushort usaCount = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(6, 2));

        if ((usaCount - 1) * (long)bytesPerSector != record.Length || usaCount < 2 || usaOffset < 42 || usaOffset + usaCount * 2 > record.Length)
            return false;

        ushort expectedSeq = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(usaOffset, 2));
        for (int i = 1; i < usaCount; i++)
        {
            int sectorTail = i * bytesPerSector - 2;
            if (sectorTail + 2 > record.Length)
                break;

            ushort actualTail = BinaryPrimitives.ReadUInt16LittleEndian(record.Slice(sectorTail, 2));
            if (actualTail != expectedSeq)
                return false;

            record[sectorTail] = record[usaOffset + i * 2];
            record[sectorTail + 1] = record[usaOffset + i * 2 + 1];
        }

        return true;
    }

    /// <summary>
    /// Scans an NTFS drive directly from its $MFT. Throws UnauthorizedAccessException or IOException
    /// if raw volume access is denied or unsupported so caller can fall back to parallel Win32 scan.
    /// </summary>
    public ScannedVolumeTree ScanVolume(
        string driveLetter,
        string scanId,
        Action<ScanProgressEvent>? onProgress,
        CancellationToken ct)
    {
        char letter = char.ToUpperInvariant(driveLetter.Trim()[0]);
        string volumeDevice = $@"\\.\{letter}:";
        string rootPath = $@"{letter}:\";

        var sw = Stopwatch.StartNew();
        using SafeFileHandle handle = CreateFileW(
            volumeDevice,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_SEQUENTIAL_SCAN,
            IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 5)
                throw new UnauthorizedAccessException($"Administrator elevation required to open raw NTFS volume {volumeDevice}.");
            throw new IOException($"Unable to open raw NTFS volume {volumeDevice} (Win32 error {err}).");
        }

        if (!DeviceIoControl(handle, FSCTL_GET_NTFS_VOLUME_DATA, IntPtr.Zero, 0, out var volData, (uint)Marshal.SizeOf<NtfsVolumeDataBuffer>(), out _, IntPtr.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            throw new IOException($"FSCTL_GET_NTFS_VOLUME_DATA failed for {volumeDevice} (Win32 error {err}).");
        }

        int bytesPerSector = (int)volData.BytesPerSector;
        int bytesPerCluster = (int)volData.BytesPerCluster;
        int recordSize = (int)volData.BytesPerFileRecordSegment;
        if (recordSize is < 512 or > 65536 || bytesPerSector is < 512 or > 65536 ||
            bytesPerCluster <= 0 || volData.MftValidDataLength <= 0)
            throw new IOException("Unsupported NTFS record layout.");
        long totalMftRecordsEst = Math.Max(1, volData.MftValidDataLength / recordSize);

        onProgress?.Invoke(new ScanProgressEvent
        {
            ScanId = scanId,
            DriveRoot = rootPath,
            Engine = "NTFS MFT",
            Phase = "Reading $MFT Layout",
            TotalEstimatedRecords = totalMftRecordsEst,
            ElapsedMs = sw.ElapsedMilliseconds
        });

        // Read MFT Record #0 ($MFT itself) using sector-aligned size to get the complete cluster run list
        int rec0ReadSize = Math.Max(recordSize, bytesPerSector);
        byte[] record0Buf = new byte[rec0ReadSize];
        long mftByteOffset = volData.MftStartLcn * bytesPerCluster;
        if (!ReadVolumeExact(handle, mftByteOffset, record0Buf, rec0ReadSize))
            throw new IOException("Failed to read $MFT Record #0.");

        Span<byte> record0 = record0Buf.AsSpan(0, recordSize);
        if (!ApplyUsaFixup(record0, bytesPerSector))
            throw new IOException("Invalid USA fixup on $MFT Record #0.");

        var mftRuns = ExtractPrimaryDataRuns(record0);
        if (mftRuns.Count == 0)
            throw new IOException("Could not decode $MFT cluster runs.");

        long totalRunsBytes = mftRuns.Sum(r => r.ClusterCount * bytesPerCluster);
        if (totalRunsBytes < volData.MftValidDataLength)
            throw new IOException("$MFT uses extended $ATTRIBUTE_LIST extents; falling back to Win32 parallel scan.");
        long maxRecords = Math.Min(totalRunsBytes, volData.MftValidDataLength) / recordSize;
        if (maxRecords <= 0)
            maxRecords = totalMftRecordsEst;

        int capacity = checked((int)maxRecords);
        var nodes = new NodeStore();
        var mftRecordToNodeIndex = new int[capacity];
        Array.Fill(mftRecordToNodeIndex, -1);

        var names = new NameCache();
        var extensionData = new List<ExtensionDataRecord>(4096);

        // Read in 8 MB chunks aligned to cluster, sector, and record boundaries
        int alignUnit = Math.Max(recordSize, bytesPerSector);
        int chunkSize = (8 * 1024 * 1024 / alignUnit) * alignUnit;
        if (chunkSize < alignUnit) chunkSize = alignUnit * 64;
        byte[] readBuffer = ArrayPool<byte>.Shared.Rent(chunkSize);

        long currentRecordIndex = 0;
        long bytesProcessedMft = 0;
        long lastReportMs = 0;
        long skippedReparse = 0;

        try
        {
            foreach (var (lcn, clusterCount) in mftRuns)
            {
                ct.ThrowIfCancellationRequested();
                long runStartByte = lcn * bytesPerCluster;
                long runTotalBytes = clusterCount * bytesPerCluster;
                long runOffset = 0;

                while (runOffset < runTotalBytes && bytesProcessedMft < volData.MftValidDataLength)
                {
                    ct.ThrowIfCancellationRequested();
                    int toRead = (int)Math.Min(chunkSize, Math.Min(runTotalBytes - runOffset, volData.MftValidDataLength - bytesProcessedMft));
                    // Align down to sector & record boundary
                    toRead = (toRead / alignUnit) * alignUnit;
                    if (toRead <= 0) throw new IOException("Split MFT record.");

                    if (!ReadVolumeExact(handle, runStartByte + runOffset, readBuffer, toRead))
                        throw new IOException("Incomplete MFT read.");

                    int recordsInChunk = toRead / recordSize;
                    for (int i = 0; i < recordsInChunk; i++)
                    {
                        ulong mftIdx = (ulong)(currentRecordIndex + i);
                        Span<byte> rec = readBuffer.AsSpan(i * recordSize, recordSize);

                        if (BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(0, 4)) != FILE_RECORD_MAGIC)
                            continue;

                        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(22, 2));
                        bool inUse = (flags & 0x01) != 0;
                        if (!inUse)
                            continue;

                        // Skip NTFS system metadata files 0..23 except root directory (record 5)
                        if (mftIdx < 24 && mftIdx != 5)
                            continue;

                        if (!ApplyUsaFixup(rec, bytesPerSector))
                            continue;

                        ulong baseRecordRef = BinaryPrimitives.ReadUInt64LittleEndian(rec.Slice(32, 8)) & 0x0000FFFFFFFFFFFFUL;
                        if (baseRecordRef != 0)
                        {
                            // Extension record: capture primary unnamed $DATA size if present
                            if (TryExtractPrimaryDataSizes(rec, out long extLogical, out long extAlloc))
                            {
                                extensionData.Add(new ExtensionDataRecord
                                {
                                    BaseRecordIndex = baseRecordRef,
                                    LogicalBytes = extLogical,
                                    AllocatedBytes = extAlloc,
                                    HasPrimaryData = true
                                });
                            }
                            continue;
                        }

                        if (TryParseBaseRecord(names, rec, mftIdx, flags, out var node, out bool isReparse))
                        {
                            if (isReparse) skippedReparse++;

                            int nodeIndex = nodes.Length;
                            nodes.Add(node);
                            if (mftIdx < (ulong)mftRecordToNodeIndex.Length)
                            {
                                mftRecordToNodeIndex[mftIdx] = nodeIndex;
                            }
                        }
                    }

                    currentRecordIndex += recordsInChunk;
                    runOffset += toRead;
                    bytesProcessedMft += toRead;

                    if (sw.ElapsedMilliseconds - lastReportMs >= 90)
                    {
                        lastReportMs = sw.ElapsedMilliseconds;
                        double pct = Math.Min(92.0, (double)bytesProcessedMft / Math.Max(1, volData.MftValidDataLength) * 92.0);
                        onProgress?.Invoke(new ScanProgressEvent
                        {
                            ScanId = scanId,
                            DriveRoot = rootPath,
                            Engine = "NTFS MFT",
                            Phase = "Streaming $MFT Records",
                            RecordsProcessed = nodes.Length,
                            TotalEstimatedRecords = totalMftRecordsEst,
                            ElapsedMs = sw.ElapsedMilliseconds,
                            PercentComplete = pct
                        });
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(readBuffer);
        }

        // Apply extension record $DATA sizes onto base nodes
        foreach (var ext in extensionData)
        {
            if (ext.HasPrimaryData && ext.BaseRecordIndex < (ulong)mftRecordToNodeIndex.Length)
            {
                int idx = mftRecordToNodeIndex[ext.BaseRecordIndex];
                if (idx >= 0)
                {
                    var n = nodes[idx];
                    if (n.LogicalBytes == 0 && ext.LogicalBytes > 0)
                        n.LogicalBytes = ext.LogicalBytes;
                    if (n.AllocatedBytes == 0 && ext.AllocatedBytes > 0)
                        n.AllocatedBytes = ext.AllocatedBytes;
                    nodes[idx] = n;
                }
            }
        }

        onProgress?.Invoke(new ScanProgressEvent
        {
            ScanId = scanId,
            DriveRoot = rootPath,
            Engine = "NTFS MFT",
            Phase = "Building Directory Tree",
            RecordsProcessed = nodes.Length,
            TotalEstimatedRecords = nodes.Length,
            ElapsedMs = sw.ElapsedMilliseconds,
            PercentComplete = 95.0
        });

        ct.ThrowIfCancellationRequested();
        int rootNodeIndex = mftRecordToNodeIndex.Length > 5 ? mftRecordToNodeIndex[5] : -1;
        if (rootNodeIndex < 0)
            throw new IOException("NTFS root directory (MFT record #5) not found.");

        nodes[rootNodeIndex].Name = rootPath.TrimEnd('\\');
        nodes[rootNodeIndex].ParentIndex = -1;

        var tree = ScannedVolumeTree.Build(
            rootPath,
            "NTFS MFT",
            isElevated: true,
            nodes,
            rootNodeIndex,
            skippedReparse,
            accessDeniedCount: 0,
            sw.ElapsedMilliseconds, ct, mftRecordToNodeIndex);

        onProgress?.Invoke(new ScanProgressEvent
        {
            ScanId = scanId,
            DriveRoot = rootPath,
            Engine = "NTFS MFT",
            Phase = "Complete",
            RecordsProcessed = nodes.Length,
            TotalEstimatedRecords = nodes.Length,
            BytesDiscovered = tree.TotalAllocatedBytes,
            ElapsedMs = sw.ElapsedMilliseconds,
            PercentComplete = 100.0,
            IsComplete = true
        });

        return tree;
    }

    private static bool ReadVolumeExact(SafeFileHandle handle, long byteOffset, byte[] buffer, int count)
    {
        if (!SetFilePointerEx(handle, byteOffset, out _, 0))
            return false;

        int totalRead = 0;
        while (totalRead < count)
        {
            byte[] slice = totalRead == 0 ? buffer : new byte[count - totalRead];
            if (!ReadFile(handle, slice, (uint)(count - totalRead), out uint read, IntPtr.Zero) || read == 0)
                return false;

            if (totalRead > 0)
                Buffer.BlockCopy(slice, 0, buffer, totalRead, (int)read);

            totalRead += (int)read;
        }
        return true;
    }

    private static List<(long Lcn, long ClusterCount)> ExtractPrimaryDataRuns(ReadOnlySpan<byte> rec)
    {
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(20, 2));
        while (offset + 8 <= rec.Length)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset, 4));
            if (type == ATTR_END) break;
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 4, 4));
            if (len < 16 || offset + len > rec.Length) break;

            if (type == ATTR_DATA && rec[offset + 8] != 0 && rec[offset + 9] == 0)
            {
                ushort runOffset = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 32, 2));
                if (runOffset < len)
                {
                    return DecodeDataRuns(rec.Slice(offset + runOffset, (int)len - runOffset));
                }
            }
            offset += (int)len;
        }
        return [];
    }

    private static bool TryExtractPrimaryDataSizes(ReadOnlySpan<byte> rec, out long logicalBytes, out long allocatedBytes)
    {
        logicalBytes = 0;
        allocatedBytes = 0;
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(20, 2));
        while (offset + 8 <= rec.Length)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset, 4));
            if (type == ATTR_END) break;
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 4, 4));
            if (len < 16 || offset + len > rec.Length) break;

            if (type == ATTR_DATA && rec[offset + 9] == 0)
            {
                if (rec[offset + 8] == 0 && offset + 24 <= rec.Length)
                {
                    logicalBytes = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 16, 4));
                    allocatedBytes = logicalBytes;
                    return true;
                }
                else if (rec[offset + 8] != 0 && offset + 56 <= rec.Length)
                {
                    long lowestVcn = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 16, 8));
                    if (lowestVcn == 0)
                    {
                        ushort attrFlags = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 12, 2));
                        allocatedBytes = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 40, 8));
                        logicalBytes = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 48, 8));
                        ushort dataRunsOff = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 32, 2));
                        if ((attrFlags & 0x8001) != 0 && dataRunsOff >= 72 && offset + 72 <= rec.Length)
                        {
                            allocatedBytes = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 64, 8));
                        }
                        return true;
                    }
                }
            }
            offset += (int)len;
        }
        return false;
    }

    private static bool TryParseBaseRecord(
        NameCache names,
        ReadOnlySpan<byte> rec,
        ulong mftIndex,
        ushort recordFlags,
        out CompactTreeNode node,
        out bool isReparse)
    {
        node = default;
        isReparse = false;
        bool isDirectory = (recordFlags & 0x02) != 0;

        ulong bestParentRef = 0;
        string? bestName = null;
        int bestNamespaceScore = -1; // Prefer Win32+DOS (3), Win32 (1), POSIX (0) over DOS (2)
        long stdModTicks = 0;
        uint stdAttrs = 0;
        long fnModTicks = 0;
        long logicalBytes = 0;
        long allocatedBytes = 0;
        bool hasReparseAttr = false;

        int offset = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(20, 2));
        while (offset + 16 <= rec.Length)
        {
            uint attrType = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset, 4));
            if (attrType == ATTR_END) break;

            uint attrLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 4, 4));
            if (attrLen < 16 || offset + attrLen > rec.Length) break;

            bool isNonResident = rec[offset + 8] != 0;
            byte nameLength = rec[offset + 9];

            if (attrType == ATTR_STANDARD_INFO && !isNonResident && offset + 24 <= rec.Length)
            {
                ushort valOff = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 20, 2));
                uint valLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 16, 4));
                int vStart = offset + valOff;
                if (valLen >= 36 && vStart + 36 <= offset + (int)attrLen)
                {
                    stdModTicks = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(vStart + 8, 8));
                    stdAttrs = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(vStart + 32, 4));
                }
            }
            else if (attrType == ATTR_FILE_NAME && !isNonResident && offset + 24 <= rec.Length)
            {
                ushort valOff = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 20, 2));
                uint valLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 16, 4));
                int vStart = offset + valOff;
                if (valLen >= 66 && vStart + 66 <= offset + (int)attrLen)
                {
                    byte fnNamespace = rec[vStart + 65];
                    int score = fnNamespace switch
                    {
                        3 => 4, // Win32 + DOS
                        1 => 3, // Win32
                        0 => 2, // POSIX
                        _ => 1  // DOS 8.3
                    };
                    byte fnCharLen = rec[vStart + 64];
                    int nameBytes = fnCharLen * 2;
                    if (score > bestNamespaceScore && fnCharLen > 0 && vStart + 66 + nameBytes <= offset + (int)attrLen)
                    {
                        bestNamespaceScore = score;
                        bestParentRef = BinaryPrimitives.ReadUInt64LittleEndian(rec.Slice(vStart, 8)) & 0x0000FFFFFFFFFFFFUL;
                        fnModTicks = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(vStart + 16, 8));
                        uint fnAttrs = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(vStart + 56, 4));
                        stdAttrs |= fnAttrs;
                        bestName = names.Get(MemoryMarshal.Cast<byte, char>(rec.Slice(vStart + 66, nameBytes)));
                    }
                }
            }
            else if (attrType == ATTR_DATA && nameLength == 0 && !isDirectory)
            {
                if (!isNonResident && offset + 24 <= rec.Length)
                {
                    uint valLen = BinaryPrimitives.ReadUInt32LittleEndian(rec.Slice(offset + 16, 4));
                    logicalBytes = valLen;
                    allocatedBytes = valLen;
                }
                else if (isNonResident && offset + 56 <= rec.Length)
                {
                    long lowestVcn = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 16, 8));
                    if (lowestVcn == 0)
                    {
                        ushort attrFlags = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 12, 2));
                        allocatedBytes = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 40, 8));
                        logicalBytes = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 48, 8));
                        ushort runOff = BinaryPrimitives.ReadUInt16LittleEndian(rec.Slice(offset + 32, 2));
                        if ((attrFlags & 0x8001) != 0 && runOff >= 72 && offset + 72 <= rec.Length)
                        {
                            allocatedBytes = BinaryPrimitives.ReadInt64LittleEndian(rec.Slice(offset + 64, 8));
                        }
                    }
                }
            }
            else if (attrType == ATTR_REPARSE_POINT)
            {
                hasReparseAttr = true;
            }

            offset += (int)attrLen;
        }

        if (string.IsNullOrEmpty(bestName))
            return false;

        // Skip NTFS internal metafiles placed directly under root if name is $Extend etc., while keeping $Recycle.Bin and $WinREAgent
        if (mftIndex != 5 && bestParentRef == 5 && bestName.StartsWith('$') &&
            !bestName.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) &&
            !bestName.Equals("$WinREAgent", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        isReparse = hasReparseAttr || (stdAttrs & FILE_ATTR_REPARSE_POINT) != 0;

        // Cloud-only placeholder files (OneDrive Files On-Demand) occupy 0 actual bytes on local disk
        if ((stdAttrs & (FILE_ATTR_RECALL_ON_DATA_ACCESS | FILE_ATTR_RECALL_ON_OPEN | FILE_ATTR_OFFLINE)) != 0 && allocatedBytes == logicalBytes)
        {
            allocatedBytes = 0;
        }

        if (isDirectory)
        {
            logicalBytes = 0;
            allocatedBytes = 0;
        }

        long fileTime = stdModTicks > 0 ? stdModTicks : fnModTicks;
        long utcTicks = 0;
        if (fileTime > 0 && fileTime <= 2650467743999999999L)
        {
            try { utcTicks = DateTime.FromFileTimeUtc(fileTime).Ticks; } catch { utcTicks = 0; }
        }

        byte nodeFlags = 0;
        if (isDirectory) nodeFlags |= 1;
        if (isReparse) nodeFlags |= 2;
        if ((stdAttrs & FILE_ATTR_HIDDEN) != 0) nodeFlags |= 4;
        if ((stdAttrs & FILE_ATTR_SYSTEM) != 0) nodeFlags |= 8;

        node = new CompactTreeNode
        {
            // Overlaid until the record map is resolved by ScannedVolumeTree.Build.
            ParentIndex = bestParentRef <= int.MaxValue ? (int)bestParentRef : -1,
            FirstChildIndex = -1,
            NextSiblingIndex = -1,
            Name = bestName,
            LogicalBytes = Math.Max(0, logicalBytes),
            AllocatedBytes = Math.Max(0, allocatedBytes),
            FileCount = isDirectory ? 0 : 1,
            DirCount = 0,
            LastModifiedUtcTicks = utcTicks,
            Flags = nodeFlags
        };
        return true;
    }
}
