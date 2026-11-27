using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace OptiCore.Core.Services;

public sealed record LargeFileItem(
    string FileName,
    string FullPath,
    string FolderPath,
    long SizeBytes,
    DateTime LastWriteTime)
{
    public string SizeDisplay => CleanCategoryItem.FormatBytes(SizeBytes);
    public string DateDisplay => LastWriteTime.ToString("dd.MM.yyyy");
}

public static class LargeFileScannerService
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

    private static readonly HashSet<string> SkippedDirNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "$Recycle.Bin",
        "System Volume Information",
        "Packages",
        ".git",
        "node_modules",
        "WinSxS",
        "Application Data",
        "Local Settings"
    };

    public static Task<List<LargeFileItem>> ScanAsync(
        string rootFolder,
        long minSizeBytes = 200L * 1024 * 1024,
        int maxResults = 100,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var found = new List<LargeFileItem>();
            if (string.IsNullOrWhiteSpace(rootFolder) || !Directory.Exists(rootFolder))
                return found;

            // Skip AppData when scanning broad roots (UserProfile or drive root) so scans finish in ~1-2s;
            // if the user explicitly picks a folder inside AppData, scan it normally.
            bool skipAppData = !rootFolder.Contains(@"\AppData", StringComparison.OrdinalIgnoreCase)
                && !rootFolder.EndsWith("AppData", StringComparison.OrdinalIgnoreCase);

            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(rootFolder));

            while (stack.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var dir = stack.Pop();

                try
                {
                    foreach (var fi in dir.EnumerateFiles())
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            if (fi.Length >= minSizeBytes)
                            {
                                found.Add(new LargeFileItem(
                                    fi.Name,
                                    fi.FullName,
                                    fi.DirectoryName ?? "",
                                    fi.Length,
                                    fi.LastWriteTime));
                            }
                        }
                        catch { }
                    }
                }
                catch { }

                try
                {
                    foreach (var sub in dir.EnumerateDirectories())
                    {
                        try
                        {
                            if (SkippedDirNames.Contains(sub.Name))
                                continue;

                            if (skipAppData && sub.Name.Equals("AppData", StringComparison.OrdinalIgnoreCase))
                                continue;

                            if ((sub.Attributes & FileAttributes.ReparsePoint) != 0)
                                continue;

                            stack.Push(sub);
                        }
                        catch { }
                    }
                }
                catch { }
            }

            return found
                .OrderByDescending(f => f.SizeBytes)
                .Take(maxResults)
                .ToList();
        }, ct);
    }

    public static void SendToRecycleBin(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            throw new FileNotFoundException("Dosya bulunamadı.", filePath);

        var op = new SHFILEOPSTRUCTW
        {
            wFunc = FO_DELETE,
            pFrom = filePath + "\0\0",
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
        };

        int code = SHFileOperationW(ref op);
        if (code != 0 || op.fAnyOperationsAborted)
            throw new IOException($"Dosya Geri Dönüşüm Kutusuna taşınamadı (Kod: {code}).");
    }
}
