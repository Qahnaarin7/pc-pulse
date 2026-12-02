using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace PcPulse.Desktop;

// Laptop controls split into four pages: devices (Control Center "Preference" tiles), lighting, cooling, power.
internal sealed class OemSettingsView
{
    private readonly DesktopBridge bridge;
    internal readonly StackPanel Devices = new();
    internal readonly StackPanel Lighting = new();
    internal readonly StackPanel Cooling = new();
    internal readonly StackPanel Power = new();
    private readonly StackPanel tiles = new();
    private readonly StackPanel lighting = new();
    private readonly StackPanel lightingOem = new();
    private readonly StackPanel cooling = new();
    private readonly StackPanel power = new();
    private readonly TextBlock devicesNote = Note(), lightingNote = Note(), coolingNote = Note(), powerNote = Note();
    private readonly System.Collections.Generic.Dictionary<string, Button> tileButtons = new();
    private bool busy;

    internal OemSettingsView(DesktopBridge bridge)
    {
        this.bridge = bridge;
        Devices.Children.Add(tiles);
        Devices.Children.Add(devicesNote);
        Lighting.Children.Add(lighting);
        Lighting.Children.Add(lightingOem);
        Lighting.Children.Add(lightingNote);
        Cooling.Children.Add(cooling);
        Cooling.Children.Add(coolingNote);
        Power.Children.Add(power);
        Power.Children.Add(powerNote);
        BuildTiles();
    }

    private static TextBlock Note() => new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 10) };

    internal async Task LoadAsync()
    {
        if (busy)
            return;
        busy = true;
        try
        {
            RenderLighting(await bridge.SendAsync<KeyboardLightingStatus>(new DesktopCommand("lighting")));
            var settings = await bridge.SendAsync<OemControls>(new DesktopCommand("oem"));
            Render(settings);
            var missing = settings is null ? "Керування Gigabyte недоступне на цьому ПК." : "";
            devicesNote.Text = coolingNote.Text = powerNote.Text = missing;
        }
        catch (Exception) { devicesNote.Text = coolingNote.Text = powerNote.Text = "Не вдалося прочитати налаштування Gigabyte."; }
        finally { busy = false; }
    }

    // Lightweight poll for the tiles (lock keys and Fn hotkeys change outside PC Pulse).
    internal async Task RefreshDevicesAsync(System.Threading.CancellationToken token)
    {
        if (busy)
            return;
        try
        {
            var state = await bridge.SendAsync<OemPreferences>(new DesktopCommand("preferences"), token);
            if (state is not null && !busy)
                ShowTiles(state);
        }
        catch (Exception) when (!token.IsCancellationRequested) { }
    }

    private static readonly (string Key, string Glyph, string Caption, string Help)[][] TileRows =
    [
        [("win", "⊞", "Блокування Win", "Вимикає клавішу Windows (зручно в іграх)"),
         ("swap", "⇄", "Обмін Win і Fn", "Міняє місцями клавіші Win та Fn"),
         ("fn", "Fn", "Фіксація Fn", "F1–F12 працюють як Fn-комбінації без утримання Fn")],
        [("camera", "\uE714", "Камера", "Апаратне вмикання вебкамери"),
         ("touchpad", "\uEFA5", "Тачпад", "Вмикання сенсорної панелі"),
         ("airplane", "\uE709", "Режим польоту", "Вимикає Wi-Fi та Bluetooth: зв’язок із телефоном перерветься")],
        [("num", "Num", "Num Lock", "Цифрова клавіатура"),
         ("scroll", "Scr", "Scroll Lock", "Scroll Lock"),
         ("caps", "Caps", "Caps Lock", "Великі літери")]
    ];

    private void BuildTiles()
    {
        var titles = new[] { "Клавіші", "Пристрої", "Індикатори клавіатури" };
        for (var row = 0; row < TileRows.Length; row++)
        {
            var card = Card(titles[row], tiles);
            var grid = new UniformGrid { Columns = 3, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var (key, glyph, caption, help) in TileRows[row])
            {
                var icon = new TextBlock { Text = glyph, FontSize = glyph[0] >= 0xE000 ? 30 : 22,
                    FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                    FontFamily = new System.Windows.Media.FontFamily(glyph[0] >= 0xE000 ? "Segoe Fluent Icons, Segoe MDL2 Assets" : "Segoe UI Variable Display, Segoe UI") };
                var label = new TextBlock { Text = caption, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0), FontSize = 13 };
                var content = new StackPanel();
                content.Children.Add(icon);
                content.Children.Add(label);
                var tile = new Button { Content = content, Height = 104, Margin = new Thickness(0, 0, 10, 10), ToolTip = help, IsEnabled = false };
                System.Windows.Automation.AutomationProperties.SetName(tile, caption);
                var name = key;
                tile.Click += async (_, _) => await Toggle(name);
                tileButtons[key] = tile;
                grid.Children.Add(tile);
            }
            card.Children.Add(grid);
        }
    }

    private OemPreferences? shown;

    private void ShowTiles(OemPreferences state)
    {
        shown = state;
        Set("win", state.WinLock); Set("swap", state.SwapWinFn); Set("fn", state.FnLock);
        Set("camera", state.Camera); Set("touchpad", state.Touchpad); Set("airplane", state.Airplane);
        Set("num", state.NumLock); Set("scroll", state.ScrollLock); Set("caps", state.CapsLock);

        void Set(string key, bool? on)
        {
            var tile = tileButtons[key];
            tile.IsEnabled = on is not null;
            tile.Tag = on;
            tile.SetResourceReference(Control.BackgroundProperty, on == true ? "AccentSoft" : "Field");
            tile.SetResourceReference(Control.BorderBrushProperty, on == true ? "Accent" : "Line");
            if (tile.Content is StackPanel { Children: [TextBlock icon, TextBlock label] })
            {
                icon.SetResourceReference(TextBlock.ForegroundProperty, on == true ? "Accent" : "Muted");
                label.SetResourceReference(TextBlock.ForegroundProperty, on == true ? "Accent" : "Ink");
            }
            System.Windows.Automation.AutomationProperties.SetItemStatus(tile, on switch { true => "увімкнено", false => "вимкнено", _ => "недоступно" });
        }
    }

    private async Task Toggle(string key)
    {
        if (busy || tileButtons[key].Tag is not bool on)
            return;
        if (key == "airplane" && !on && MessageBox.Show("Режим польоту вимкне Wi-Fi і Bluetooth. Телефон втратить зв’язок із ПК, доки режим не вимкнуть на самому ПК. Продовжити?",
                "PC Pulse", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await Save(new OemChange(Switch: key, SwitchOn: !on), devicesNote);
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
        // Quick switch: one click activates a profile.
        var quick = Card("Ефект підсвітки", lighting);
        quick.Children.Add(new TextBlock { Text = OwnerText(status.Owner), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 10), Opacity = 0.85 });
        var chips = new WrapPanel();
        foreach (var item in status.Profiles)
        {
            var active = item.Name == status.Active;
            var swatch = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Margin = new Thickness(0, 0, 8, 0) };
            if (KeyboardEffects.TryParse(item.Color, out var rgb))
                swatch.Fill = item.Mode == "rainbow"
                    ? new System.Windows.Media.LinearGradientBrush(System.Windows.Media.Colors.Red, System.Windows.Media.Colors.Blue, 0)
                    : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(rgb.Red, rgb.Green, rgb.Blue));
            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            chipContent.Children.Add(swatch);
            chipContent.Children.Add(new TextBlock { Text = item.Name, VerticalAlignment = VerticalAlignment.Center });
            var chip = new Button { Content = chipContent, Margin = new Thickness(0, 0, 8, 8), MinWidth = 120 };
            if (active)
                chip.SetResourceReference(FrameworkElement.StyleProperty, "StrongButton");
            System.Windows.Automation.AutomationProperties.SetName(chip, "Профіль " + item.Name + (active ? ", активний" : ""));
            var chosen = item.Name;
            chip.Click += async (_, _) => await SendLighting(new KeyboardLightingChange(Activate: chosen), "Профіль «" + chosen + "» увімкнено.");
            chips.Children.Add(chip);
        }
        quick.Children.Add(chips);

        var card = Card("Редактор профілю", lighting);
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

        async Task SendLighting(KeyboardLightingChange change, string done)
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
        actions.Children.Add(Button("Увімкнути профіль", () => SendLighting(new KeyboardLightingChange(Activate: names[profile.SelectedIndex]), "Профіль увімкнено.")));
        actions.Children.Add(Button("Зберегти й увімкнути", () => SendLighting(new KeyboardLightingChange(Save: Edited()), "Збережено.")));
        actions.Children.Add(Button("Видалити профіль", () => SendLighting(new KeyboardLightingChange(Delete: names[profile.SelectedIndex]), "Видалено.")));
        actions.Children.Add(Button("Імпортувати з KbRgb", () => SendLighting(new KeyboardLightingChange(Import: true), "Профіль KbRgb імпортовано.")));
        card.Children.Add(actions);
        card.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Opacity = 0.75,
            Text = "Клавіатура однозонна: різні кольори одночасно неможливі. Під час ігор і 3D, якщо увімкнено температурну індикацію, " +
                   "PC Pulse тимчасово показує зелений/жовтий/червоний і потім повертає цей профіль, разом зі змінами, зробленими під час гри. " +
                   "Для «Реакції на клавіші» та «Швидкості друку» PC Pulse враховує лише момент натискання і групу клавіші, без запису тексту." });
        quick.Children.Add(note);
        note.Text = lightingDone ?? "";
        lightingDone = null;
    }

    private string? lightingDone;

    private void Render(OemControls? settings)
    {
        cooling.Children.Clear();
        power.Children.Clear();
        lightingOem.Children.Clear();
        if (settings is null)
            return;
        if (settings.Preferences is { } preferences)
            ShowTiles(preferences);

        // ---- Cooling
        if (settings.FanDuty is { } fans)
        {
            var card = Card("Вентилятори", cooling);
            var row = new UniformGrid { Columns = 2, Margin = new Thickness(0, 10, 0, 0) };
            row.Children.Add(Gauge("CPU", fans.CpuPercent));
            row.Children.Add(Gauge("GPU", fans.GpuPercent));
            card.Children.Add(row);
        }
        if (settings.FanProfiles.Length > 0)
        {
            var card = Card("Криві вентиляторів", cooling);
            var selection = Select(card, settings.FanProfiles.Select(profile => profile.Name).ToArray(),
                Math.Max(0, Array.FindIndex(settings.FanProfiles, profile => profile.Name == settings.Power)), "Профіль");
            card.Children.Add(new TextBlock { Text = "Крива CPU", Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold });
            var cpu = new FanCurveEditor(settings.FanProfiles[selection.SelectedIndex].Cpu);
            card.Children.Add(cpu);
            card.Children.Add(new TextBlock { Text = "Крива GPU", Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold });
            var gpu = new FanCurveEditor(settings.FanProfiles[selection.SelectedIndex].Gpu);
            card.Children.Add(gpu);
            selection.SelectionChanged += (_, _) =>
            {
                var profile = settings.FanProfiles[selection.SelectedIndex];
                cpu.SetPoints(profile.Cpu);
                gpu.SetPoints(profile.Gpu);
            };
            card.Children.Add(Button("Зберегти криву", () => Save(new OemChange(Fan: new OemFanProfile(
                settings.FanProfiles[selection.SelectedIndex].Name, cpu.Points, gpu.Points)), coolingNote), true));
        }

        // ---- Power
        if (settings.Power is { } currentPower)
        {
            var card = Card("Профіль живлення", power);
            var modes = new[] { ("quiet", "Тихий", "\uE708"), ("performance", "Продуктивність", "\uE945"), ("entertainment", "Розваги", "\uE7FC") };
            var row = new UniformGrid { Columns = 3, Margin = new Thickness(0, 10, 0, 0) };
            foreach (var (key, caption, glyph) in modes)
            {
                var on = key == currentPower;
                var content = new StackPanel();
                var icon = new TextBlock { Text = glyph, FontSize = 26, HorizontalAlignment = HorizontalAlignment.Center,
                    FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
                icon.SetResourceReference(TextBlock.ForegroundProperty, on ? "Accent" : "Muted");
                content.Children.Add(icon);
                content.Children.Add(new TextBlock { Text = caption, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) });
                var tile = new Button { Content = content, Height = 88, Margin = new Thickness(0, 0, 10, 0) };
                tile.SetResourceReference(Control.BackgroundProperty, on ? "AccentSoft" : "Field");
                tile.SetResourceReference(Control.BorderBrushProperty, on ? "Accent" : "Line");
                System.Windows.Automation.AutomationProperties.SetName(tile, caption);
                var name = key;
                tile.Click += async (_, _) => await Save(new OemChange(Power: name), powerNote);
                row.Children.Add(tile);
            }
            card.Children.Add(row);
        }
        if (settings.Charge is { } charge)
        {
            var card = Card("FlexiCharger", power);
            var mode = Select(card, new[] { "До 100%", "Рекомендований 70–80%", "Власні пороги" },
                charge.Mode switch { "maximum" => 0, "recommended" => 1, _ => 2 }, "Режим заряджання");
            var start = Select(card, charge.StartChoices, Array.IndexOf(charge.StartChoices, charge.Start), "Початок заряджання, %");
            var stop = Select(card, charge.StopChoices, Array.IndexOf(charge.StopChoices, charge.Stop), "Зупинка заряджання, %");
            void Update() => start.IsEnabled = stop.IsEnabled = mode.SelectedIndex == 2;
            mode.SelectionChanged += (_, _) => Update();
            Update();
            card.Children.Add(Button("Застосувати", () => Save(new OemChange(ChargeMode: mode.SelectedIndex switch
            {
                0 => "maximum", 1 => "recommended", _ => "custom"
            }, Start: (int)start.SelectedItem, Stop: (int)stop.SelectedItem), powerNote), true));
        }

        // ---- Lighting: vendor-stored colour, brightness and timer
        if (settings.Keyboard is { } keyboard)
        {
            var card = Card("Яскравість і таймер підсвітки", lightingOem);
            var brightness = Select(card, new[] { "Вимкнено", "1", "2", "3", "4 · максимум" }, keyboard.Brightness, "Яскравість");
            var enabled = new CheckBox { Content = "Вимикати підсвітку за таймером", IsChecked = keyboard.TimerEnabled, Margin = new Thickness(0, 10, 0, 0) };
            enabled.SetResourceReference(Control.ForegroundProperty, "Ink");
            card.Children.Add(enabled);
            var seconds = Field(card, "Таймер, секунди", keyboard.TimerSeconds.ToString(CultureInfo.InvariantCulture));
            var color = Field(card, "Колір Control Center · #RRGGBB (для профілю «Control Center»)", $"#{keyboard.Red:X2}{keyboard.Green:X2}{keyboard.Blue:X2}");
            color.MaxLength = 7;
            card.Children.Add(Button("Застосувати", () =>
            {
                if (!TryReadColor(color.Text, out var rgb) ||
                    !int.TryParse(seconds.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var timer))
                    throw new FormatException();
                return Save(new OemChange(Keyboard: new OemKeyboard(rgb >> 16, (rgb >> 8) & 255, rgb & 255,
                    brightness.SelectedIndex, enabled.IsChecked == true, timer)), lightingNote);
            }, true));
        }
    }

    private static FrameworkElement Gauge(string name, int? percent)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        panel.Children.Add(new TextBlock { Text = $"Вентилятор {name}", Opacity = 0.8 });
        var value = new TextBlock { Text = percent is int p ? p + "%" : "—", FontSize = 30, FontWeight = FontWeights.SemiBold };
        value.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        panel.Children.Add(value);
        var bar = new ProgressBar { Height = 5, Maximum = 100, Value = percent ?? 0 };
        bar.SetResourceReference(Control.ForegroundProperty, "Accent");
        bar.SetResourceReference(Control.BackgroundProperty, "Field");
        panel.Children.Add(bar);
        return panel;
    }

    private async Task Save(OemChange request, TextBlock note)
    {
        if (busy)
            return;
        busy = true;
        note.Text = "Застосовую…";
        try
        {
            var result = await bridge.SendAsync<OemResult>(new DesktopCommand("oem-save", Oem: request));
            if (result?.Controls is { } controls)
                Render(controls);
            note.Text = result?.Applied == true ? "Застосовано й підтверджено ноутбуком." : result?.Error switch
            {
                "invalid" => "Перевірте значення.", "thermal" => "Зміну тимчасово утримує термозахист.",
                "active-curve" => "Перейдіть в автоматичний режим вентиляторів, щоб змінити цю криву.",
                "unsupported" => "Ця функція недоступна на цьому ноутбуці.",
                _ => "Ноутбук не підтвердив зміну, попередній стан відновлено."
            };
        }
        catch (Exception) { note.Text = "Не вдалося застосувати налаштування."; }
        finally { busy = false; }
    }

    private static StackPanel Card(string title, Panel target)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold });
        var border = new Border { Child = content };
        border.SetResourceReference(FrameworkElement.StyleProperty, "Card");
        target.Children.Add(border);
        return content;
    }

    private static Button Button(string label, Func<Task> action, bool strong = false)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 12, 8, 0) };
        if (strong)
            button.SetResourceReference(FrameworkElement.StyleProperty, "StrongButton");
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
