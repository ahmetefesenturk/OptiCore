using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace OptiCore.Core.Services;

public sealed record DriveSummary(
    string Name,
    string VolumeLabel,
    string DriveFormat,
    long TotalBytes,
    long UsedBytes,
    long FreeBytes)
{
    public double UsedPercent => TotalBytes > 0 ? Math.Round(UsedBytes * 100.0 / TotalBytes, 1) : 0;
    public string DisplayTitle => string.IsNullOrWhiteSpace(VolumeLabel) ? Name.TrimEnd('\\') : $"{Name.TrimEnd('\\')} ({VolumeLabel})";
    public string UsageSummary => $"{CleanCategoryItem.FormatBytes(UsedBytes)} / {CleanCategoryItem.FormatBytes(TotalBytes)}  •  Boş: {CleanCategoryItem.FormatBytes(FreeBytes)}";
    public string PercentText => $"%{UsedPercent:F0}";
}

public sealed class DiskNode
{
    public string Name { get; init; } = "";
    public string FullPath { get; init; } = "";
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; set; }
    public long FileCount { get; set; }
    public long FolderCount { get; set; }
    public DateTime LastWriteTime { get; init; }
    public DiskNode? Parent { get; set; }
    public List<DiskNode> Children { get; } = new();

    public string SizeDisplay => CleanCategoryItem.FormatBytes(SizeBytes);
    public double PercentOfParent => Parent != null && Parent.SizeBytes > 0
        ? Math.Min(100.0, Math.Round(SizeBytes * 100.0 / Parent.SizeBytes, 1))
        : 100.0;
    public string PercentDisplay => $"%{PercentOfParent:F1}";
    public string TypeLabel => IsDirectory
        ? "Klasör"
        : (string.IsNullOrEmpty(Path.GetExtension(Name)) ? "Dosya" : Path.GetExtension(Name).TrimStart('.').ToUpperInvariant());
    public string ItemCountDisplay => IsDirectory ? $"{FileCount:N0} dosya" : "-";
    public string DateDisplay => LastWriteTime == DateTime.MinValue ? "-" : LastWriteTime.ToString("dd.MM.yyyy");
    public bool IsProtected => DiskAnalyzerService.IsProtectedSystemPath(FullPath);
}

public sealed record DiskScanProgress(
    string CurrentPath,
    long ScannedFiles,
    long ScannedFolders,
    long ScannedBytes);

public sealed record DiskScanResult(
    DiskNode RootNode,
    List<DiskNode> TopLargestFiles,
    long TotalFiles,
    long TotalFolders,
    TimeSpan Elapsed);

public static class DiskAnalyzerService
{
    private const ushort FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public ushort wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);

    private static readonly EnumerationOptions FastEnumOpts = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false
    };

    public static List<DriveSummary> GetAvailableDrives()
    {
        var list = new List<DriveSummary>();
        foreach (var d in DriveInfo.GetDrives())
        {
            try
            {
                if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable))
                    continue;

                long total = d.TotalSize;
                long free = d.AvailableFreeSpace;
                long used = Math.Max(0, total - free);
                string label = "";
                try { label = d.VolumeLabel; } catch { }
                string format = "";
                try { format = d.DriveFormat; } catch { }

                list.Add(new DriveSummary(d.Name, label, format, total, used, free));
            }
            catch { }
        }
        return list;
    }

    public static bool IsProtectedSystemPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
            return true;

        var norm = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
        // Drive root e.g. C: or C:\
        if (norm.Length <= 3 && (norm.EndsWith(':') || norm.EndsWith(@":\", StringComparison.Ordinal)))
            return true;

        var winDir = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        var sysDir = Path.TrimEndingDirectorySeparator(Environment.SystemDirectory);
        var pf = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var pf86 = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        var pData = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
        var userProfile = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var usersRoot = Path.GetDirectoryName(userProfile) ?? "";

        if (norm.Equals(winDir, StringComparison.OrdinalIgnoreCase)
            || norm.StartsWith(winDir + @"\", StringComparison.OrdinalIgnoreCase) && GetRelativeDepth(winDir, norm) <= 1
            || norm.Equals(sysDir, StringComparison.OrdinalIgnoreCase)
            || norm.Equals(pf, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrEmpty(pf86) && norm.Equals(pf86, StringComparison.OrdinalIgnoreCase))
            || norm.Equals(pData, StringComparison.OrdinalIgnoreCase)
            || norm.Equals(usersRoot, StringComparison.OrdinalIgnoreCase)
            || norm.Equals(userProfile, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var name = Path.GetFileName(norm);
        return name.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)
            || name.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
            || name.Equals("pagefile.sys", StringComparison.OrdinalIgnoreCase)
            || name.Equals("hiberfil.sys", StringComparison.OrdinalIgnoreCase)
            || name.Equals("swapfile.sys", StringComparison.OrdinalIgnoreCase)
            || name.Equals("bootmgr", StringComparison.OrdinalIgnoreCase);
    }

    private static int GetRelativeDepth(string ancestor, string target)
    {
        if (target.Length <= ancestor.Length) return 0;
        var rel = target[(ancestor.Length + 1)..];
        return rel.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length;
    }

    public static Task<DiskScanResult> ScanFolderAsync(
        string rootPath,
        IProgress<DiskScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() => ScanFolderCore(rootPath, progress, ct), ct);
    }

    public static Task<DiskScanResult> ScanAllDrivesAsync(
        IProgress<DiskScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            var drives = GetAvailableDrives();
            var virtualRoot = new DiskNode
            {
                Name = "Tüm Diskler",
                FullPath = "",
                IsDirectory = true
            };

            var allTopFiles = new List<DiskNode>();
            long totalFiles = 0;
            long totalFolders = 0;

            foreach (var d in drives)
            {
                ct.ThrowIfCancellationRequested();
                var res = ScanFolderCore(d.Name, progress, ct);
                res.RootNode.Parent = virtualRoot;
                virtualRoot.Children.Add(res.RootNode);
                virtualRoot.SizeBytes += res.RootNode.SizeBytes;
                virtualRoot.FileCount += res.RootNode.FileCount;
                virtualRoot.FolderCount += res.RootNode.FolderCount;
                totalFiles += res.TotalFiles;
                totalFolders += res.TotalFolders;
                allTopFiles.AddRange(res.TopLargestFiles);
            }

            virtualRoot.Children.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
            var mergedTop = allTopFiles
                .OrderByDescending(f => f.SizeBytes)
                .Take(100)
                .ToList();

            sw.Stop();
            return new DiskScanResult(virtualRoot, mergedTop, totalFiles, totalFolders, sw.Elapsed);
        }, ct);
    }

    private static DiskScanResult ScanFolderCore(
        string rootPath,
        IProgress<DiskScanProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var topCandidates = new List<DiskNode>();
        var topLock = new object();

        long scannedFiles = 0;
        long scannedFolders = 0;
        long scannedBytes = 0;
        long lastReportTicks = 0;

        void MaybeReport(string path)
        {
            if (progress == null) return;
            var now = Environment.TickCount64;
            var prev = Interlocked.Read(ref lastReportTicks);
            if (now - prev >= 150 && Interlocked.CompareExchange(ref lastReportTicks, now, prev) == prev)
            {
                progress.Report(new DiskScanProgress(
                    path,
                    Interlocked.Read(ref scannedFiles),
                    Interlocked.Read(ref scannedFolders),
                    Interlocked.Read(ref scannedBytes)));
            }
        }

        void ConsiderTopFile(DiskNode fileNode)
        {
            if (fileNode.SizeBytes < 1024 * 1024) return;
            lock (topLock)
            {
                topCandidates.Add(fileNode);
                if (topCandidates.Count > 400)
                {
                    topCandidates.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                    topCandidates.RemoveRange(120, topCandidates.Count - 120);
                }
            }
        }

        DiskNode ScanDirectoryNode(DirectoryInfo dirInfo, DiskNode? parent)
        {
            ct.ThrowIfCancellationRequested();
            Interlocked.Increment(ref scannedFolders);
            MaybeReport(dirInfo.FullName);

            var node = new DiskNode
            {
                Name = string.IsNullOrEmpty(dirInfo.Name) ? dirInfo.FullName : dirInfo.Name,
                FullPath = dirInfo.FullName,
                IsDirectory = true,
                LastWriteTime = dirInfo.LastWriteTime,
                Parent = parent
            };

            var largeDirectFiles = new List<DiskNode>();
            var smallDirectFiles = new List<DiskNode>();
            var subDirs = new List<DirectoryInfo>();

            try
            {
                foreach (var entry in dirInfo.EnumerateFileSystemInfos("*", FastEnumOpts))
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        if (entry is DirectoryInfo subDir)
                        {
                            subDirs.Add(subDir);
                        }
                        else if (entry is FileInfo fi)
                        {
                            long len = fi.Length;
                            Interlocked.Increment(ref scannedFiles);
                            Interlocked.Add(ref scannedBytes, len);
                            node.SizeBytes += len;
                            node.FileCount++;

                            var fn = new DiskNode
                            {
                                Name = fi.Name,
                                FullPath = fi.FullName,
                                IsDirectory = false,
                                SizeBytes = len,
                                FileCount = 1,
                                LastWriteTime = fi.LastWriteTime,
                                Parent = node
                            };

                            ConsiderTopFile(fn);

                            if (len >= 1024 * 1024)
                            {
                                largeDirectFiles.Add(fn);
                            }
                            else
                            {
                                smallDirectFiles.Add(fn);
                                if (smallDirectFiles.Count > 120)
                                {
                                    smallDirectFiles.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                                    smallDirectFiles.RemoveRange(50, smallDirectFiles.Count - 50);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
            catch { }

            if (parent == null && subDirs.Count > 1)
            {
                // Parallelize top-level subdirectories across cores for high scan throughput
                var childNodes = new System.Collections.Concurrent.ConcurrentBag<DiskNode>();
                var popts = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 8),
                    CancellationToken = ct
                };
                Parallel.ForEach(subDirs, popts, sub =>
                {
                    var child = ScanDirectoryNode(sub, node);
                    childNodes.Add(child);
                });

                foreach (var child in childNodes)
                {
                    node.Children.Add(child);
                    node.SizeBytes += child.SizeBytes;
                    node.FileCount += child.FileCount;
                    node.FolderCount += 1 + child.FolderCount;
                }
            }
            else
            {
                foreach (var sub in subDirs)
                {
                    var child = ScanDirectoryNode(sub, node);
                    node.Children.Add(child);
                    node.SizeBytes += child.SizeBytes;
                    node.FileCount += child.FileCount;
                    node.FolderCount += 1 + child.FolderCount;
                }
            }

            node.Children.AddRange(largeDirectFiles);
            if (smallDirectFiles.Count > 0)
            {
                smallDirectFiles.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
                node.Children.AddRange(smallDirectFiles.Take(50));
            }
            node.Children.Sort((a, b) => b.SizeBytes.CompareTo(a.SizeBytes));
            return node;
        }

        var rootDir = new DirectoryInfo(rootPath);
        var rootNode = ScanDirectoryNode(rootDir, null);

        List<DiskNode> topFiles;
        lock (topLock)
        {
            topFiles = topCandidates
                .OrderByDescending(f => f.SizeBytes)
                .Take(100)
                .ToList();
        }

        sw.Stop();
        progress?.Report(new DiskScanProgress(rootPath, scannedFiles, scannedFolders, scannedBytes));
        return new DiskScanResult(rootNode, topFiles, scannedFiles, scannedFolders, sw.Elapsed);
    }

    public static void SendToRecycleBin(string fullPath)
    {
        if (IsProtectedSystemPath(fullPath))
            throw new InvalidOperationException("Korunan Windows sistem klasörü veya kritik dosya silinemez.");

        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
            throw new FileNotFoundException("Öğe bulunamadı.", fullPath);

        var op = new SHFILEOPSTRUCTW
        {
            wFunc = FO_DELETE,
            pFrom = fullPath + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
        };

        int code = SHFileOperationW(ref op);
        if (code != 0 || op.fAnyOperationsAborted)
            throw new IOException($"Öğe Geri Dönüşüm Kutusuna taşınamadı (Kod: {code}).");
    }

    public static void RemoveNodeFromTree(DiskNode node)
    {
        var size = node.SizeBytes;
        var files = node.IsDirectory ? node.FileCount : 1;
        var folders = node.IsDirectory ? 1 + node.FolderCount : 0;

        var cur = node.Parent;
        cur?.Children.Remove(node);
        while (cur != null)
        {
            cur.SizeBytes = Math.Max(0, cur.SizeBytes - size);
            cur.FileCount = Math.Max(0, cur.FileCount - files);
            cur.FolderCount = Math.Max(0, cur.FolderCount - folders);
            cur = cur.Parent;
        }
    }
}
