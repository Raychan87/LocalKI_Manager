using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Local_KI_Manager;

internal sealed record GpuInfo(string Name, int Last, int VramUsedMb, int VramTotalMb, int? Temperature, double? Watt);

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

    private static long prevIdle, prevKernel, prevUser;
    private static bool nvidiaMissing;

    /// <summary>Belegter und gesamter Arbeitsspeicher in GB.</summary>
    public static (double Used, double Total) Ram()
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
        long dIdle = idle - prevIdle, dTotal = (kernel - prevKernel) + (user - prevUser);   // kernel enthält idle
        bool firstOne = prevKernel == 0;
        prevIdle = idle; prevKernel = kernel; prevUser = user;
        if (firstOne || dTotal <= 0) return null;
        return Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    public static bool NvidiaMissing => nvidiaMissing;

    public static async Task<GpuInfo?> GpuAsync()
    {
        if (nvidiaMissing) return null;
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

            string? textLine = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (textLine == null) return null;
            string[] t = textLine.Split(',', StringSplitOptions.TrimEntries);
            if (t.Length < 6) return null;
            return new GpuInfo(t[0], Whole(t[1]) ?? 0, Whole(t[2]) ?? 0, Whole(t[3]) ?? 0, Whole(t[4]), Comma(t[5]));
        }
        catch (System.ComponentModel.Win32Exception)
        {
            nvidiaMissing = true;   // nvidia-smi nicht vorhanden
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

    private static int? Whole(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? (int)Math.Round(d) : null;

    private static double? Comma(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : null;
}
