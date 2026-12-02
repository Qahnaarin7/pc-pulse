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
        "PcPulse.Desktop",
        // Desktop apps that draw their UI on the GPU but are not games or 3D tools.
        "claude", "ChatGPT", "Codex", "Code", "Discord", "Slack", "ms-teams", "Teams", "Telegram", "Spotify",
        "msedgewebview2", "Notion", "Figma"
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

        // Only the foreground application counts as a game or 3D program. Background apps that render their UI
        // on the GPU (browsers, chat clients, launchers) must not hold the keyboard in temperature colours.
        // A process that was foreground when it loaded the GPU stays tracked while it keeps rendering (Alt+Tab).
        var foreground = ForegroundProcess();
        var loads = new Dictionary<int, double>();
        for (var index = 0; index < count; index++)
        {
            var item = Marshal.PtrToStructure<CounterItem>(buffer + index * ItemSize);
            if (item.Status > 1 || !double.IsFinite(item.Value) || item.Value < Gpu3DActivityPolicy.EndPercent ||
                !TryGetProcess(Marshal.PtrToStringUni(item.Name), out var pid))
                continue;
            loads[pid] = Math.Max(loads.GetValueOrDefault(pid), item.Value);
        }
        if (loads.Count > 0 && (foreground > 4 || tracked != 0))
        {
            // Chromium/Electron apps and some engines render in a child GPU process: attribute it to the parent
            // window's process, both for the foreground app and for a tracked game behind Alt+Tab.
            var parents = ParentMap();
            foreach (var pid in loads.Keys.ToArray())
            {
                if (!parents.TryGetValue(pid, out var parent) || parent == pid)
                    continue;
                if (parent == foreground || parent == tracked)
                    loads[parent] = Math.Max(loads.GetValueOrDefault(parent), loads[pid]);
            }
        }
        return SelectLoad(loads, foreground, ref tracked, IsWindowsProcess);
    }

    private static Dictionary<int, int> ParentMap()
    {
        var map = new Dictionary<int, int>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1)
            return map;
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
                map[(int)entry.ProcessId] = (int)entry.ParentProcessId;
        }
        finally { CloseHandle(snapshot); }
        return map;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, ProcessId;
        public nint DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);

    private int tracked;

    internal static double SelectLoad(IReadOnlyDictionary<int, double> loads, int foreground, ref int tracked, Func<int, bool> ignored)
    {
        if (foreground > 4 && !ignored(foreground) && loads.GetValueOrDefault(foreground) >= Gpu3DActivityPolicy.StartPercent)
            tracked = foreground;
        if (tracked != 0 && (!loads.ContainsKey(tracked) || ignored(tracked)))
            tracked = 0;
        double peak = 0;
        foreach (var (pid, value) in loads)
        {
            if ((pid == foreground || pid == tracked) && !ignored(pid))
                peak = Math.Max(peak, value);
        }
        return peak;
    }

    private static int ForegroundProcess()
    {
        var window = GetForegroundWindow();
        return window != 0 && GetWindowThreadProcessId(window, out var pid) != 0 ? (int)pid : 0;
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint pid);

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
    internal const double StartPercent = 5;
    private int consecutive;
    public bool Active { get; private set; }

    public void Update(double? percent)
    {
        var transition = Active ? !(percent >= EndPercent) : percent >= StartPercent;
        consecutive = transition ? consecutive + 1 : 0;
        if (consecutive < (Active ? 4 : 2))
            return;
        Active = !Active;
        consecutive = 0;
    }
}
