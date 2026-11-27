using System;
using System.IO;
using System.Runtime.InteropServices;

namespace OptiCore.App.Infrastructure;

public static class ShortcutHelper
{
    public static string CreatePreGameDesktopShortcut()
    {
        var exePath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Çalıştırılabilir dosya yolu alınamadı.");

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var shortcutPath = Path.Combine(desktop, "OptiCore - Oyun Öncesi Hazırla.lnk");

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("Windows Script Host COM bileşeni bulunamadı.");

        object? shellObj = null;
        object? shortcutObj = null;
        try
        {
            shellObj = Activator.CreateInstance(shellType);
            dynamic shell = shellObj!;
            shortcutObj = shell.CreateShortcut(shortcutPath);
            dynamic shortcut = shortcutObj;
            shortcut.TargetPath = exePath;
            shortcut.Arguments = "--prep-game";
            shortcut.WorkingDirectory = Path.GetDirectoryName(exePath) ?? desktop;
            shortcut.Description = "OptiCore: Pencere açmadan tek tıkla Standby RAM, DNS ve arka plan indirme temizliği yapar.";
            shortcut.IconLocation = $"{exePath},0";
            shortcut.Save();
            return shortcutPath;
        }
        finally
        {
            if (shortcutObj != null && Marshal.IsComObject(shortcutObj))
                Marshal.ReleaseComObject(shortcutObj);
            if (shellObj != null && Marshal.IsComObject(shellObj))
                Marshal.ReleaseComObject(shellObj);
        }
    }
}
