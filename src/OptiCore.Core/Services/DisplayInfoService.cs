using System;
using System.Runtime.InteropServices;

namespace OptiCore.Core.Services;

public sealed record DisplayInfo(
    int Width,
    int Height,
    int CurrentHz,
    int MaxSupportedHz)
{
    public string SummaryText => Width > 0
        ? $"{Width}x{Height} @ {CurrentHz} Hz (Maks: {MaxSupportedHz} Hz)"
        : "Bilinmiyor";

    public bool CanIncreaseHz => MaxSupportedHz > CurrentHz && MaxSupportedHz > 60;
}

public static class DisplayInfoService
{
    private const int ENUM_CURRENT_SETTINGS = -1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODEW
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public ushort dmSpecVersion;
        public ushort dmDriverVersion;
        public ushort dmSize;
        public ushort dmDriverExtra;
        public uint dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public uint dmDisplayOrientation;
        public uint dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel;
        public uint dmPelsWidth;
        public uint dmPelsHeight;
        public uint dmDisplayFlags;
        public uint dmDisplayFrequency;
        public uint dmICMMethod;
        public uint dmICMIntent;
        public uint dmMediaType;
        public uint dmDitherType;
        public uint dmReserved1;
        public uint dmReserved2;
        public uint dmPanningWidth;
        public uint dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettingsW(string? lpszDeviceName, int iModeNum, ref DEVMODEW lpDevMode);

    public static DisplayInfo GetDisplayInfo()
    {
        try
        {
            var cur = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            if (!EnumDisplaySettingsW(null, ENUM_CURRENT_SETTINGS, ref cur))
                return new DisplayInfo(0, 0, 0, 0);

            int curW = (int)cur.dmPelsWidth;
            int curH = (int)cur.dmPelsHeight;
            int curHz = (int)cur.dmDisplayFrequency;
            int maxHz = curHz;

            var mode = new DEVMODEW { dmSize = (ushort)Marshal.SizeOf<DEVMODEW>() };
            for (int i = 0; EnumDisplaySettingsW(null, i, ref mode); i++)
            {
                if (mode.dmPelsWidth == cur.dmPelsWidth
                    && mode.dmPelsHeight == cur.dmPelsHeight
                    && mode.dmBitsPerPel == cur.dmBitsPerPel
                    && (int)mode.dmDisplayFrequency > maxHz)
                {
                    maxHz = (int)mode.dmDisplayFrequency;
                }
            }

            return new DisplayInfo(curW, curH, curHz, maxHz);
        }
        catch
        {
            return new DisplayInfo(0, 0, 0, 0);
        }
    }
}
