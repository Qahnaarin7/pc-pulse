using System.Runtime.InteropServices;
using Microsoft.Win32;

// Control Center "Preference" panel. Every write mirrors what CC40 7.101 itself does on this platform
// (protocol documented by the MIT-licensed ControlHub and CC30 Nova projects for the same Control Center build):
//   Fn lock / Win lock / Swap Win-Fn : app settings 292..294 (page 1, offset 36) + package [25, fn, win, swap]
//                                      Fn & Swap: 1 = on, 2 = off; Win lock: 2 = on, 1 = off
//   Camera                          : DCHU 0x22 + app setting 262; state from DCHU 0x06
//   Touch pad                       : Windows Precision Touchpad toggle (Ctrl+Win+F24) + app setting 266
//   Flight mode                     : DCHU 121/26 + InsydeAirplanemodehid SetAirplaneMode + DCHU 109
//   Caps / Num / Scroll lock        : the lock keys themselves
sealed record OemPreferences(bool? FnLock, bool? WinLock, bool? SwapWinFn, bool? Camera, bool? Touchpad, bool? Airplane,
    bool? CapsLock, bool? NumLock, bool? ScrollLock);

sealed partial class GigabyteCooling
{
    private const int KeysPage = 1, KeysOffset = 36;   // app settings 292..294
    private const int CameraPage = 1, CameraOffset = 6; // app setting 262
    private const int TouchPage = 1, TouchOffset = 10;  // app setting 266
    private nint airplaneLibrary;
    private SetAirplane? setAirplane;

    internal OemPreferences ReadPreferences()
    {
        bool? fn = null, win = null, swap = null;
        if (Setting(KeysPage, KeysOffset, 3) is { } keys && keys.All(value => value is 1 or 2))
        {
            fn = keys[0] == 1;
            win = keys[1] == 2;
            swap = keys[2] == 1;
        }
        return new OemPreferences(fn, win, swap, ReadSwitch(GetWebcam), WindowsTouchpad(), WindowsAirplane(),
            LockKey(0x14), LockKey(0x90), LockKey(0x91));
    }

    private string? ApplyPreference(string name, bool on)
    {
        var before = ReadPreferences();
        switch (name)
        {
            case "fn" or "win" or "swap":
                if (before is not { FnLock: bool fn, WinLock: bool win, SwapWinFn: bool swap })
                    return "unsupported";
                if (name == "fn") fn = on; else if (name == "win") win = on; else swap = on;
                return ApplyKeys(fn, win, swap, before);
            case "camera":
                if (ApplySwitch("webcam", on) is { } error)
                    return error;
                Store(CameraPage, CameraOffset, [on ? (byte)1 : (byte)0]);
                return null;
            case "touchpad":
                return ApplyTouchpad(on);
            case "airplane":
                return ApplyAirplane(on);
            case "caps":
                return ToggleLock(0x14, on);
            case "num":
                return ToggleLock(0x90, on);
            case "scroll":
                return ToggleLock(0x91, on);
            default:
                return "invalid";
        }
    }

    private string? ApplyKeys(bool fn, bool win, bool swap, OemPreferences before)
    {
        byte[] Encode(bool f, bool w, bool s) => [f ? (byte)1 : (byte)2, w ? (byte)2 : (byte)1, s ? (byte)1 : (byte)2];
        var wanted = Encode(fn, win, swap);
        if (Store(KeysPage, KeysOffset, wanted) && Package([25, wanted[0], wanted[1], wanted[2], 0, 0]) is not null)
            return null;
        var old = Encode(before.FnLock == true, before.WinLock == true, before.SwapWinFn == true);
        Store(KeysPage, KeysOffset, old);
        Package([25, old[0], old[1], old[2], 0, 0]);
        return "unconfirmed";
    }

    private string? ApplyTouchpad(bool on)
    {
        if (WindowsTouchpad() is not bool current)
            return "unsupported";
        if (current != on)
        {
            // Windows' own Precision Touchpad toggle shortcut, the same one Control Center sends.
            PressChord([0x11, 0x5B, 0x87]); // Ctrl + Win + F24
            for (var attempt = 0; attempt < 15 && WindowsTouchpad() != on; attempt++)
                Thread.Sleep(100);
            if (WindowsTouchpad() != on)
                return "unconfirmed";
        }
        Store(TouchPage, TouchOffset, [on ? (byte)1 : (byte)0]);
        return null;
    }

    private string? ApplyAirplane(bool on)
    {
        if (WindowsAirplane() is not bool current)
            return "unsupported";
        if (current == on)
            return null;
        if (!LoadAirplane())
            return "unsupported";
        Send(121, 26, on ? 1u : 0u);
        try { setAirplane!(on ? 1 : 0); }
        catch (Exception error) when (error is SEHException or EntryPointNotFoundException) { return "unconfirmed"; }
        Send(109, 0, 0);
        for (var attempt = 0; attempt < 30 && WindowsAirplane() != on; attempt++)
            Thread.Sleep(100);
        return WindowsAirplane() == on ? null : "unconfirmed";
    }

    private bool LoadAirplane()
    {
        if (setAirplane is not null)
            return true;
        var path = GigabytePackage.FindFile("InsydeAirplanemodehid.dll");
        if (path is null)
            return false;
        airplaneLibrary = LoadLibraryEx(path, 0, 0x100 | 0x800);
        if (airplaneLibrary == 0 || !NativeLibrary.TryGetExport(airplaneLibrary, "SetAirplaneMode", out var address))
            return false;
        setAirplane = Marshal.GetDelegateForFunctionPointer<SetAirplane>(address);
        return true;
    }

    private static string? ToggleLock(byte key, bool on)
    {
        if (LockKey(key) == on)
            return null;
        // Same key sequence Control Center uses: extended key down + up.
        keybd_event(key, 0x45, 1, 0);
        keybd_event(key, 0x45, 3, 0);
        for (var attempt = 0; attempt < 10 && LockKey(key) != on; attempt++)
            Thread.Sleep(30);
        return LockKey(key) == on ? null : "unconfirmed";
    }

    private static void PressChord(byte[] keys)
    {
        foreach (var key in keys)
            keybd_event(key, 0, 0, 0);
        foreach (var key in keys.Reverse())
            keybd_event(key, 0, 2, 0);
    }

    private static bool? LockKey(int key) => (GetKeyState(key) & 1) != 0;

    private static bool? WindowsTouchpad()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\SOFTWARE\Microsoft\Windows\CurrentVersion\PrecisionTouchPad\Status",
                "Enabled", null) is int value ? value != 0 : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool? WindowsAirplane()
    {
        try
        {
            return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\RadioManagement\SystemRadioState",
                "", null) is int value ? value != 0 : null;
        }
        catch (Exception error) when (error is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate bool SetAirplane(int on);

    [DllImport("user32.dll")]
    private static extern short GetKeyState(int key);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nint extra);
}
