using Microsoft.Win32;
using System.Runtime.InteropServices;

static class GigabytePower
{
    internal static bool Notify(int mode)
    {
        const string source = "PowerBIOSServer_Out";
        using var registration = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\EventLog\OutLog\" + source);
        if (registration is null)
            return false;
        var handle = RegisterEventSourceW(null, source);
        if (handle == 0)
            return false;
        try { return ReportEventW(handle, 4, 0, 0, 0, 1, 0, [$"clevocc30^101^{mode}"], 0); }
        finally { DeregisterEventSource(handle); }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint RegisterEventSourceW(string? server, string source);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReportEventW(nint source, ushort type, ushort category, uint eventId, nint user,
        ushort count, uint size, [MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.LPWStr)] string[] values, nint data);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeregisterEventSource(nint source);
}
