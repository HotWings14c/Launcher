using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Launcher;

/// <summary>One reading of the PC's hardware. Null means "not available on this PC".</summary>
public sealed class HardwareSnapshot
{
    public string CpuName { get; set; } = "CPU";
    public double CpuLoad { get; set; }
    public double? CpuTemp { get; set; }
    public string GpuName { get; set; } = "GPU";
    public double? GpuLoad { get; set; }
    public double? GpuTemp { get; set; }
    public double RamUsedGb { get; set; }
    public double RamTotalGb { get; set; }
    public double? VramUsedGb { get; set; }
    public double? VramTotalGb { get; set; }
    public double? CpuFanRpm { get; set; }
    public double? GpuFan { get; set; }
    public bool GpuFanIsPercent { get; set; }
    public bool SensorAppRunning { get; set; }
    public double[] CpuHistory { get; set; } = Array.Empty<double>();
    public double[] GpuHistory { get; set; } = Array.Empty<double>();
}

/// <summary>
/// Reads CPU, memory and GPU stats without admin rights:
/// CPU load and RAM from Windows, NVIDIA GPUs through the driver's NVML library,
/// other GPUs through Windows performance counters, and CPU temperature / fan speeds
/// from LibreHardwareMonitor when it's running (Windows has no driver-free way to read those).
/// </summary>
public sealed class HardwareMonitor
{
    const int HistoryLength = 40;
    readonly Queue<double> cpuHistory = new(), gpuHistory = new();
    long prevIdle, prevKernel, prevUser;
    string? cpuName, gpuName;
    double? vramTotalFallback;
    DateTime sensorsRetryAt = DateTime.MinValue;

    public HardwareSnapshot? Last { get; private set; }

    public HardwareSnapshot Read()
    {
        var s = new HardwareSnapshot
        {
            CpuName = cpuName ??= ReadCpuName(),
            CpuLoad = ReadCpuLoad()
        };
        ReadMemory(s);

        if (!ReadNvidia(s)) ReadGpuCounters(s);
        if (s.GpuName == "GPU") s.GpuName = gpuName ??= ReadGpuName();
        if (s.VramTotalGb == null && s.VramUsedGb != null) s.VramTotalGb = vramTotalFallback ??= ReadVramTotalGb();

        ReadSensorApp(s);

        Push(cpuHistory, s.CpuLoad);
        if (s.GpuLoad is double g) Push(gpuHistory, g);
        s.CpuHistory = cpuHistory.ToArray();
        s.GpuHistory = gpuHistory.ToArray();
        return Last = s;
    }

    static void Push(Queue<double> q, double v)
    {
        q.Enqueue(v);
        while (q.Count > HistoryLength) q.Dequeue();
    }

    // ------------------------------------------------------------ CPU and memory

    [DllImport("kernel32.dll")]
    static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX status);

    double ReadCpuLoad()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return 0;
        long dIdle = idle - prevIdle, total = (kernel - prevKernel) + (user - prevUser);
        var first = prevKernel == 0;
        prevIdle = idle; prevKernel = kernel; prevUser = user;
        if (first || total <= 0) return 0;
        return Math.Clamp((total - dIdle) * 100.0 / total, 0, 100);
    }

    static void ReadMemory(HardwareSnapshot s)
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return;
        s.RamTotalGb = m.ullTotalPhys / 1073741824.0;
        s.RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / 1073741824.0;
    }

    static string ReadCpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            var name = (key?.GetValue("ProcessorNameString") as string)?.Trim();
            return string.IsNullOrEmpty(name) ? "CPU" : name;
        }
        catch { return "CPU"; }
    }

    // ------------------------------------------------------------ NVIDIA (NVML ships with the driver)

    [StructLayout(LayoutKind.Sequential)] struct NvmlUtilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct NvmlMemory { public ulong Total, Free, Used; }

    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization util);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint speed);

    bool? nvmlReady;
    IntPtr nvDevice;

    bool ReadNvidia(HardwareSnapshot s)
    {
        try
        {
            if (nvmlReady == null)
            {
                nvmlReady = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out nvDevice) == 0;
                if (nvmlReady == true)
                {
                    var buffer = new byte[96];
                    if (nvmlDeviceGetName(nvDevice, buffer, (uint)buffer.Length) == 0)
                        gpuName = System.Text.Encoding.ASCII.GetString(buffer).TrimEnd('\0').Trim();
                }
            }
            if (nvmlReady != true) return false;

            s.GpuName = gpuName ?? "NVIDIA GPU";
            if (nvmlDeviceGetUtilizationRates(nvDevice, out var util) == 0) s.GpuLoad = util.Gpu;
            if (nvmlDeviceGetTemperature(nvDevice, 0, out var temp) == 0) s.GpuTemp = temp;
            if (nvmlDeviceGetMemoryInfo(nvDevice, out var mem) == 0)
            {
                s.VramTotalGb = mem.Total / 1073741824.0;
                s.VramUsedGb = mem.Used / 1073741824.0;
            }
            if (nvmlDeviceGetFanSpeed(nvDevice, out var fan) == 0) { s.GpuFan = fan; s.GpuFanIsPercent = true; }
            return true;
        }
        catch
        {
            nvmlReady = false; // no NVIDIA driver
            return false;
        }
    }

    // ------------------------------------------------------------ Other GPUs (Windows performance counters)

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string? source, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    const uint PDH_FMT_DOUBLE = 0x200, PDH_FMT_NOCAP100 = 0x8000, PDH_MORE_DATA = 0x800007D2;

    IntPtr pdhQuery, gpuLoadCounter, vramCounter;
    bool pdhFailed;

    void ReadGpuCounters(HardwareSnapshot s)
    {
        if (pdhFailed) return;
        try
        {
            if (pdhQuery == IntPtr.Zero)
            {
                if (PdhOpenQuery(null, IntPtr.Zero, out pdhQuery) != 0) { pdhFailed = true; return; }
                PdhAddEnglishCounter(pdhQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out gpuLoadCounter);
                PdhAddEnglishCounter(pdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out vramCounter);
                PdhCollectQueryData(pdhQuery);
                return; // rates need two samples
            }
            PdhCollectQueryData(pdhQuery);
            if (Values(gpuLoadCounter) is { Count: > 0 } loads) s.GpuLoad = Math.Clamp(loads.Sum(), 0, 100);
            if (Values(vramCounter) is { Count: > 0 } used) s.VramUsedGb = used.Max() / 1073741824.0;
        }
        catch { pdhFailed = true; }
    }

    static List<double>? Values(IntPtr counter)
    {
        if (counter == IntPtr.Zero) return null;
        uint size = 0;
        if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, IntPtr.Zero) != PDH_MORE_DATA) return null;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out var count, buffer) != 0) return null;
            // PDH_FMT_COUNTERVALUE_ITEM: name pointer, then { status, (padding), double }
            int itemSize = IntPtr.Size == 8 ? 24 : 16, statusOffset = IntPtr.Size, valueOffset = IntPtr.Size == 8 ? 16 : 8;
            var list = new List<double>((int)count);
            for (int i = 0; i < count; i++)
            {
                var item = buffer + i * itemSize;
                if (Marshal.ReadInt32(item, statusOffset) != 0) continue;
                list.Add(BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, valueOffset)));
            }
            return list;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE info, uint flags);

    static string ReadGpuName()
    {
        try
        {
            for (uint i = 0; i < 8; i++)
            {
                var d = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
                if (!EnumDisplayDevices(null, i, ref d, 0)) break;
                if ((d.StateFlags & 0x4) != 0 && !string.IsNullOrWhiteSpace(d.DeviceString)) return d.DeviceString.Trim(); // primary
            }
        }
        catch { }
        return "GPU";
    }

    static double? ReadVramTotalGb()
    {
        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
            if (cls == null) return null;
            double best = 0;
            foreach (var sub in cls.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
            {
                try
                {
                    using var key = cls.OpenSubKey(sub);
                    var v = key?.GetValue("HardwareInformation.qwMemorySize");
                    var bytes = v switch { long l => l, int i => (uint)i, byte[] b when b.Length >= 8 => BitConverter.ToInt64(b), byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b), _ => 0 };
                    best = Math.Max(best, bytes / 1073741824.0);
                }
                catch { }
            }
            return best > 0 ? best : null;
        }
        catch { return null; }
    }

    // ------------------------------------------------------------ CPU temperature and fans (LibreHardwareMonitor)

    void ReadSensorApp(HardwareSnapshot s)
    {
        if (DateTime.Now < sensorsRetryAt) return;
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\LibreHardwareMonitor",
                "SELECT Identifier, Name, SensorType, Value FROM Sensor");
            double? cpuTempPreferred = null, cpuTempMax = null, gpuTemp = null, cpuFan = null, firstFan = null, gpuFan = null;
            foreach (ManagementObject o in searcher.Get())
            {
                using (o)
                {
                    var id = (o["Identifier"] as string ?? "").ToLowerInvariant();
                    var name = o["Name"] as string ?? "";
                    var type = o["SensorType"] as string ?? "";
                    var value = Convert.ToDouble(o["Value"] ?? 0.0);

                    if (type == "Temperature" && id.Contains("cpu") && !id.Contains("gpu"))
                    {
                        if (name is "CPU Package" or "Core (Tctl/Tdie)" or "Core (Tctl)" or "Core (Tdie)") cpuTempPreferred = value;
                        cpuTempMax = Math.Max(cpuTempMax ?? 0, value);
                    }
                    else if (type == "Temperature" && id.Contains("/gpu") && name == "GPU Core") gpuTemp = value;
                    else if (type == "Fan" && id.Contains("/gpu")) gpuFan ??= value;
                    else if (type == "Fan" && value > 0)
                    {
                        if (name.Contains("CPU", StringComparison.OrdinalIgnoreCase)) cpuFan ??= value;
                        firstFan ??= value;
                    }
                }
            }
            s.SensorAppRunning = true;
            s.CpuTemp = cpuTempPreferred ?? cpuTempMax;
            s.GpuTemp ??= gpuTemp;
            s.CpuFanRpm = cpuFan ?? firstFan;
            if (gpuFan != null) { s.GpuFan = gpuFan; s.GpuFanIsPercent = false; }
        }
        catch
        {
            sensorsRetryAt = DateTime.Now.AddSeconds(20); // not running; check again later
        }
    }
}
