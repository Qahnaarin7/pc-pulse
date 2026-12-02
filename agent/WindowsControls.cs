using System.Management;
using System.Runtime.InteropServices;

sealed record SystemControls(int? Brightness, int? Volume);
sealed record SystemChange(string Control, int Value);
sealed record SystemResult(bool Applied, SystemControls Controls);

static class WindowsControls
{
    private static readonly object Gate = new();
    private static readonly Guid AudioEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid EndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    internal static SystemControls Read()
    {
        lock (Gate) return new SystemControls(ReadBrightness(), Audio(null));
    }

    internal static SystemResult Apply(SystemChange change)
    {
        lock (Gate)
        {
            var applied = change.Value is >= 0 and <= 100 && (change.Control switch
            {
                "brightness" => SetBrightness(change.Value),
                "volume" => Audio(change.Value) == change.Value,
                _ => false
            });
            var current = Read();
            if (applied && change.Control == "brightness" && current.Brightness != change.Value)
            {
                Thread.Sleep(80);
                current = current with { Brightness = ReadBrightness() };
                applied = current.Brightness == change.Value;
            }
            return new SystemResult(applied, current);
        }
    }

    private static int? ReadBrightness()
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi",
                "SELECT CurrentBrightness FROM WmiMonitorBrightness WHERE Active = TRUE");
            using var results = search.Get();
            foreach (ManagementObject monitor in results)
            {
                using (monitor)
                    return monitor["CurrentBrightness"] is byte brightness ? brightness : null;
            }
        }
        catch (Exception error) when (error is ManagementException or COMException or UnauthorizedAccessException) { }
        return null;
    }

    private static bool SetBrightness(int value)
    {
        try
        {
            using var search = new ManagementObjectSearcher(@"root\wmi",
                "SELECT * FROM WmiMonitorBrightnessMethods WHERE Active = TRUE");
            using var results = search.Get();
            foreach (ManagementObject monitor in results)
            {
                using (monitor)
                using (var args = monitor.GetMethodParameters("WmiSetBrightness"))
                {
                    args["Timeout"] = 0u;
                    args["Brightness"] = (byte)value;
                    using var result = monitor.InvokeMethod("WmiSetBrightness", args, null);
                    return result is null || !result.Properties.Cast<PropertyData>().Any(property =>
                        property.Name == "ReturnValue" && Convert.ToInt64(property.Value) != 0);
                }
            }
        }
        catch (Exception error) when (error is ManagementException or COMException or UnauthorizedAccessException) { }
        return false;
    }

    private static int? Audio(int? value)
    {
        IAudioDevices? devices = null;
        IAudioDevice? device = null;
        IEndpointVolume? volume = null;
        try
        {
            devices = (IAudioDevices?)Activator.CreateInstance(Type.GetTypeFromCLSID(AudioEnumerator, true)!);
            if (devices is null || devices.GetDefaultAudioEndpoint(0, 1, out device) < 0)
                return null;
            var iid = EndpointVolume;
            if (device.Activate(ref iid, 23, 0, out volume) < 0)
                return null;
            if (value is { } percent && volume.SetMasterVolumeLevelScalar(percent / 100f, 0) < 0)
                return null;
            return volume.GetMasterVolumeLevelScalar(out var scalar) < 0 ? null : (int)Math.Round(scalar * 100);
        }
        catch (COMException) { return null; }
        finally
        {
            if (volume is not null) Marshal.ReleaseComObject(volume);
            if (device is not null) Marshal.ReleaseComObject(device);
            if (devices is not null) Marshal.ReleaseComObject(devices);
        }
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IAudioDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint classContext, nint parameters, out IEndpointVolume endpoint);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(nint notify);
        [PreserveSig] int UnregisterControlChangeNotify(nint notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float decibels, nint context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float scalar, nint context);
        [PreserveSig] int GetMasterVolumeLevel(out float decibels);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float scalar);
    }
}
