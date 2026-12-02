# Control Center parity on the GIGABYTE G6X 9KG

This table tracks which functions of the installed Clevo/Gigabyte Control Center (package `CLEVOCO.FnhotkeysandOSD` 7.101, CC40) PC Pulse can read, change, and confirm. "Confirmed" means PC Pulse reads the state back after a change and reports failure otherwise.

Status legend: **Yes** – implemented and verified on the G6X · **Built** – implemented, awaiting hands-on verification · **Read-only** – state is shown, changes stay with Windows or Control Center · **No** – not available in PC Pulse yet.

| Area | Function | Read | Change | Confirmed | Interface | Status |
| --- | --- | --- | --- | --- | --- | --- |
| Cooling | Auto / Maximum (Full Speed) | Yes | Yes | Yes | DCHU 121 | Yes (0.7.0) |
| Cooling | Fan RPM, CPU and GPU | Yes | – | – | DCHU 12 telemetry | Yes (0.7.0) |
| Cooling | Fan duty %, CPU and GPU | Yes | – | – | DCHU 0x63 / 0x64 (FANINFO) | Built |
| Cooling | Custom curves (edit saved profile points) | Yes | Yes | Yes | `C:\ComboKey\profile_Fan.xml` | Yes (0.7.0); visual editor Built |
| Cooling | Select Custom mode, IQST, Noiseless | Partly (mode readback) | No | – | not identified (obfuscated) | No |
| Cooling | Thermal protection overrides manual modes | Yes | Yes | Yes | PC Pulse policy | Yes (0.7.0) |
| System | Power profiles Quiet / Performance / Entertainment | Yes | Yes | Yes | EventLog `PowerBIOSServer_Out` + setting readback | Yes (0.7.0) |
| System | CPU / GPU / RAM / storage telemetry | Yes | – | – | LibreHardwareMonitor, Windows counters | Yes |
| Devices | Camera on/off | Yes | Yes | Yes (restore on failure) | DCHU 0x06 / 0x22 + app setting 262 | Yes |
| Devices | Touch pad on/off | Yes | Yes | Yes | Windows Precision Touchpad toggle (Ctrl+Win+F24) + app setting 266, as CC40 | Built |
| Devices | Flight mode | Yes | Yes | Yes | DCHU 121/26 + `InsydeAirplanemodehid` SetAirplaneMode + DCHU 109, Windows radio state | Built |
| System | Blue-light filter | No | No | – | Windows Night light | No |
| Keys | Win Lock, Win–Fn swap, Fn Lock | Yes | Yes | Yes (settings readback) | App settings 292–294 + package `[25, fn, win, swap]` | Built |
| Keys | Num / Caps / Scroll Lock indicators | Yes | Yes | Yes | Lock key state, toggled with the same key events as CC40 | Built |
| System | GPU switch (MSHybrid / Discrete) | No | No | – | `cc30wk.exe` + `AuxSwitchCC30.dll`, needs reboot | No |
| FlexiCharger | Maximum / Recommended / Custom thresholds | Yes | Yes | Yes | DCHU package 30/31 | Yes (0.7.0) |
| Keyboard | Colour, brightness, idle timer (OEM stored) | Yes | Yes | Yes | DCHU 103 / 121, app settings page 2 | Yes (0.7.0) |
| Keyboard | Software effects and profiles | Yes | Yes | State API | DCHU 103 (single zone) | Built (API verified) |
| Keyboard | Temperature colours during 3D load | Yes | Yes | Yes | PC Pulse policy | Yes |
| Keyboard | Boot lighting effect | No | No | – | not identified | No |
| Flexikey | Profiles, macros, Express Key/Text, statistics | No | No | – | separate `CLEVOCO.Flexikey` app, not installed | No |

## Dependencies

| Component | Needed for | Notes |
| --- | --- | --- |
| Insyde `acpibridge.inf` (oem8) and Clevo `acpibridge1.inf` (oem43) drivers | All DCHU commands | PC Pulse loads `InsydeDCHU.dll` from the `acpibridge1` driver store folder. |
| `CCDCHUService` (Control Center Hotkey Service) | Fn hotkeys, likely EC event handling | Installed with the driver package. |
| `HKClipSvc` | Control Center hotkey clipboard features | Not used by PC Pulse. |
| `CLEVOCO.FnhotkeysandOSD` Store package | FlexiCharger packet library, power-profile event consumer | FlexiCharger loads `InsydeDCHU.dll` from this package; power profiles are applied by a Control Center component listening to `PowerBIOSServer_Out`. |

Removing the Control Center app has **not** been tested. Power profiles and FlexiCharger are expected to depend on the package; test them after any removal and reinstall the package from the Microsoft Store if they stop responding.

The Control Center binaries are .NET assemblies with obfuscated names and encrypted strings, so commands are only ported when they are documented for the Clevo platform, for example in [tuxedo-drivers `clevo_interfaces.h`](https://github.com/tuxedocomputers/tuxedo-drivers/blob/main/src/clevo_interfaces.h), or traced from the same Control Center 7.101 build by the MIT-licensed [ControlHub](https://github.com/riziry/ControlHub) and [CC30 Nova](https://github.com/xin-521/cc30-nova) projects, and confirmed with readback on this model. Unknown EC commands are not sent.
