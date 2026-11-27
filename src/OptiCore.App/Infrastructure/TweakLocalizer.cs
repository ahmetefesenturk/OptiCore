using System;
using System.Collections.Generic;
using OptiCore.Core.Models;

namespace OptiCore.App.Infrastructure;

public static class TweakLocalizer
{
    private static readonly Dictionary<string, (string Title, string Description)> EnglishTweaks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pc-power-plan"] = ("Ultimate / High Performance Power Plan", "Activates the Ultimate (or High) Performance power plan to keep CPU clocks ready for gaming and builds."),
        ["pc-core-parking"] = ("Disable CPU Core Parking", "Keeps all CPU cores active on AC power to reduce micro-stutters in games."),
        ["pc-gamemode"] = ("Windows Game Mode", "Reduces background tasks while gaming and prioritizes CPU/GPU resources for your game."),
        ["pc-gamedvr"] = ("Disable Game DVR / Background Recording", "Turns off continuous background game recording to prevent FPS drops."),
        ["pc-hags"] = ("Hardware-Accelerated GPU Scheduling (HAGS)", "Offloads GPU memory scheduling to the graphics card to lower latency."),
        ["pc-mmcss-games"] = ("MMCSS Gaming Priority Profile", "Raises CPU, GPU, and I/O priority for games in the Multimedia Class Scheduler."),
        ["pc-win32priority"] = ("Processor Priority Separation (Win32PrioritySeparation = 0x26)", "Gives foreground games and active windows short, responsive CPU time slices."),
        ["pc-visual-fx"] = ("Optimize Visual Effects for Performance", "Disables unnecessary window animations and shadows while preserving font smoothing."),
        ["pc-bg-apps"] = ("Disable Background UWP Apps", "Prevents unused Microsoft Store apps from consuming RAM and CPU in the background."),
        ["pc-startup-delay"] = ("Remove Startup App Launch Delay", "Removes Windows' artificial startup delay when signing in."),
        ["pc-sysmain"] = ("Disable SysMain (Superfetch) Service (SSD)", "Reduces unnecessary background caching disk and RAM usage on SSD drives."),
        ["pc-wsearch"] = ("Disable Windows Search Indexing (WSearch)", "Stops continuous background file indexing (Start/file search may become slower)."),
        ["pc-fso-off"] = ("Disable Fullscreen Optimizations Globally", "Disables fullscreen optimizations to reduce DWM latency in legacy/DX11 titles."),
        ["pc-windowed-opt"] = ("Windows 11 Windowed Game Optimization", "Lowers latency and improves Auto HDR/VRR compatibility for windowed and borderless DX10/DX11 games."),
        ["pc-usb-suspend"] = ("Disable USB Selective Suspend (Plugged In)", "Prevents gaming mice, keyboards, and headsets from being suspended for power saving."),
        ["pc-pcie-aspm"] = ("Disable PCIe Power Saving (ASPM, Plugged In)", "Prevents GPU and NVMe SSD PCIe links from entering power-saving states."),
        ["pc-disk-idle-off"] = ("Disable Disk / SSD Idle Timeout (Plugged In)", "Prevents secondary SSDs/HDDs from spinning down or sleeping during games."),
        ["pc-hibernation-off"] = ("Disable Hibernation", "Removes C:\\hiberfil.sys to free 8–16 GB on your SSD (also disables Fast Startup)."),
        ["pc-timer-global"] = ("Enable Global 0.5ms Timer Requests (Win 11)", "Allows high-resolution timer requests to apply system-wide on Windows 11."),
        ["pc-edge-bg-off"] = ("Disable Edge Startup Boost & Background Mode", "Stops Microsoft Edge from using RAM and VRAM while closed."),
        ["pc-widgets-search-off"] = ("Disable Widgets & Start Web Search", "Hides the taskbar Widgets button and speeds up Start menu search."),
        ["pc-ntfs-perf"] = ("NTFS File Access Optimization (LastAccess & 8.3)", "Disables LastAccess timestamp updates and 8.3 short names to speed up Unreal/Unity/VS builds."),
        ["pc-wu-no-drivers"] = ("Prevent Windows Update Driver Overwrites", "Stops Windows Update from automatically replacing GPU and hardware drivers."),
        ["pc-delivery-opt-off"] = ("Disable Windows Update P2P Sharing", "Turns off Delivery Optimization peer-to-peer uploads to prevent ping spikes during games."),
        ["pc-power-throttling-off"] = ("Disable Windows Power Throttling", "Prevents Windows from automatically throttling background/core frequencies."),
        ["pc-fast-startup-off"] = ("Disable Fast Startup", "Ensures a clean kernel boot on shutdown/startup, preventing driver hiccups and memory bloat."),
        ["pc-mouse-raw"] = ("Disable Mouse Acceleration (1:1 Raw Feel)", "Disables Windows 'Enhance pointer precision' for consistent 1:1 mouse movement."),
        ["pc-keyboard-fast"] = ("Optimize Keyboard Repeat Delay & Speed", "Minimizes repeat delay (0) and maximizes repeat rate (31) for faster input response."),
        ["pc-browser-bg-off"] = ("Disable Chrome & Brave Background Mode", "Stops Chrome and Brave from consuming RAM and CPU in the background after closing."),
        ["pc-gamebar-off"] = ("Disable Xbox Game Bar Background Triggers", "Disables AppCapture and Xbox Game Bar auto-triggers when launching games."),
        ["pc-audio-ducking-off"] = ("Disable Call / Discord Audio Ducking", "Prevents Windows from automatically lowering game volume by 80% during voice calls."),

        ["priv-diagtrack"] = ("Disable DiagTrack Telemetry Service", "Disables the Connected User Experiences and Telemetry service."),
        ["priv-dmwappush"] = ("Disable WAP Push Telemetry Routing Service", "Disables the dmwappushservice telemetry helper."),
        ["priv-allow-telemetry"] = ("Minimize System Telemetry", "Sets the Windows DataCollection policy to its lowest level (0)."),
        ["priv-advertising-id"] = ("Disable Advertising ID", "Prevents apps from using your Windows advertising tracking ID."),
        ["priv-content-delivery"] = ("Disable Suggestions & Silent App Installs", "Stops Start/lock-screen suggestions, ads, and silent app installations."),
        ["priv-sched-tasks"] = ("Disable Telemetry Scheduled Tasks", "Disables Microsoft telemetry scheduled tasks that trigger random CPU/disk spikes."),
        ["priv-copilot-off"] = ("Disable Windows Copilot Policy", "Turns off built-in Windows Copilot triggers via official Group Policy."),

        ["net-throttling"] = ("Remove Network Throttling (NetworkThrottlingIndex)", "Removes Windows' 10-packet/sec network throttle during multimedia playback."),
        ["net-nagle"] = ("Disable Nagle's Algorithm (Wired Ethernet Only)", "Sends small game packets immediately without buffering on wired Ethernet (skipped on Wi-Fi to avoid jitter)."),
        ["net-psched"] = ("Reset QoS Bandwidth Reservation", "Removes Windows' default reserve bandwidth limit for system updates."),
        ["net-tcp-global"] = ("Windows 11 Modern TCP Stack (CUBIC / RSS / 1000ms RTO)", "Applies low-latency Windows 11 TCP settings (Normal AutoTuning, RSS, RFC1323 timestamps, 1000ms RTO, and CUBIC)."),
        ["net-tcp-bbr2"] = ("Windows 11 BBR2 Congestion Control (Upload Bufferbloat)", "Enables latency-focused BBR2 congestion control, 100ms MinRTO, and RACK/TLP to cut latency spikes under load."),
        ["net-tcp-bufferbloat-rx"] = ("Limit TCP Receive Window (Download Bufferbloat)", "Sets TCP AutoTuning to restricted to limit modem/ISP bufferbloat during heavy downloads."),
        ["net-adapter-power"] = ("Disable Network Adapter Power Saving", "Prevents Windows from putting your Ethernet/Wi-Fi adapter to sleep."),
        ["net-rsc-off"] = ("Disable Packet Coalescing (RSC) (Legacy / Optional)", "Disables Receive Segment Coalescing (RSC). Can hurt download throughput & bufferbloat on Wi-Fi 6 (802.11ax); intended for legacy NIC troubleshooting."),
        ["net-interrupt-mod"] = ("Disable Ethernet Interrupt Moderation", "Processes wired packets immediately without batching (slightly increases CPU usage)."),
        ["net-eee-off"] = ("Disable Energy-Efficient Ethernet (EEE)", "Prevents wired adapters from entering low-power states that cause ping spikes."),
        ["net-flow-control-off"] = ("Disable Ethernet Flow Control", "Disables pause-frame packet buffering on wired Ethernet adapters."),
        ["net-qos-gaming"] = ("QoS Packet Priority for My Games (DSCP 46)", "Tags network traffic from your My Games list with high DSCP 46 priority."),
        ["net-qos-bg-throttle"] = ("Clip / Overlay Background Bandwidth Limit (Medal, Overwolf, Steam → 5 Mbps + DSCP 8)", "Keeps Medal, Overwolf, OneDrive, and launchers running while capping their upload bursts at 5 Mbps with lowest Wi-Fi WMM priority (DSCP 8) to prevent 500ms gaming spikes and rubberbanding."),
        ["net-wifi-power-max"] = ("Set Wi-Fi Power Mode to Maximum Performance (Plugged In)", "Prevents Windows power saving on the wireless adapter under low traffic (no disconnect)."),
        ["net-wifi-roam-power"] = ("Optimize Wi-Fi Driver Roaming & Power Saving", "Reads NIC enum tables to disable driver power saving, maximize TX power, and minimize roaming scans."),
        ["net-wifi-pref-5ghz"] = ("Prefer Wi-Fi 5 GHz Band (Preferred Band)", "Prevents your Wi-Fi adapter from falling back to crowded 2.4 GHz during gaming."),
        ["net-wifi-bgscan-off"] = ("Pause Wi-Fi Background Network Scan (Anti-Spike)", "Pauses periodic Windows Wi-Fi scans while keeping your current connection active (toggle off to scan new networks)."),
        ["net-dns-neg-cache"] = ("Zero Negative DNS Cache TTL", "Prevents failed DNS lookups from staying cached after brief network drops."),

        ["gpu-tdr-delay"] = ("Increase GPU TDR Timeout (Developer)", "Prevents driver resets (TdrDelay=10s) during heavy shader compilation or Unreal/Unity workloads."),
        ["gpu-mpo-off"] = ("Disable MPO (Multi-Plane Overlay)", "Fixes flicker/stutter during game and browser switches on affected GPUs."),
        ["gpu-nv-telemetry"] = ("Disable NVIDIA Telemetry Service", "Disables NVIDIA's background NvTelemetryContainer service."),
        ["gpu-msi-mode"] = ("GPU MSI Mode (Low Interrupt Latency)", "Switches GPU driver interrupts to Message Signaled Interrupts to lower DPC latency."),
        ["gpu-vrr-opt"] = ("Windows 11 Windowed VRR (G-Sync / FreeSync) Opt", "Improves Variable Refresh Rate frame pacing in windowed and borderless games."),

        ["dev-mode"] = ("Windows Developer Mode", "Enables Windows Developer Mode for symlinks and build tools."),
        ["dev-long-paths"] = ("Enable Long File Paths (260+ Chars)", "Prevents path length errors in Unreal Engine, Unity, and C++ builds."),
        ["dev-defender-exclusions"] = ("Developer Tools & Project Folder Defender Exclusion", "Excludes Visual Studio, Unity, Unreal compilers and selected project folders from real-time scan.")
    };

    public static (string Title, string Description) GetLocalizedText(ITweak tweak)
    {
        if (LocalizationManager.IsEnglish && EnglishTweaks.TryGetValue(tweak.Id, out var en))
            return en;
        return (tweak.Title, tweak.Description);
    }

    public static string GetRiskLabel(TweakRisk risk) => (LocalizationManager.IsEnglish, risk) switch
    {
        (true, TweakRisk.Guvenli) => "Safe",
        (true, TweakRisk.Orta) => "Medium",
        (true, TweakRisk.Gelismis) => "Advanced",
        (false, TweakRisk.Guvenli) => "Güvenli",
        (false, TweakRisk.Orta) => "Orta",
        _ => "Gelişmiş"
    };
}
