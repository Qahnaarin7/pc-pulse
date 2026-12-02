using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace PcPulse.Desktop;

internal sealed class OemSettingsView : StackPanel
{
    private readonly DesktopBridge bridge;
    private readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 6) };
    private readonly StackPanel system = new();
    private readonly StackPanel lighting = new();
    private readonly StackPanel cards = new();
    private bool busy;

    internal OemSettingsView(DesktopBridge bridge)
    {
        this.bridge = bridge;
        Children.Add(Button("Оновити керування обладнанням", LoadAsync));
        Children.Add(feedback);
        Children.Add(lighting);
        Children.Add(system);
        Children.Add(cards);
    }

    internal async Task LoadAsync()
    {
        if (busy)
            return;
        busy = true;
        cards.IsEnabled = false;
        try
        {
            RenderLighting(await bridge.SendAsync<KeyboardLightingStatus>(new DesktopCommand("lighting")));
            RenderSystem(await bridge.SendAsync<SystemControls>(new DesktopCommand("system")));
            var settings = await bridge.SendAsync<OemControls>(new DesktopCommand("oem"));
            Render(settings);
            feedback.Text = settings is null ? "Керування Gigabyte недоступне на цьому ПК." : "";
        }
        catch (Exception) { feedback.Text = "Не вдалося прочитати налаштування Gigabyte."; }
        finally { busy = false; cards.IsEnabled = true; }
    }

    private static readonly (string Mode, string Name)[] EffectNames =
    [
        ("oem", "Колір Control Center"), ("static", "Статичний колір"), ("breathing", "Дихання"), ("rainbow", "Веселка"),
        ("pulse", "Пульс"), ("two-color", "Перелив двох кольорів"), ("candle", "Свічка"), ("police", "Поліція"),
        ("reactive", "Реакція на клавіші"), ("typing", "Швидкість друку")
    ];

    internal static string OwnerText(string owner) => owner switch
    {
        "effects" => "Зараз світить вибраний профіль PC Pulse.",
        "temperature" => "Зараз 3D-навантаження: клавіатура показує температуру. Профіль повернеться після гри.",
        "conflict" => "Запущено KbRgb. Закрийте її, щоб PC Pulse керував підсвіткою (профіль KbRgb можна імпортувати).",
        "oem" => "Використовується колір, збережений у Control Center.",
        _ => "Підсвітка недоступна на цьому ПК."
    };

    private void RenderLighting(KeyboardLightingStatus? status)
    {
        lighting.Children.Clear();
        if (status is not { Supported: true })
            return;
        var card = Card("Підсвітка клавіатури · профілі та ефекти", lighting);
        var state = new TextBlock { Text = OwnerText(status.Owner), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
        card.Children.Add(state);
        var names = status.Profiles.Select(p => p.Name).ToArray();
        var profile = Select(card, names, Math.Max(0, Array.IndexOf(names, status.Active)), "Профіль");
        var name = Field(card, "Назва профілю", "");
        var mode = Select(card, EffectNames.Select(e => e.Name).ToArray(), 0, "Ефект");
        var color = Field(card, "Основний колір · #RRGGBB", "");
        var color2 = Field(card, "Другий колір (перелив) · #RRGGBB", "");
        card.Children.Add(new TextBlock { Text = "Попередній перегляд ефекту", Margin = new Thickness(0, 10, 0, 2), Opacity = 0.8 });
        var preview = new Border { Height = 26, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 2, 0, 0) };
        card.Children.Add(preview);
        var speedLabel = new TextBlock { Margin = new Thickness(0, 10, 0, 2) };
        var speed = new Slider { Minimum = 0.25, Maximum = 4, TickFrequency = 0.25, IsSnapToTickEnabled = true };
        speed.ValueChanged += (_, _) => speedLabel.Text = $"Швидкість ефекту · ×{speed.Value.ToString("0.##", CultureInfo.InvariantCulture)}";
        card.Children.Add(speedLabel);
        card.Children.Add(speed);
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

        // Live preview: runs the same frame function the agent uses for the keyboard.
        var previewBrush = new System.Windows.Media.SolidColorBrush();
        preview.Background = previewBrush;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        timer.Tick += (_, _) =>
        {
            if (!preview.IsVisible)
                return;
            var c1 = TryReadColor(color.Text, out var a) ? a : 0xFFFFFF;
            var c2 = TryReadColor(color2.Text, out var b) ? b : 0xFFFFFF;
            var t = clock.Elapsed.TotalSeconds;
            var demo = new KeyboardEffectProfile("preview", EffectNames[Math.Max(0, mode.SelectedIndex)].Mode,
                $"#{c1:X6}", $"#{c2:X6}", speed.Value);
            var flash = 1 - t % 1.5 / 1.5; // simulated key press every 1.5 s
            var frame = KeyboardEffects.Frame(demo, t, new EffectInputs(new KeyboardColor(0, 255, 0), flash, 0.5 + 0.5 * Math.Sin(t / 2), 0.6 + 0.3 * Math.Sin(t * 7)));
            previewBrush.Color = System.Windows.Media.Color.FromRgb(frame.Red, frame.Green, frame.Blue);
        };
        preview.Loaded += (_, _) => timer.Start();
        preview.Unloaded += (_, _) => timer.Stop();
        void Fill()
        {
            var p = status.Profiles[Math.Max(0, profile.SelectedIndex)];
            name.Text = p.Name;
            mode.SelectedIndex = Math.Max(0, Array.FindIndex(EffectNames, e => e.Mode == p.Mode));
            color.Text = p.Color;
            color2.Text = p.Color2;
            speed.Value = p.Speed;
        }
        profile.SelectionChanged += (_, _) => Fill();
        Fill();

        TextBox? target = null;
        Task Pick(TextBox field)
        {
            target = field;
            using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true };
            if (TryReadColor(field.Text, out var rgb))
                picker.Color = System.Drawing.Color.FromArgb(rgb >> 16, (rgb >> 8) & 255, rgb & 255);
            if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                target.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
            return Task.CompletedTask;
        }
        var swatches = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        foreach (var hex in new[] { "#FFFFFF", "#0096FF", "#00E5FF", "#28E87D", "#FFD000", "#FF7F00", "#FF2727", "#FF55AA", "#9747FF" })
        {
            TryReadColor(hex, out var rgb);
            var dot = new Button { Width = 30, Height = 30, MinHeight = 30, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0),
                ToolTip = hex, Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb)) };
            System.Windows.Automation.AutomationProperties.SetName(dot, "Колір " + hex);
            dot.Click += (_, _) => color.Text = hex;
            swatches.Children.Add(dot);
        }
        card.Children.Add(swatches);
        var buttons = new WrapPanel();
        buttons.Children.Add(Button("Обрати основний колір", () => Pick(color)));
        buttons.Children.Add(Button("Обрати другий колір", () => Pick(color2)));
        card.Children.Add(buttons);

        async Task Send(KeyboardLightingChange change, string done)
        {
            lighting.IsEnabled = false;
            try
            {
                var result = await bridge.SendAsync<KeyboardLightingStatus>(new DesktopCommand("lighting-save", Lighting: change));
                if (result is null) { note.Text = "PC Pulse не прийняв зміну. Перевірте назву й кольори."; return; }
                lightingDone = done;
                RenderLighting(result);
            }
            catch (Exception) { note.Text = "Не вдалося застосувати профіль."; }
            finally { lighting.IsEnabled = true; }
        }
        KeyboardEffectProfile Edited()
        {
            if (!TryReadColor(color.Text, out _) || !TryReadColor(color2.Text, out _) || name.Text.Trim().Length is 0 or > 40)
                throw new FormatException();
            return new KeyboardEffectProfile(name.Text.Trim(), EffectNames[mode.SelectedIndex].Mode,
                "#" + color.Text.Trim().TrimStart('#').ToUpperInvariant(), "#" + color2.Text.Trim().TrimStart('#').ToUpperInvariant(),
                speed.Value);
        }
        var actions = new WrapPanel();
        actions.Children.Add(Button("Увімкнути профіль", () => Send(new KeyboardLightingChange(Activate: names[profile.SelectedIndex]), "Профіль увімкнено.")));
        actions.Children.Add(Button("Зберегти й увімкнути", () => Send(new KeyboardLightingChange(Save: Edited()), "Збережено.")));
        actions.Children.Add(Button("Видалити профіль", () => Send(new KeyboardLightingChange(Delete: names[profile.SelectedIndex]), "Видалено.")));
        actions.Children.Add(Button("Імпортувати з KbRgb", () => Send(new KeyboardLightingChange(Import: true), "Профіль KbRgb імпортовано.")));
        card.Children.Add(actions);
        card.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Opacity = 0.75,
            Text = "Клавіатура однозонна: різні кольори одночасно неможливі. Під час ігор і 3D, якщо увімкнено температурну індикацію, " +
                   "PC Pulse тимчасово показує зелений/жовтий/червоний і потім повертає цей профіль, разом зі змінами, зробленими під час гри. " +
                   "Для «Реакції на клавіші» та «Швидкості друку» PC Pulse враховує лише момент натискання і групу клавіші, без запису тексту." });
        card.Children.Add(note);
        note.Text = lightingDone ?? "";
        lightingDone = null;
    }

    private string? lightingDone;

    private void RenderSystem(SystemControls? settings)
    {
        system.Children.Clear();
        if (settings is null || settings is { Brightness: null, Volume: null })
            return;
        var content = Card("Екран і звук", system);
        AddSlider("Яскравість вбудованого екрана", "brightness", settings.Brightness);
        AddSlider("Гучність Windows", "volume", settings.Volume);

        void AddSlider(string caption, string control, int? value)
        {
            if (value is not { } percent)
                return;
            var label = new TextBlock { Text = $"{caption} · {percent}%", Margin = new Thickness(0, 10, 0, 4) };
            var slider = new Slider { Minimum = 0, Maximum = 100, Value = percent, IsSnapToTickEnabled = true, TickFrequency = 1 };
            System.Windows.Automation.AutomationProperties.SetName(slider, caption);
            slider.ValueChanged += (_, _) => label.Text = $"{caption} · {(int)slider.Value}%";
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            content.Children.Add(label);
            content.Children.Add(slider);
            var save = Button("Застосувати", async () =>
            {
                if (!system.IsEnabled)
                    return;
                system.IsEnabled = false;
                try
                {
                    var result = await bridge.SendAsync<SystemResult>(new DesktopCommand("system-save",
                        System: new SystemChange(control, (int)slider.Value)));
                    if (result?.Applied == true)
                    {
                        var actual = control == "brightness" ? result.Controls.Brightness : result.Controls.Volume;
                        if (actual is { } read)
                            slider.Value = read;
                    }
                    note.Text = result?.Applied == true ? "Застосовано." : "Windows не підтвердила зміну.";
                }
                catch (Exception) { note.Text = "Не вдалося застосувати налаштування."; }
                finally { system.IsEnabled = true; }
            });
            System.Windows.Automation.AutomationProperties.SetName(save, $"Застосувати · {caption}");
            content.Children.Add(save);
            content.Children.Add(note);
        }
    }

    private void Render(OemControls? settings)
    {
        cards.Children.Clear();
        if (settings is null)
            return;
        if (settings.FanDuty is not null || settings.Switches is not null)
        {
            var card = Card("Вентилятори та пристрої");
            if (settings.FanDuty is { } fans)
                card.Children.Add(new TextBlock { Margin = new Thickness(0, 6, 0, 0),
                    Text = $"Вентилятор CPU · {(fans.CpuPercent is int c ? c + "%" : "—")}    Вентилятор GPU · {(fans.GpuPercent is int g ? g + "%" : "—")}" });
            if (settings.Switches is { } switches)
            {
                AddSwitch("Вебкамера", "webcam", switches.Webcam);
                AddSwitch("Тачпад", "touchpad", switches.Touchpad);
                if (switches.Airplane is bool airplane)
                    card.Children.Add(new TextBlock { Margin = new Thickness(0, 8, 0, 0),
                        Text = $"Режим польоту · {(airplane ? "увімкнено" : "вимкнено")} (керується Windows)" });
            }
            void AddSwitch(string caption, string name, bool? state)
            {
                if (state is not bool on)
                    return;
                var box = new CheckBox { Content = caption, IsChecked = on, Margin = new Thickness(0, 8, 0, 0) };
                box.SetResourceReference(Control.ForegroundProperty, "Ink");
                box.Click += async (_, _) => await Save(new OemChange(Switch: name, SwitchOn: box.IsChecked == true));
                card.Children.Add(box);
            }
        }
        if (settings.Power is { } currentPower)
        {
            var card = Card("Профіль живлення");
            var power = Select(card, new[] { "Тихий", "Продуктивність", "Розваги" },
                Array.IndexOf(new[] { "quiet", "performance", "entertainment" }, currentPower));
            card.Children.Add(Button("Застосувати профіль", () => Save(new OemChange(Power: power.SelectedIndex switch
            {
                0 => "quiet", 1 => "performance", _ => "entertainment"
            }))));
        }
        if (settings.Charge is { } charge)
        {
            var card = Card("FlexiCharger");
            var mode = Select(card, new[] { "До 100%", "Рекомендований 70–80%", "Власні пороги" },
                charge.Mode switch { "maximum" => 0, "recommended" => 1, _ => 2 });
            var start = Select(card, charge.StartChoices, Array.IndexOf(charge.StartChoices, charge.Start), "Початок заряджання, %");
            var stop = Select(card, charge.StopChoices, Array.IndexOf(charge.StopChoices, charge.Stop), "Зупинка заряджання, %");
            void Update() => start.IsEnabled = stop.IsEnabled = mode.SelectedIndex == 2;
            mode.SelectionChanged += (_, _) => Update();
            Update();
            card.Children.Add(Button("Застосувати заряджання", () => Save(new OemChange(ChargeMode: mode.SelectedIndex switch
            {
                0 => "maximum", 1 => "recommended", _ => "custom"
            }, Start: (int)start.SelectedItem, Stop: (int)stop.SelectedItem))));
        }
        if (settings.Keyboard is { } keyboard)
        {
            var card = Card("Колір і яскравість Control Center");
            var color = Field(card, "Колір для звичайної роботи · #RRGGBB", $"#{keyboard.Red:X2}{keyboard.Green:X2}{keyboard.Blue:X2}");
            color.MaxLength = 7;
            card.Children.Add(Button("Обрати колір", () =>
            {
                using var picker = new System.Windows.Forms.ColorDialog { FullOpen = true };
                if (TryReadColor(color.Text, out var rgb))
                    picker.Color = System.Drawing.Color.FromArgb(rgb >> 16, (rgb >> 8) & 255, rgb & 255);
                if (picker.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                    color.Text = $"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}";
                return Task.CompletedTask;
            }));
            var brightness = Select(card, new[] { 0, 1, 2, 3, 4 }, keyboard.Brightness, "Яскравість. 0 вимикає підсвітку");
            var enabled = new CheckBox { Content = "Вимикати підсвітку за таймером", IsChecked = keyboard.TimerEnabled, Margin = new Thickness(0, 8, 0, 0) };
            enabled.SetResourceReference(Control.ForegroundProperty, "Ink");
            card.Children.Add(enabled);
            var seconds = Field(card, "Таймер, секунди", keyboard.TimerSeconds.ToString(CultureInfo.InvariantCulture));
            card.Children.Add(Button("Застосувати підсвітку", () =>
            {
                if (!TryReadColor(color.Text, out var rgb) ||
                    !int.TryParse(seconds.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var timer))
                    throw new FormatException();
                return Save(new OemChange(Keyboard: new OemKeyboard(rgb >> 16, (rgb >> 8) & 255, rgb & 255,
                    brightness.SelectedIndex, enabled.IsChecked == true, timer)));
            }));
        }
        if (settings.FanProfiles.Length > 0)
        {
            var card = Card("Криві вентиляторів");
            var selection = Select(card, settings.FanProfiles.Select(profile => profile.Name).ToArray(),
                Math.Max(0, Array.FindIndex(settings.FanProfiles, profile => profile.Name == settings.Power)));
            card.Children.Add(new TextBlock { Text = "Крива CPU", Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold });
            var cpu = new FanCurveEditor(settings.FanProfiles[selection.SelectedIndex].Cpu);
            card.Children.Add(cpu);
            card.Children.Add(new TextBlock { Text = "Крива GPU", Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold });
            var gpu = new FanCurveEditor(settings.FanProfiles[selection.SelectedIndex].Gpu);
            card.Children.Add(gpu);
            void LoadCurve()
            {
                var profile = settings.FanProfiles[selection.SelectedIndex];
                cpu.SetPoints(profile.Cpu);
                gpu.SetPoints(profile.Gpu);
            }
            selection.SelectionChanged += (_, _) => LoadCurve();
            card.Children.Add(Button("Зберегти криву", () => Save(new OemChange(Fan: new OemFanProfile(
                settings.FanProfiles[selection.SelectedIndex].Name, cpu.Points, gpu.Points)))));
        }
    }

    private async Task Save(OemChange request)
    {
        if (busy)
            return;
        busy = true;
        cards.IsEnabled = false;
        try
        {
            var result = await bridge.SendAsync<OemResult>(new DesktopCommand("oem-save", Oem: request));
            if (result is { Applied: true })
                Render(result.Controls);
            feedback.Text = result?.Applied == true ? "Збережено." : result?.Error switch
            {
                "invalid" => "Перевірте значення.", "thermal" => "Зміну тимчасово утримує термозахист.",
                "active-curve" => "Перейдіть в автоматичний режим вентиляторів, щоб змінити цю криву.",
                _ => "Ноутбук не підтвердив зміну."
            };
        }
        catch (Exception) { feedback.Text = "Не вдалося застосувати налаштування."; }
        finally { busy = false; cards.IsEnabled = true; }
    }

    private StackPanel Card(string title, Panel? target = null)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold });
        var border = new Border { Child = content };
        border.SetResourceReference(StyleProperty, "Card");
        (target ?? cards).Children.Add(border);
        return content;
    }

    private static Button Button(string label, Func<Task> action)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 8, 0) };
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (FormatException) { MessageBox.Show("Перевірте формат введених значень.", "PC Pulse"); }
        };
        return button;
    }

    private static TextBox Field(Panel card, string label, string value)
    {
        card.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 2) });
        var input = new TextBox { Text = value, Padding = new Thickness(6, 3, 6, 3), TextWrapping = TextWrapping.Wrap };
        input.SetResourceReference(Control.ForegroundProperty, "Ink");
        input.SetResourceReference(Control.BackgroundProperty, "Field");
        card.Children.Add(input);
        return input;
    }

    private static ComboBox Select<T>(Panel card, T[] options, int selected, string? label = null)
    {
        if (label is not null)
            card.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 2) });
        var select = new ComboBox { ItemsSource = options, SelectedIndex = Math.Clamp(selected, 0, options.Length - 1),
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 135, Margin = new Thickness(0, 4, 0, 0) };
        card.Children.Add(select);
        return select;
    }


    private static bool TryReadColor(string input, out int rgb)
    {
        var hex = input.Trim().TrimStart('#');
        rgb = 0;
        return hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out rgb);
    }
}
