using System.Diagnostics;
using System.Runtime.InteropServices;

sealed class Gpu3DActivity : IDisposable
{
    private const uint MoreData = 0x800007D2;
    private const uint NoInstances = 0x800007D1;
    private const uint FormatDouble = 0x00000200;
    private static readonly int ItemSize = Marshal.SizeOf<CounterItem>();
    private static readonly HashSet<string> WindowsProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "sihost", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost",
        "LockApp", "TextInputHost", "Widgets", "ScreenClippingHost", "System", "svchost", "winlogon",
        "PcPulse.Desktop"
    };

    private readonly Gpu3DActivityPolicy policy = new();
    private nint query;
    private nint counter;
    private nint buffer;
    private uint capacity;
    private long retryAt;

    public bool Active => policy.Active;
    public bool Available { get; private set; } = true;

    public void Poll()
    {
        var load = ReadLoad();
        if (load.HasValue)
            Available = true;
        policy.Update(load);
    }

    private double? ReadLoad()
    {
        if (query == 0)
        {
            if (Stopwatch.GetTimestamp() < retryAt)
                return null;
            if (PdhOpenQueryW(null, 0, out query) != 0 ||
                PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out counter) != 0)
                return Unavailable();
            if (!TryCollect())
                return Unavailable();
            return null;
        }

        if (!TryCollect())
            return Unavailable();
        uint size = 0;
        var status = PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out var count, 0);
        if (status == NoInstances || status == 0 && count == 0)
            return 0;
        if (status != MoreData || size > 4 * 1024 * 1024)
            return Unavailable();
        if (size > capacity)
        {
            buffer = buffer == 0 ? Marshal.AllocHGlobal((nint)size) : Marshal.ReAllocHGlobal(buffer, (nint)size);
            capacity = size;
        }
        status = PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out count, buffer);
        if (status == MoreData)
            return null;
        if (status == NoInstances)
            return 0;
        if (status != 0 || count > capacity / ItemSize)
            return Unavailable();

        double peak = 0;
        for (var index = 0; index < count; index++)
        {
            var item = Marshal.PtrToStructure<CounterItem>(buffer + index * ItemSize);
            if (item.Status > 1 || !double.IsFinite(item.Value) || item.Value < Gpu3DActivityPolicy.EndPercent ||
                !TryGetProcess(Marshal.PtrToStringUni(item.Name), out var pid) || IsWindowsProcess(pid))
                continue;
            peak = Math.Max(peak, item.Value);
        }
        return peak;
    }

    private bool TryCollect()
    {
        var status = PdhCollectQueryData(query);
        return status is 0 or NoInstances;
    }

    private double? Unavailable()
    {
        Dispose();
        Available = false;
        retryAt = Stopwatch.GetTimestamp() + 30 * Stopwatch.Frequency;
        return null;
    }

    internal static bool TryGetProcess(string? instance, out int pid)
    {
        pid = 0;
        if (instance is null || !instance.StartsWith("pid_", StringComparison.OrdinalIgnoreCase))
            return false;
        var name = instance.AsSpan();
        var suffix = name.IndexOf('#');
        if (suffix >= 0)
            name = name[..suffix];
        if (!name.EndsWith("_engtype_3D", StringComparison.OrdinalIgnoreCase))
            return false;
        var separator = name[4..].IndexOf('_');
        return separator > 0 && int.TryParse(name.Slice(4, separator), out pid) && pid > 4;
    }

    private static bool IsWindowsProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return WindowsProcesses.Contains(process.ProcessName);
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return true;
        }
    }

    public void Dispose()
    {
        if (query != 0)
            PdhCloseQuery(query);
        Marshal.FreeHGlobal(buffer);
        query = counter = buffer = 0;
        capacity = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem
    {
        public nint Name;
        public uint Status;
        public double Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhOpenQueryW(string? source, nuint userData, out nint query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint PdhAddEnglishCounterW(nint query, string path, nuint userData, out nint counter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(nint query);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(nint counter, uint format, ref uint bufferSize, out uint count, nint buffer);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint query);
}

sealed class Gpu3DActivityPolicy
{
    internal const double EndPercent = 3;
    private int consecutive;
    public bool Active { get; private set; }

    public void Update(double? percent)
    {
        var transition = Active ? !(percent >= EndPercent) : percent >= 5;
        consecutive = transition ? consecutive + 1 : 0;
        if (consecutive < (Active ? 4 : 2))
            return;
        Active = !Active;
        consecutive = 0;
    }
}
