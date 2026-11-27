using System;
using System.IO;
using OptiCore.Core.Infrastructure;
using Xunit;

namespace OptiCore.Tests;

[CollectionDefinition("AppPathsIsolation", DisableParallelization = true)]
public sealed class AppPathsIsolationCollection
{
}

internal sealed class TempDataDirScope : IDisposable
{
    public string DirectoryPath { get; }

    public TempDataDirScope()
    {
        DirectoryPath = Path.Combine(Path.GetTempPath(), $"OptiCore-Test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(DirectoryPath);
        AppPaths.DataDirectoryOverride = DirectoryPath;
        SettingsStore.ResetCache();
        AppLogger.MaxLogBytes = AppLogger.DefaultMaxLogBytes;
    }

    public void Dispose()
    {
        AppPaths.DataDirectoryOverride = null;
        SettingsStore.ResetCache();
        AppLogger.MaxLogBytes = AppLogger.DefaultMaxLogBytes;
        try
        {
            if (Directory.Exists(DirectoryPath))
                Directory.Delete(DirectoryPath, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
