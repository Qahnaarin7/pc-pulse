# PC Pulse 0.8.0

## New Laptop page
- Windows has a new **Laptop** tab with four pages: Devices, Lighting, Cooling, and Power & charging. Android groups the same controls under **Settings → Laptop**.
- Control Center style tiles show and switch Win key lock, Win/Fn swap, Fn lock, camera, touch pad, flight mode, and Num/Scroll/Caps Lock. Each switch mirrors what Control Center itself writes and is confirmed by reading the state back.
- Fan duty gauges, power-profile tiles and one-click lighting effect buttons.
- Screen brightness and volume controls were removed.

## Keyboard lighting profiles
- Named lighting profiles on Windows and Android: Control Center colour, static, breathing, rainbow, pulse, two-colour blend, candle, police, reactive keys and typing heat. Profiles live on the PC, so both apps show the same state.
- Live effect preview and colour swatches on Windows.
- Reactive keys and typing heat use only the time and key group of each press; no keys or text are recorded, and the listener stops when another effect is active.
- One writer at a time: during games and 3D apps the keyboard temperature colours (green / yellow / red, separate CPU and GPU thresholds) take over, and the active profile returns afterwards, including changes made to it during the game. A running KbRgb prototype is reported as a conflict instead of fighting over the keyboard; its settings can be imported as a profile.

## Smarter 3D detection
- Only the foreground application counts as 3D load, including its child GPU process. A game behind Alt+Tab keeps counting while it renders.
- Background apps that draw their interface on the GPU (for example chat and AI desktop clients) no longer hold the keyboard in temperature colours.

## Fans and devices (GIGABYTE G6X 9KG)
- Fan duty percentage next to the CPU and GPU fan speeds.
- Draggable CPU and GPU fan curve editors on Windows and Android that enforce the safe curve rules.
- New [Control Center parity](https://github.com/Qahnaarin7/pc-pulse/blob/main/docs/control-center-parity.md) page listing every vendor function, its status and its dependencies.

## Downloads
- `PC-Pulse-0.8.0-Windows-x64.msi` and `PC-Pulse-0.8.0-Windows-arm64.msi` (self-contained .NET 10).
- `PC-Pulse-0.8.0.apk` (Android 8.0+), signed with the same key as 0.7.0, so it installs over the previous version.

Exit the running PC Pulse agent from the tray before installing the MSI.

## Verified on a GIGABYTE G6X 9KG
Automated checks, MSI and APK builds, APK signature continuity, lighting API and profile storage, temperature takeover under a foreground WebGL load (~6 s) and hand-back after it closes (~8 s), profile changes during load, fan duty readout, touchpad off/on with readback.

## Known limitations
- The keyboard has one RGB zone; per-key or multi-zone colours are not possible.
- Custom fan mode selection, IQST, Noiseless, GPU switch and Flexikey still require Control Center.
- Removing Control Center is not supported: power profiles and FlexiCharger rely on its package.
