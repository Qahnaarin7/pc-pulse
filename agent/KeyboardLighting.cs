using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

// User-facing keyboard lighting: named profiles with software effects (ported from KbRgb).
// Ownership rule: exactly one writer at a time.
//   * temperature indicator active (3D load)  -> this engine stays silent
//   * KbRgb.exe running                        -> this engine stays silent and reports a conflict
//   * profile mode "oem"                       -> Control Center's stored colour, engine silent
//   * otherwise                                -> this engine writes the colour
sealed record KeyboardEffectProfile(string Name, string Mode, string Color, string Color2, double Speed)
{
    [JsonIgnore]
    public bool IsValid => Name is { Length: > 0 and <= 40 } && KeyboardEffects.Modes.Contains(Mode) &&
        KeyboardEffects.TryParse(Color, out _) && KeyboardEffects.TryParse(Color2, out _) && Speed is >= 0.25 and <= 4;
}

sealed record KeyboardLightingStatus(bool Supported, string Active, KeyboardEffectProfile[] Profiles, string Owner,
    string[] Modes, bool KeyActivity);

sealed record KeyboardLightingChange(string? Activate = null, KeyboardEffectProfile? Save = null, string? Delete = null,
    bool Import = false);

sealed record KeyboardLightingFile(string Active, KeyboardEffectProfile[] Profiles);

static class KeyboardEffects
{
    public static readonly string[] Modes =
        ["oem", "static", "breathing", "rainbow", "pulse", "two-color", "candle", "police", "reactive", "typing"];

    // Effects that need key-press timing. Only the key group and time are used, never the key itself.
    public static bool NeedsKeys(string mode) => mode is "reactive" or "typing";
    public static bool Animated(string mode) => mode is not ("oem" or "static");

    public static bool TryParse(string? value, out KeyboardColor color)
    {
        color = default;
        var hex = value?.Trim().TrimStart('#') ?? "";
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return false;
        color = new KeyboardColor((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    public static string Hex(KeyboardColor c) => $"#{c.Red:X2}{c.Green:X2}{c.Blue:X2}";

    public static KeyboardColor Hsv(double hue, double value = 1)
    {
        hue = (hue % 360 + 360) % 360;
        double x = 1 - Math.Abs(hue / 60 % 2 - 1), r = 0, g = 0, b = 0;
        switch ((int)(hue / 60))
        {
            case 0: r = 1; g = x; break;
            case 1: r = x; g = 1; break;
            case 2: g = 1; b = x; break;
            case 3: g = x; b = 1; break;
            case 4: r = x; b = 1; break;
            default: r = 1; b = x; break;
        }
        return new KeyboardColor(Byte(r * value * 255), Byte(g * value * 255), Byte(b * value * 255));
    }

    public static KeyboardColor Scale(KeyboardColor c, double k) => new(Byte(c.Red * k), Byte(c.Green * k), Byte(c.Blue * k));

    public static KeyboardColor Lerp(KeyboardColor a, KeyboardColor b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return new KeyboardColor(Byte(a.Red + (b.Red - a.Red) * t), Byte(a.Green + (b.Green - a.Green) * t),
            Byte(a.Blue + (b.Blue - a.Blue) * t));
    }

    // The EC ignores pure black, so effects keep a faint glow instead of switching off.
    public static KeyboardColor Visible(KeyboardColor c) =>
        Math.Max(c.Red, Math.Max(c.Green, c.Blue)) < 4 ? new KeyboardColor(4, 4, 4) : c;

    private static byte Byte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);

    public static KeyboardColor GroupColor(KeyGroup group) => group switch
    {
        KeyGroup.Movement => new(255, 0, 0),
        KeyGroup.Digits => new(0, 80, 255),
        KeyGroup.Letters => new(0, 255, 200),
        KeyGroup.Space => new(255, 255, 255),
        KeyGroup.Enter => new(0, 255, 0),
        KeyGroup.Erase => new(255, 100, 0),
        KeyGroup.Function => new(180, 0, 255),
        KeyGroup.Modifier => new(255, 200, 0),
        _ => new(255, 0, 180)
    };

    // Pure frame function: same inputs give the same colour, so effects are testable without hardware.
    public static KeyboardColor Frame(KeyboardEffectProfile profile, double seconds, EffectInputs input)
    {
        TryParse(profile.Color, out var main);
        TryParse(profile.Color2, out var second);
        var t = seconds * profile.Speed;
        var color = profile.Mode switch
        {
            "breathing" => Scale(main, 0.08 + 0.92 * (0.5 - 0.5 * Math.Cos(t * 2 * Math.PI / 4))),
            "rainbow" => Hsv(t * 40),
            "pulse" => Scale(main, Heartbeat(t % 1.2 / 1.2)),
            "two-color" => Lerp(main, second, 0.5 - 0.5 * Math.Cos(t * 2 * Math.PI / 5)),
            "candle" => Scale(new KeyboardColor(255, 110, 10), input.Candle),
            "police" => Police(t),
            "reactive" => Lerp(Scale(main, 0.12), input.FlashColor, input.FlashLevel),
            "typing" => Hsv(230 - 230 * input.Heat, 0.35 + 0.65 * Math.Max(input.Heat, 0.15)),
            _ => main
        };
        return Visible(color);
    }

    private static double Heartbeat(double p) =>
        p < 0.08 ? p / 0.08 : p < 0.2 ? 1 - (p - 0.08) / 0.12 * 0.6 :
        p < 0.28 ? 0.4 + (p - 0.2) / 0.08 * 0.5 : p < 0.5 ? 0.9 - (p - 0.28) / 0.22 * 0.82 : 0.08;

    private static KeyboardColor Police(double t)
    {
        var p = t * 1.5 % 2;
        var phase = p % 1;
        var on = phase < 0.15 || phase is > 0.3 and < 0.45;
        return !on ? new KeyboardColor(4, 0, 4) : p < 1 ? new KeyboardColor(255, 0, 0) : new KeyboardColor(0, 0, 255);
    }

    public static KeyboardEffectProfile[] Defaults() =>
    [
        new("Control Center", "oem", "#FFFFFF", "#FFFFFF", 1),
        new("Блакитний", "static", "#0096FF", "#FF0078", 1),
        new("Дихання", "breathing", "#9747FF", "#FF0078", 1),
        new("Веселка", "rainbow", "#FF0000", "#0000FF", 1),
        new("Реакція на клавіші", "reactive", "#0096FF", "#FF0078", 1),
        new("Швидкість друку", "typing", "#0096FF", "#FF0078", 1)
    ];
}

record struct EffectInputs(KeyboardColor FlashColor, double FlashLevel, double Heat, double Candle);

enum KeyGroup { Movement, Digits, Letters, Space, Enter, Erase, Function, Modifier, Other }

sealed class KeyboardLighting : IDisposable
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Reassert = TimeSpan.FromSeconds(15);
    private readonly MetricsSampler sampler;
    private readonly string path = Path.Combine(PairingIdentity.StateDirectory, "keyboard-lighting.json");
    private readonly object gate = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly Thread worker;
    private readonly AutoResetEvent wake = new(false);
    private readonly Random random = new();
    private KeyboardEffectProfile[] profiles;
    private string active;
    private volatile bool overridden;
    private readonly object writeGate = new();
    private volatile bool conflict;
    private KeyActivityHook? hook;

    // key activity (written by the hook thread)
    private readonly object keys = new();
    private KeyboardColor flashColor = new(255, 255, 255);
    private double flashLevel;
    private readonly List<double> presses = [];
    private double heat;
    private double candle = 0.75;

    public KeyboardLighting(MetricsSampler sampler)
    {
        this.sampler = sampler;
        (active, profiles) = Load();
        worker = new Thread(Run) { IsBackground = true, Name = "PC Pulse keyboard effects", Priority = ThreadPriority.BelowNormal };
        worker.Start();
    }

    public KeyboardLightingStatus Read()
    {
        lock (gate)
            return new KeyboardLightingStatus(sampler.SupportsKeyboard(), active, profiles, Owner(), KeyboardEffects.Modes,
                hook?.Running == true);
    }

    private string Owner() => !sampler.SupportsKeyboard() ? "unsupported" : overridden ? "temperature" :
        conflict ? "conflict" : Current().Mode == "oem" ? "oem" : "effects";

    private KeyboardEffectProfile Current() => profiles.FirstOrDefault(p => p.Name == active) ?? profiles[0];

    public KeyboardLightingStatus? Change(KeyboardLightingChange change)
    {
        lock (gate)
        {
            var list = profiles.ToList();
            var selected = active;
            if (change.Import)
            {
                if (KbRgbImport.Read() is not { } imported)
                    return null;
                list.RemoveAll(p => p.Name == imported.Name);
                list.Add(imported);
                selected = imported.Name;
            }
            if (change.Save is { } save)
            {
                if (!save.IsValid)
                    return null;
                var index = list.FindIndex(p => p.Name == save.Name);
                if (index >= 0) list[index] = save; else if (list.Count < 24) list.Add(save); else return null;
                selected = save.Name;
            }
            if (change.Delete is { } delete)
            {
                if (delete == "Control Center" || list.RemoveAll(p => p.Name == delete) == 0)
                    return null;
                if (selected == delete)
                    selected = list[0].Name;
            }
            if (change.Activate is { } name)
            {
                if (list.All(p => p.Name != name))
                    return null;
                selected = name;
            }
            Save(selected, list.ToArray());
            profiles = list.ToArray();
            active = selected;
        }
        wake.Set();
        return Read();
    }

    // Called by ThermalProtection every sample: true while the temperature colours own the keyboard.
    public void SetOverride(bool temperatureOwnsKeyboard)
    {
        if (overridden == temperatureOwnsKeyboard)
            return;
        // waits for an in-flight effect frame, so the temperature colour written next is never overwritten
        lock (writeGate) overridden = temperatureOwnsKeyboard;
        wake.Set();
    }

    // Lets the temperature indicator hand the keyboard back without flashing the OEM colour first.
    public bool TakesOverRestore
    {
        get { lock (gate) return sampler.SupportsKeyboard() && !conflict && Current().Mode != "oem"; }
    }

    private readonly Stopwatch clock = Stopwatch.StartNew();

    private void Run()
    {
        var previous = 0.0;
        KeyboardColor? written = null;
        var writtenAt = 0.0;
        var conflictCheckAt = -10.0;
        var wasSilent = true;
        while (!stopping.IsCancellationRequested)
        {
            var now = clock.Elapsed.TotalSeconds;
            var dt = now - previous;
            previous = now;
            if (dt > 5)
                written = null; // resumed from sleep or a long stall: re-apply the profile

            if (now - conflictCheckAt >= 3)
            {
                conflictCheckAt = now;
                conflict = KbRgbImport.IsRunning();
            }

            KeyboardEffectProfile profile;
            lock (gate) profile = Current();
            var silent = overridden || conflict || profile.Mode == "oem" || !sampler.SupportsKeyboard();
            UpdateHook(!silent && KeyboardEffects.NeedsKeys(profile.Mode));

            if (silent)
            {
                written = null;
                wasSilent = true;
                wake.WaitOne(TimeSpan.FromSeconds(1));
                continue;
            }

            var color = KeyboardEffects.Frame(profile, now, Inputs(now, dt, profile.Speed));
            if (written != color || wasSilent || now - writtenAt >= Reassert.TotalSeconds)
            {
                bool ok;
                lock (writeGate) ok = !overridden && sampler.TryChangeKeyboardColor(color);
                if (ok)
                {
                    written = color;
                    writtenAt = now;
                    wasSilent = false;
                }
            }

            if (KeyboardEffects.Animated(profile.Mode))
                wake.WaitOne(Frame);
            else
                wake.WaitOne(TimeSpan.FromSeconds(1));
        }
    }

    private EffectInputs Inputs(double now, double dt, double speed)
    {
        lock (keys)
        {
            flashLevel = Math.Max(0, flashLevel - dt * 2.2 * speed);
            presses.RemoveAll(time => now - time > 2);
            var target = Math.Min(1, presses.Count / 2.0 / 8.0);
            heat += (target - heat) * Math.Min(1, dt * 3);
            candle += (random.NextDouble() - 0.5) * 0.35 * speed;
            candle += (0.75 - candle) * 0.1;
            candle = Math.Clamp(candle, 0.25, 1);
            return new EffectInputs(flashColor, flashLevel, heat, candle);
        }
    }

    private void OnKey(KeyGroup group)
    {
        lock (keys)
        {
            flashColor = KeyboardEffects.GroupColor(group);
            flashLevel = 1;
            if (presses.Count < 256)
                presses.Add(clock.Elapsed.TotalSeconds);
        }
    }

    private void UpdateHook(bool wanted)
    {
        if (wanted && hook is null)
        {
            hook = new KeyActivityHook(OnKey);
        }
        else if (!wanted && hook is not null)
        {
            hook.Dispose();
            hook = null;
        }
    }

    private (string, KeyboardEffectProfile[]) Load()
    {
        try
        {
            var saved = JsonSerializer.Deserialize<KeyboardLightingFile>(File.ReadAllBytes(path));
            if (saved is { Profiles.Length: > 0 } && saved.Profiles.All(p => p.IsValid) &&
                saved.Profiles.Any(p => p.Name == saved.Active))
                return (saved.Active, saved.Profiles);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        var defaults = KeyboardEffects.Defaults().ToList();
        if (KbRgbImport.Read() is { } imported)
            defaults.Add(imported);
        return ("Control Center", defaults.ToArray());
    }

    private void Save(string selected, KeyboardEffectProfile[] values)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new KeyboardLightingFile(selected, values)));
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }

    public void Dispose()
    {
        stopping.Cancel();
        wake.Set();
        worker.Join(1000);
        hook?.Dispose();
        stopping.Dispose();
        wake.Dispose();
    }
}

// Reads the settings of the standalone KbRgb app so its profile can be moved into PC Pulse.
static class KbRgbImport
{
    public static bool IsRunning()
    {
        try
        {
            var running = Process.GetProcessesByName("KbRgb");
            foreach (var process in running) process.Dispose();
            return running.Length > 0;
        }
        catch (Exception) { return false; }
    }

    public static KeyboardEffectProfile? Read()
    {
        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "KbRgb", "settings.ini");
        try
        {
            if (!File.Exists(file))
                return null;
            string mode = "static", color = "#00A0FF", color2 = "#FF0078", section = "";
            var speed = 1.0;
            foreach (var raw in File.ReadLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith('[')) { section = line.Trim('[', ']'); continue; }
                var eq = line.IndexOf('=');
                if (section != "main" || eq < 0)
                    continue;
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                switch (key)
                {
                    case "mode":
                        mode = value switch
                        {
                            "Breathing" => "breathing", "Rainbow" => "rainbow", "Pulse" => "pulse", "Two-color" => "two-color",
                            "Candle" => "candle", "Police" => "police", "Reactive" => "reactive", "Typing heat" => "typing",
                            _ => "static"
                        };
                        break;
                    case "color" when KeyboardEffects.TryParse(value, out var c): color = KeyboardEffects.Hex(c); break;
                    case "color2" when KeyboardEffects.TryParse(value, out var c2): color2 = KeyboardEffects.Hex(c2); break;
                    case "speed": double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out speed); break;
                }
            }
            var profile = new KeyboardEffectProfile("KbRgb", mode, color, color2, Math.Clamp(speed, 0.25, 4));
            return profile.IsValid ? profile : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }
}

// Low-level keyboard hook on its own message-loop thread. Reports only the key group of each new press.
sealed class KeyActivityHook : IDisposable
{
    private const int KeyboardLowLevel = 13;
    private readonly Action<KeyGroup> report;
    private readonly Thread thread;
    private readonly HashSet<uint> down = [];
    private HookProc? callback;
    private nint handle;
    private uint threadId;

    public bool Running => handle != 0;

    public KeyActivityHook(Action<KeyGroup> report)
    {
        this.report = report;
        using var ready = new ManualResetEventSlim();
        thread = new Thread(() => Loop(ready)) { IsBackground = true, Name = "PC Pulse key activity" };
        thread.Start();
        ready.Wait(2000);
    }

    private void Loop(ManualResetEventSlim ready)
    {
        threadId = GetCurrentThreadId();
        callback = Callback;
        handle = SetWindowsHookEx(KeyboardLowLevel, callback, GetModuleHandle(null), 0);
        ready.Set();
        if (handle == 0)
            return;
        while (GetMessage(out var message, 0, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessage(ref message);
        }
        UnhookWindowsHookEx(handle);
        handle = 0;
    }

    private nint Callback(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var key = (uint)Marshal.ReadInt32(data);
            var id = (int)message;
            if (id is 0x100 or 0x104)
            {
                if (down.Add(key))
                {
                    try { report(Group(key)); } catch (Exception) { }
                }
            }
            else if (id is 0x101 or 0x105)
                down.Remove(key);
        }
        return CallNextHookEx(handle, code, message, data);
    }

    internal static KeyGroup Group(uint key) => key switch
    {
        0x57 or 0x41 or 0x53 or 0x44 or 0x25 or 0x26 or 0x27 or 0x28 => KeyGroup.Movement, // W A S D + arrows
        >= 0x30 and <= 0x39 or >= 0x60 and <= 0x69 => KeyGroup.Digits,
        >= 0x41 and <= 0x5A => KeyGroup.Letters,
        0x20 => KeyGroup.Space,
        0x0D => KeyGroup.Enter,
        0x08 or 0x2E => KeyGroup.Erase,
        >= 0x70 and <= 0x87 => KeyGroup.Function,
        0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x09 or 0x14 or 0x1B => KeyGroup.Modifier,
        _ => KeyGroup.Other
    };

    public void Dispose()
    {
        if (threadId != 0)
            PostThreadMessage(threadId, 0x0012, 0, 0); // WM_QUIT
        thread.Join(1000);
    }

    private delegate nint HookProc(int code, nint message, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public nint Window; public uint Message; public nint WParam; public nint LParam; public uint Time; public int X; public int Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, HookProc callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Msg message);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nint w, nint l);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
}
