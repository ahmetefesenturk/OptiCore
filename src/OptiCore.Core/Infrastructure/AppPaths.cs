using System;
using System.IO;

namespace OptiCore.Core.Infrastructure;

public static class AppPaths
{
    public static string DataDirectory
    {
        get
        {
            var programData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "OptiCore");
            try
            {
                Directory.CreateDirectory(programData);
                return programData;
            }
            catch
            {
                var local = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "OptiCore");
                Directory.CreateDirectory(local);
                return local;
            }
        }
    }

    public static string BackupFile => Path.Combine(DataDirectory, "backup.json");
    public static string LogFile => Path.Combine(DataDirectory, "log.txt");
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
}
