using System.Diagnostics;

var settings = new ProtectionSettings(true, 95, 85);
var cpuTrip = new CoolingPolicy();
Check(cpuTrip, Reading(95, 55), 0, FanRequest.Maximum, "CPU at the threshold requests Full Speed");
cpuTrip.Applied(FanRequest.Maximum, true);
for (var time = 2; time < 32; time += 2)
    Check(cpuTrip, Reading(89, 79, "maximum"), time, FanRequest.None, "Recovery must last 30 seconds");
Check(cpuTrip, Reading(89, 79, "maximum"), 32, FanRequest.Automatic, "Stable recovery requests Auto");
cpuTrip.Applied(FanRequest.Automatic, true);
if (cpuTrip.OwnsMaximum)
    throw new InvalidOperationException("Auto must relinquish ownership");

var gpuTrip = new CoolingPolicy();
Check(gpuTrip, Reading(null, 85), 0, FanRequest.Maximum, "GPU can trigger with no CPU sensor");
gpuTrip.Applied(FanRequest.Maximum, true);
for (var time = 2; time <= 40; time += 2)
    Check(gpuTrip, Reading(70, null, "maximum"), time, FanRequest.None, "Missing triggering GPU prevents recovery");
for (var time = 42; time < 72; time += 2)
    Check(gpuTrip, Reading(70, 79, "maximum"), time, FanRequest.None, "Fresh GPU readings restart recovery");
Check(gpuTrip, Reading(70, 79, "maximum"), 72, FanRequest.Automatic, "Recovered GPU allows Auto");

var interrupted = new CoolingPolicy();
Check(interrupted, Reading(97, 60), 0, FanRequest.Maximum, "Overheating CPU requests Full Speed");
interrupted.Applied(FanRequest.Maximum, true);
Check(interrupted, Reading(75, 60, "maximum"), 2, FanRequest.None, "Start recovery");
Check(interrupted, Reading(75, 60, "maximum"), 38, FanRequest.None, "A long sample gap resets recovery");
Check(interrupted, Reading(92, 60, "maximum"), 40, FanRequest.None, "Recovery needs the full temperature margin");
interrupted.SensorUnavailable();
Check(interrupted, Reading(75, 60, "maximum"), 42, FanRequest.None, "Sensor failure resets recovery");

var manual = new CoolingPolicy();
Check(manual, Reading(98, 80, "maximum"), 0, FanRequest.None, "Already at Full Speed");
Check(manual, Reading(60, 60, "maximum"), 40, FanRequest.None, "Do not restore Auto after manual Full Speed");
Check(manual, Reading(100, 90, "custom", false), 42, FanRequest.None, "Respect unavailable vendor profiles");

var retry = new CoolingPolicy();
Check(retry, Reading(97, 70), 0, FanRequest.Maximum, "First critical sample");
retry.Applied(FanRequest.Maximum, false);
Check(retry, Reading(97, 70), 2, FanRequest.Maximum, "Retry unconfirmed Full Speed");
Console.WriteLine("Thermal policy checks passed.");

var graphics = new Gpu3DActivityPolicy();
graphics.Update(null);
graphics.Update(9);
graphics.Update(1);
graphics.Update(7);
ExpectActivity(false, "A single burst cannot switch the keyboard to thermal colors");
graphics.Update(8);
ExpectActivity(true, "Sustained graphics activity switches the keyboard to thermal colors");
foreach (var value in new double?[] { 0, null, 2 })
    graphics.Update(value);
ExpectActivity(true, "Brief gaps keep the current temperature color");
graphics.Update(3);
for (var sample = 0; sample < 4; sample++)
    graphics.Update(0);
ExpectActivity(false, "Four quiet samples restore manual lighting");
if (!Gpu3DActivity.TryGetProcess("pid_824_luid_0x00000000_0x0000FCFD_phys_0_eng_0_engtype_3D#1", out var graphicsPid) ||
    graphicsPid != 824 || Gpu3DActivity.TryGetProcess("pid_824_luid_x_phys_0_eng_1_engtype_VideoDecode", out _))
    throw new InvalidOperationException("Only the per-process 3D engine should count");
var tracked = 0;
bool NotIgnored(int pid) => false;
var background = new Dictionary<int, double> { [100] = 40, [200] = 0 };
if (Gpu3DActivity.SelectLoad(background, 200, ref tracked, NotIgnored) != 0)
    throw new InvalidOperationException("Background GPU use (browser, chat UI) must not count as a game");
var game = new Dictionary<int, double> { [300] = 60, [100] = 40 };
if (Gpu3DActivity.SelectLoad(game, 300, ref tracked, NotIgnored) != 60 || tracked != 300)
    throw new InvalidOperationException("The foreground 3D program must count and be tracked");
if (Gpu3DActivity.SelectLoad(game, 200, ref tracked, NotIgnored) != 60)
    throw new InvalidOperationException("A game behind Alt+Tab keeps counting while it renders");
if (Gpu3DActivity.SelectLoad(background, 200, ref tracked, NotIgnored) != 0 || tracked != 0)
    throw new InvalidOperationException("A closed game stops being tracked");
Console.WriteLine("Keyboard 3D policy checks passed.");

var calm = new EffectInputs(new KeyboardColor(255, 255, 255), 0, 0, 0.75);
foreach (var profile in KeyboardEffects.Defaults())
{
    if (!profile.IsValid)
        throw new InvalidOperationException($"Default profile {profile.Name} must be valid");
    for (var time = 0.0; time < 10; time += 0.37)
    {
        var frame = KeyboardEffects.Frame(profile, time, calm);
        if (Math.Max(frame.Red, Math.Max(frame.Green, frame.Blue)) < 4)
            throw new InvalidOperationException($"{profile.Name} must never send black, which the EC ignores");
    }
}
var fixedBlue = new KeyboardEffectProfile("Test", "static", "#0096FF", "#000000", 1);
if (KeyboardEffects.Frame(fixedBlue, 3, calm) != new KeyboardColor(0, 150, 255))
    throw new InvalidOperationException("Static profile must keep its colour");
var reactive = fixedBlue with { Mode = "reactive" };
if (KeyboardEffects.Frame(reactive, 0, calm with { FlashColor = new KeyboardColor(0, 255, 0), FlashLevel = 1 }) != new KeyboardColor(0, 255, 0))
    throw new InvalidOperationException("A fresh key press must show its group colour");
if (new KeyboardEffectProfile("", "static", "#FFFFFF", "#FFFFFF", 1).IsValid ||
    new KeyboardEffectProfile("X", "disco", "#FFFFFF", "#FFFFFF", 1).IsValid ||
    new KeyboardEffectProfile("X", "static", "red", "#FFFFFF", 1).IsValid ||
    new KeyboardEffectProfile("X", "static", "#FFFFFF", "#FFFFFF", 9).IsValid)
    throw new InvalidOperationException("Invalid profiles must be rejected");
if (KeyActivityHook.Group(0x57) != KeyGroup.Movement || KeyActivityHook.Group(0x51) != KeyGroup.Letters ||
    KeyActivityHook.Group(0x35) != KeyGroup.Digits || KeyActivityHook.Group(0x0D) != KeyGroup.Enter)
    throw new InvalidOperationException("Key groups must map as documented");
Console.WriteLine("Keyboard effect checks passed.");

void ExpectActivity(bool expected, string description)
{
    if (graphics.Active != expected)
        throw new InvalidOperationException(description);
}

void Check(CoolingPolicy policy, TemperatureResponse reading, int seconds, FanRequest expected, string description)
{
    var actual = policy.Evaluate(settings, reading, seconds * Stopwatch.Frequency);
    if (actual != expected)
        throw new InvalidOperationException($"{description}. Expected {expected}, got {actual}.");
}

static TemperatureResponse Reading(float? cpu, float? gpu, string mode = "automatic", bool control = true) =>
    new(DateTimeOffset.UtcNow, cpu, [new GpuEntry("Test GPU", gpu, null)], "ok", new CoolingResponse(mode, control, 0, 0));
