using System.Runtime.InteropServices;
using System.Xml.Linq;

sealed record OemKeyboard(int Red, int Green, int Blue, int Brightness, bool TimerEnabled, int TimerSeconds);
sealed record OemCharge(string Mode, int Start, int Stop, int[] StartChoices, int[] StopChoices);
sealed record OemFanPoint(int Temperature, int Duty);
sealed record OemFanProfile(string Name, OemFanPoint[] Cpu, OemFanPoint[] Gpu);
sealed record OemFanDuty(int? CpuPercent, int? GpuPercent);
sealed record OemSwitches(bool? Webcam, bool? Touchpad, bool? Airplane);
sealed record OemControls(OemKeyboard? Keyboard, OemCharge? Charge, string? Power, OemFanProfile[] FanProfiles,
    OemFanDuty? FanDuty = null, OemSwitches? Switches = null);
sealed record OemChange(OemKeyboard? Keyboard = null, string? ChargeMode = null, int Start = 0, int Stop = 0,
    string? Power = null, OemFanProfile? Fan = null, string? Switch = null, bool SwitchOn = false);
sealed record OemResult(bool Applied, string? Error, OemControls? Controls);

sealed partial class GigabyteCooling
{
    private const string FanProfilesPath = @"C:\ComboKey\profile_Fan.xml";
    private nint extendedLibrary;
    private ExtendedCommand? extendedCommand;
    private WriteSetting? writeSetting;
    private static readonly byte[] BrightnessValues = [0, 47, 95, 143, 191];

    internal OemControls ReadControls() => new(ReadKeyboard(), ReadCharge(), PowerName(ReadSettingByte(1, 1)), ReadProfiles(),
        ReadFanDuty(), ReadSwitches());

    // Clevo WMI commands, documented in tuxedo-drivers (clevo_interfaces.h).
    private const int GetFanInfo1 = 0x63, GetFanInfo2 = 0x64;
    private const int GetWebcam = 0x06, GetAirplane = 0x07, GetTouchpad = 0x09;
    private const int SetWebcam = 0x22, SetTouchpad = 0x2A;

    private OemFanDuty? ReadFanDuty()
    {
        int? Duty(int command) => ReadInteger(command) is int raw && (raw & 0xFF) is var duty ? (int)Math.Round(duty * 100 / 255.0) : null;
        var cpu = Duty(GetFanInfo1);
        var gpu = Duty(GetFanInfo2);
        return cpu is null && gpu is null ? null : new OemFanDuty(cpu, gpu);
    }

    private bool? ReadSwitch(int command) => ReadInteger(command) is int raw && (raw & 0xFF) is 0 or 1 ? (raw & 0xFF) == 1 : null;

    private OemSwitches? ReadSwitches()
    {
        var switches = new OemSwitches(ReadSwitch(GetWebcam), ReadSwitch(GetTouchpad), ReadSwitch(GetAirplane));
        return switches is { Webcam: null, Touchpad: null, Airplane: null } ? null : switches;
    }

    private string? ApplySwitch(string name, bool on)
    {
        var (get, set) = name switch
        {
            "webcam" => (GetWebcam, SetWebcam),
            "touchpad" => (GetTouchpad, SetTouchpad),
            _ => (0, 0)
        };
        if (get == 0)
            return "invalid";
        // Only write when the state reads back as a clean on/off value; confirm, otherwise restore.
        if (ReadSwitch(get) is not bool before)
            return "unsupported";
        if (before == on)
            return null;
        if (WriteInteger(set, on ? 1u : 0u))
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                Thread.Sleep(60);
                if (ReadSwitch(get) == on)
                    return null;
            }
        }
        WriteInteger(set, before ? 1u : 0u);
        return "unconfirmed";
    }

    internal OemResult ApplyControls(OemChange change, bool keyboardTemperature, bool thermalBusy)
    {
        var count = (change.Keyboard is null ? 0 : 1) + (change.ChargeMode is null ? 0 : 1) +
            (change.Power is null ? 0 : 1) + (change.Fan is null ? 0 : 1) + (change.Switch is null ? 0 : 1);
        if (count != 1)
            return new OemResult(false, "invalid", null);
        string? error;
        if (change.Keyboard is { } keyboard)
            error = ApplyKeyboard(keyboard, keyboardTemperature);
        else if (change.ChargeMode is { } charge)
            error = ApplyCharge(charge, change.Start, change.Stop);
        else if (change.Power is { } power)
            error = thermalBusy ? "thermal" : ApplyPower(power);
        else if (change.Switch is { } toggle)
            error = ApplySwitch(toggle, change.SwitchOn);
        else
            error = thermalBusy ? "thermal" : SaveFan(change.Fan!);
        return new OemResult(error is null, error, ReadControls());
    }

    private byte[]? Setting(int page, int offset, int length)
    {
        var data = new byte[length];
        return readSetting(page, offset, length, data) == SettingReadSucceeded ? data : null;
    }

    private bool Store(int page, int offset, byte[] bytes)
    {
        writeSetting ??= Resolve<WriteSetting>("WriteAppSettings");
        return writeSetting(page, offset, bytes.Length, bytes) == 1 &&
            Setting(page, offset, bytes.Length) is { } readback && readback.AsSpan().SequenceEqual(bytes);
    }

    private bool Send(int command, byte subtype, uint value)
    {
        var bytes = new[] { (byte)value, (byte)(value >> 8), (byte)(value >> 16), subtype };
        return writeCommand(command, bytes, bytes.Length) == command;
    }

    private byte[]? Package(byte[] input)
    {
        if (extendedLibrary == 0)
        {
            try
            {
                var path = GigabytePackage.FindLibrary();
                if (path is null)
                    return null;
                extendedLibrary = LoadLibraryEx(path, 0, 0x100 | 0x800);
                if (extendedLibrary == 0)
                    return null;
                if (NativeLibrary.TryGetExport(extendedLibrary, "SetDCHU_DataEx", out var address))
                    extendedCommand = Marshal.GetDelegateForFunctionPointer<ExtendedCommand>(address);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or EntryPointNotFoundException)
            {
                return null;
            }
        }
        if (extendedCommand is null)
            return null;
        var packet = new byte[256];
        input.CopyTo(packet, 0);
        var response = new byte[256];
        return extendedCommand(4, packet, packet.Length, response) == 4 ? response : null;
    }

    private OemKeyboard? ReadKeyboard()
    {
        if (!SupportsKeyboard || Setting(2, 35, 5) is not { } options || Setting(2, 80, 4) is not { } lighting)
            return null;
        return new OemKeyboard(lighting[1], lighting[2], lighting[3], lighting[0] == 0 ? 0 : Math.Clamp((int)options[0], 1, 4),
            options[1] != 0, (options[2] * 60 + options[3]) * 60 + options[4]);
    }

    private string? ApplyKeyboard(OemKeyboard requested, bool thermalColor)
    {
        if (requested is not { Red: >= 0 and <= 255, Green: >= 0 and <= 255, Blue: >= 0 and <= 255,
                Brightness: >= 0 and <= 4, TimerSeconds: >= 0 and <= 65535 } || requested.TimerEnabled && requested.TimerSeconds < 5)
            return "invalid";
        if (ReadKeyboard() is not { } old)
            return "unsupported";
        if (requested == old)
            return null;
        if (WriteKeyboard(old, requested, thermalColor) && ReadKeyboard() == requested)
            return null;
        WriteKeyboard(requested, old, thermalColor);
        return "unconfirmed";
    }

    private bool WriteKeyboard(OemKeyboard old, OemKeyboard requested, bool thermalColor)
    {
        if ((old.Red, old.Green, old.Blue) != (requested.Red, requested.Green, requested.Blue))
        {
            var color = new KeyboardColor((byte)requested.Red, (byte)requested.Green, (byte)requested.Blue);
            if (!Store(2, 81, [color.Red, color.Green, color.Blue]) || !thermalColor && !SetKeyboardColor(color))
                return false;
        }
        if ((old.TimerEnabled, old.TimerSeconds) != (requested.TimerEnabled, requested.TimerSeconds))
        {
            var seconds = requested.TimerSeconds;
            if (!Send(121, 24, requested.TimerEnabled ? ((uint)seconds << 8) | 255 : 0) ||
                !Store(2, 36, [requested.TimerEnabled ? (byte)1 : (byte)0, (byte)(seconds / 3600),
                    (byte)(seconds / 60 % 60), (byte)(seconds % 60)]))
                return false;
        }
        if (old.Brightness == requested.Brightness)
            return true;
        if (requested.Brightness > 0 && !Store(2, 35, [(byte)requested.Brightness]))
            return false;
        return Send(103, 244, BrightnessValues[requested.Brightness]) && Store(2, 80, [requested.Brightness > 0 ? (byte)1 : (byte)0]);
    }

    private OemCharge? ReadCharge()
    {
        if (Package([30]) is not { } packet || packet[0] > 1 || packet[1] >= packet[2] || packet[2] > 100)
            return null;
        var starts = packet.Skip(16).Take(16).Where(value => value is > 0 and <= 100).Select(value => (int)value).ToArray();
        var stops = packet.Skip(32).Take(16).Where(value => value is > 0 and <= 100).Select(value => (int)value).ToArray();
        if (starts.Length == 0 || stops.Length == 0)
            return null;
        var mode = packet[0] == 0 ? "maximum" : ReadSettingByte(1, 46) == 1 ? "recommended" : "custom";
        return new OemCharge(mode, packet[1], packet[2], starts, stops);
    }

    private string? ApplyCharge(string mode, int start, int stop)
    {
        if (ReadCharge() is not { } old)
            return "unsupported";
        byte choice;
        switch (mode)
        {
            case "maximum": choice = 0; start = old.StartChoices.Max(); stop = 100; break;
            case "recommended": choice = 1; start = 70; stop = 80; break;
            case "custom": choice = 2; break;
            default: return "invalid";
        }
        if (!old.StartChoices.Contains(start) || !old.StopChoices.Contains(stop) || start >= stop)
            return "invalid";
        if (old.Mode == mode && old.Start == start && old.Stop == stop)
            return null;
        if (Package([31, choice == 0 ? (byte)0 : (byte)1, (byte)start, (byte)stop]) is not null &&
            Store(1, 46, [choice]) && ReadCharge() is { } read && read.Mode == mode && read.Start == start && read.Stop == stop)
            return null;
        Package([31, old.Mode == "maximum" ? (byte)0 : (byte)1, (byte)old.Start, (byte)old.Stop]);
        Store(1, 46, [old.Mode == "maximum" ? (byte)0 : old.Mode == "recommended" ? (byte)1 : (byte)2]);
        return "unconfirmed";
    }

    private static string? PowerName(byte? value) => value switch
    {
        0 or 4 => "quiet", 2 => "performance", 3 => "entertainment", _ => null
    };

    private string? ApplyPower(string power)
    {
        if (PowerName(ReadSettingByte(1, 1)) == power)
            return null;
        var mode = power switch { "quiet" => 0, "performance" => 2, "entertainment" => 3, _ => -1 };
        if (mode < 0)
            return "invalid";
        if (!GigabytePower.Notify(mode))
            return "unsupported";
        for (var attempt = 0; attempt < 10; attempt++)
        {
            Thread.Sleep(100);
            if (PowerName(ReadSettingByte(1, 1)) == power)
                return null;
        }
        return "unconfirmed";
    }

    private static OemFanProfile[] ReadProfiles()
    {
        try
        {
            var file = XDocument.Load(FanProfilesPath);
            return (file.Root?.Elements("Profile") ?? []).Select(profile => new OemFanProfile((string?)profile.Attribute("Name") ?? "",
                ParseFan(profile, 0), ParseFan(profile, 1))).Where(p => p.Cpu.Length == 10 && p.Gpu.Length == 10).ToArray();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException)
        {
            return [];
        }
    }

    private static OemFanPoint[] ParseFan(XElement profile, int module) => profile.Elements("CustomFan")
        .Where(point => (int?)point.Attribute("FanModule") == module).OrderBy(point => (int?)point.Attribute("index"))
        .Select(point => new OemFanPoint((int?)point.Attribute("temp") ?? -1, (int?)point.Attribute("duty") ?? -1)).ToArray();

    private string? SaveFan(OemFanProfile requested)
    {
        if (!ValidCurve(requested.Cpu) || !ValidCurve(requested.Gpu))
            return "invalid";
        try
        {
            var file = XDocument.Load(FanProfilesPath);
            var entry = file.Root?.Elements("Profile").SingleOrDefault(p => (string?)p.Attribute("Name") == requested.Name);
            if (entry is null)
                return "unsupported";
            if (ParseFan(entry, 0).SequenceEqual(requested.Cpu) && ParseFan(entry, 1).SequenceEqual(requested.Gpu))
                return null;
            if (ReadSettingByte(4, 5) == 6 && PowerName(ReadSettingByte(1, 1)) == requested.Name)
                return "active-curve";
            var temp = Path.Combine(Path.GetDirectoryName(FanProfilesPath)!, Guid.NewGuid() + ".tmp");
            try
            {
                foreach (var point in entry.Elements("CustomFan"))
                {
                    if ((int?)point.Attribute("index") is not int index || index is < 0 or >= 10 ||
                        (int?)point.Attribute("FanModule") is not int module || module is not (0 or 1))
                        return "invalid";
                    var updated = (module == 0 ? requested.Cpu : requested.Gpu)[index];
                    point.SetAttributeValue("temp", updated.Temperature);
                    point.SetAttributeValue("duty", updated.Duty);
                }
                file.Save(temp);
                if (!File.Exists(Path.Combine(PairingIdentity.StateDirectory, "oem-original-fan-profile.xml")))
                    File.Copy(FanProfilesPath, Path.Combine(PairingIdentity.StateDirectory, "oem-original-fan-profile.xml"));
                File.Replace(temp, FanProfilesPath, null);
                return null;
            }
            finally { File.Delete(temp); }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Xml.XmlException or FormatException)
        {
            return "unconfirmed";
        }
    }

    private static bool ValidCurve(OemFanPoint[]? points) => points is { Length: 10 } &&
        points.All(point => point is { Temperature: >= 25 and <= 100, Duty: >= 0 and <= 100 } &&
            (point.Temperature < 85 || point.Duty >= 70)) && points[^1] is { Temperature: 100, Duty: 100 } &&
        points.Zip(points.Skip(1)).All(pair => pair.First.Temperature < pair.Second.Temperature && pair.First.Duty <= pair.Second.Duty);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int ExtendedCommand(int command, [In] byte[] buffer, int size, [Out] byte[] output);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int WriteSetting(int page, int offset, int size, [In] byte[] buffer);
}
