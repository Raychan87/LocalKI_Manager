using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace LokalKI.Tray;

internal sealed record GpuInfo(string Name, int Last, int VramBelegtMb, int VramGesamtMb, int? Temperatur, double? Watt);

/// <summary>RAM und CPU über die Windows-API, Grafikkarte über nvidia-smi.</summary>
internal static class SystemInfo
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    private static long altIdle, altKernel, altUser;
    private static bool nvidiaFehlt;

    /// <summary>Belegter und gesamter Arbeitsspeicher in GB.</summary>
    public static (double Belegt, double Gesamt) Ram()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return (0, 0);
        const double gb = 1024.0 * 1024 * 1024;
        return ((m.ullTotalPhys - m.ullAvailPhys) / gb, m.ullTotalPhys / gb);
    }

    /// <summary>CPU-Last in Prozent seit dem letzten Aufruf.</summary>
    public static double? Cpu()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        long dIdle = idle - altIdle, dGesamt = (kernel - altKernel) + (user - altUser);   // kernel enthält idle
        bool erster = altKernel == 0;
        altIdle = idle; altKernel = kernel; altUser = user;
        if (erster || dGesamt <= 0) return null;
        return Math.Clamp(100.0 * (dGesamt - dIdle) / dGesamt, 0, 100);
    }

    public static bool NvidiaFehlt => nvidiaFehlt;

    public static async Task<GpuInfo?> GpuAsync()
    {
        if (nvidiaFehlt) return null;
        string exe = Path.Combine(Environment.SystemDirectory, "nvidia-smi.exe");
        if (!File.Exists(exe)) exe = "nvidia-smi";
        Process? p = null;
        try
        {
            p = Process.Start(new ProcessStartInfo(exe,
                "--query-gpu=name,utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw --format=csv,noheader,nounits")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            if (p == null) return null;
            using var cts = new CancellationTokenSource(4000);
            string text = await p.StandardOutput.ReadToEndAsync(cts.Token);
            await p.WaitForExitAsync(cts.Token);

            string? zeile = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (zeile == null) return null;
            string[] t = zeile.Split(',', StringSplitOptions.TrimEntries);
            if (t.Length < 6) return null;
            return new GpuInfo(t[0], Ganz(t[1]) ?? 0, Ganz(t[2]) ?? 0, Ganz(t[3]) ?? 0, Ganz(t[4]), Komma(t[5]));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            nvidiaFehlt = true;   // nvidia-smi nicht vorhanden
            return null;
        }
        catch
        {
            try { if (p is { HasExited: false }) p.Kill(); } catch { }
            return null;
        }
        finally
        {
            p?.Dispose();
        }
    }

    private static int? Ganz(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? (int)Math.Round(d) : null;

    private static double? Komma(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
}
