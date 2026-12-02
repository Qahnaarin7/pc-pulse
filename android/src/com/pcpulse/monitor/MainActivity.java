package com.pcpulse.monitor;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.app.NotificationManager;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.graphics.Insets;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.net.ConnectivityManager;
import android.net.Network;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.view.inputmethod.InputMethodManager;
import android.widget.BaseAdapter;
import android.widget.EditText;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ListView;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.Switch;
import android.widget.TextView;

import org.json.JSONArray;
import org.json.JSONObject;

import java.time.LocalTime;
import java.time.OffsetDateTime;
import java.time.ZoneId;
import java.time.format.DateTimeFormatter;
import java.time.format.DateTimeParseException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;

import javax.net.ssl.SSLException;

public final class MainActivity extends Activity {
    private static final int MATCH = ViewGroup.LayoutParams.MATCH_PARENT;
    private static final int WRAP = ViewGroup.LayoutParams.WRAP_CONTENT;
    private static final int NOTIFICATION_PERMISSION = 19;
    private static final int BLUETOOTH_PERMISSION = 20;
    private static final Locale UK = Locale.forLanguageTag("uk-UA");
    private static final DateTimeFormatter CLOCK = DateTimeFormatter.ofPattern("HH:mm:ss");

    private final Handler handler = new Handler(Looper.getMainLooper());
    private final ExecutorService network = Executors.newSingleThreadExecutor();
    private final Runnable poll = this::requestSnapshot;
    private final Runnable networkChanged = () -> {
        if (this.resumed && !this.setup) {
            restartPolling();
        }
    };
    private final ConnectivityManager.NetworkCallback connectivity = new ConnectivityManager.NetworkCallback() {
        @Override public void onAvailable(Network network) {
            handler.removeCallbacks(networkChanged);
            handler.postDelayed(networkChanged, 350);
        }
    };
    private boolean connectivityRegistered;
    private SharedPreferences preferences;
    private SavedComputers computers;
    private PulsePalette palette;
    private boolean day;
    private String themeMode;
    private PcConnection pc;
    private Future<?> request;
    private int generation;
    private int failures;
    private boolean resumed;
    private Runnable refreshProtection;
    private Runnable refreshKeyboard;
    private boolean setup;
    private int settingsSection;
    private int hardwareSection;
    private boolean processes;
    private boolean sensors;
    private boolean sortByRam;
    private boolean hasData;
    private String lastUpdate;
    private double processWindow;
    private String host;
    private String search = "";
    private LinearLayout root;
    private TextView hostView;
    private TextView statusView;
    private TextView reconnect;
    private TextView processSummary;
    private MetricCard cpu;
    private MetricCard memory;
    private MetricCard temperature;
    private LinearLayout gpuContainer;
    private TextView diskTemperatures;
    private TextView memoryTemperatures;
    private LinearLayout coolingCard;
    private LinearLayout coolingButtons;
    private TextView coolingReading;
    private TextView coolingFeedback;
    private String displayedCoolingMode;
    private boolean displayedCanControl;
    private ProcessAdapter processAdapter;
    private ListView processList;
    private List<ProcessInfo> allProcesses = Collections.emptyList();
    private TextView alertFeedback;
    private Switch alertSwitch;

    @Override protected void onCreate(Bundle state) {
        preferences = getSharedPreferences("pc_pulse", MODE_PRIVATE);
        String previousTheme = preferences.contains("day_theme")
                ? (preferences.getBoolean("day_theme", false) ? "day" : "night") : "system";
        themeMode = preferences.getString("theme_mode", previousTheme);
        int nightMode = getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        day = "day".equals(themeMode) ||
                (!"night".equals(themeMode) && nightMode != Configuration.UI_MODE_NIGHT_YES);
        palette = PulsePalette.forDay(day);
        setTheme(day ? R.style.PulseThemeDay : R.style.PulseTheme);
        super.onCreate(state);
        sensors = preferences.getBoolean("sensors", true);
        computers = new SavedComputers(preferences);
        if (computers.selected() != null) {
            pc = PcConnection.fromCode(computers.selected().code);
        }
        processes = state != null && state.getBoolean("processes");
        sortByRam = state != null && state.getBoolean("sortByRam");
        setup = pc == null || state != null && state.getBoolean("setup");
        settingsSection = state == null ? 0 : state.getInt("settingsSection");
        hardwareSection = state == null ? 0 : state.getInt("hardwareSection");
        getWindow().setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_ADJUST_RESIZE);
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
        }
        render();
        if (Build.VERSION.SDK_INT >= 30) {
            int flags = WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS |
                    WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
            WindowInsetsController controller = getWindow().getDecorView().getWindowInsetsController();
            if (controller != null) {
                controller.setSystemBarsAppearance(day ? flags : 0, flags);
            }
        }
    }

    @Override protected void onSaveInstanceState(Bundle state) {
        state.putBoolean("processes", processes);
        state.putBoolean("sortByRam", sortByRam);
        state.putBoolean("setup", setup);
        state.putInt("settingsSection", settingsSection);
        state.putInt("hardwareSection", hardwareSection);
        super.onSaveInstanceState(state);
    }

    @Override protected void onResume() {
        super.onResume();
        resumed = true;
        if (!setup) {
            setStatus("Підключення…", palette.muted);
            restartPolling();
        } else if (refreshProtection != null) {
            handler.post(refreshProtection);
        }
        if (setup && refreshKeyboard != null) {
            handler.post(refreshKeyboard);
        }
    }

    @Override protected void onStart() {
        super.onStart();
        try {
            getSystemService(ConnectivityManager.class).registerDefaultNetworkCallback(connectivity);
            connectivityRegistered = true;
        } catch (RuntimeException ignored) {
            // Periodic reconnect is available even when Android cannot supply network callbacks.
        }
    }

    @Override protected void onStop() {
        if (connectivityRegistered) {
            getSystemService(ConnectivityManager.class).unregisterNetworkCallback(connectivity);
            connectivityRegistered = false;
        }
        handler.removeCallbacks(networkChanged);
        super.onStop();
    }

    @Override protected void onPause() {
        resumed = false;
        if (refreshProtection != null) {
            handler.removeCallbacks(refreshProtection);
        }
        if (refreshKeyboard != null) {
            handler.removeCallbacks(refreshKeyboard);
        }
        stopPolling();
        super.onPause();
    }

    @Override protected void onDestroy() {
        network.shutdownNow();
        if (pc != null) {
            pc.close();
        }
        super.onDestroy();
    }

    @Override public void onBackPressed() {
        if (setup && pc != null) {
            openDashboard();
        } else {
            super.onBackPressed();
        }
    }

    private void render() {
        root = column();
        root.setBackground(new GradientDrawable(GradientDrawable.Orientation.TL_BR,
                new int[] {palette.start, palette.background, palette.end}));
        root.setFocusableInTouchMode(true);
        if (Build.VERSION.SDK_INT >= 30) {
            root.setOnApplyWindowInsetsListener((view, insets) -> {
                Insets bars = insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout());
                Insets keyboard = insets.getInsets(WindowInsets.Type.ime());
                view.setPadding(bars.left, bars.top, bars.right, Math.max(bars.bottom, keyboard.bottom));
                return insets;
            });
        }
        setContentView(root);
        addHeader();
        if (setup) {
            renderSetup();
        } else {
            renderDashboard();
        }
    }

    private void addHeader() {
        LinearLayout header = row();
        header.setPadding(dp(20), dp(10), dp(20), dp(10));
        ImageView mark = new ImageView(this);
        mark.setImageDrawable(getDrawable(R.drawable.ic_pulse));
        header.addView(mark, new LinearLayout.LayoutParams(dp(42), dp(42)));
        TextView title = label("PC Pulse", 23, palette.text, true);
        LinearLayout.LayoutParams titleParams = weighted();
        titleParams.leftMargin = dp(12);
        header.addView(title, titleParams);
        if (!setup) {
            header.addView(button("Налаштування", false, () -> {
                setup = true;
                settingsSection = 0;
                stopPolling();
                render();
            }), new LinearLayout.LayoutParams(WRAP, WRAP));
        } else if (pc != null) {
            header.addView(button("Огляд", false, this::openDashboard), new LinearLayout.LayoutParams(WRAP, WRAP));
        }
        root.addView(header, new LinearLayout.LayoutParams(MATCH, WRAP));
    }

    private void renderSetup() {
        refreshProtection = null;
        refreshKeyboard = null;
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        root.addView(scroll, new LinearLayout.LayoutParams(MATCH, 0, 1));
        LinearLayout content = column();
        content.setPadding(dp(20), dp(20), dp(20), dp(28));
        scroll.addView(content, new ScrollView.LayoutParams(MATCH, WRAP));
        add(content, label(pc == null ? "Підключіть комп’ютер" : "Налаштування", 30, palette.text, true), 0);
        if (pc == null) {
            add(content, label("Скопіюйте код із PC Pulse на Windows. Підключення можливе через Wi-Fi, VPN або Cloudflare.",
                    16, palette.muted, false), 10);
        } else {
            LinearLayout menu = row();
            menu.addView(button("З’єднання", settingsSection == 0, () -> showSettingsSection(0)), weighted());
            menu.addView(button("Ноутбук", settingsSection == 1, () -> showSettingsSection(1)), weighted());
            menu.addView(button("Система", settingsSection == 2, () -> showSettingsSection(2)), weighted());
            add(content, menu, 12);
            if (settingsSection == 1) {
                String[] pages = {"Пристрої", "Підсвітка", "Охолодження", "Живлення"};
                LinearLayout sub = row();
                for (int i = 0; i < pages.length; i++) {
                    int page = i;
                    TextView chip = button(pages[i], hardwareSection == i, () -> {
                        hardwareSection = page;
                        showSettingsSection(1);
                    });
                    chip.setTextSize(13);
                    sub.addView(chip, weighted());
                }
                add(content, sub, 10);
                switch (hardwareSection) {
                    case 1:
                        renderLightingSettings(content);
                        renderKeyboardSettings(content);
                        renderOemSettings(content, "lighting");
                        break;
                    case 2:
                        renderOemSettings(content, "cooling");
                        renderProtectionSettings(content);
                        break;
                    case 3:
                        renderOemSettings(content, "power");
                        break;
                    default:
                        renderOemSettings(content, "devices");
                }
                return;
            }
            if (settingsSection == 2) {
                renderAlertSettings(content);
                renderAppearance(content);
                return;
            }
            add(content, button("Збережені ПК", false, this::chooseComputer), 12);
        }

        LinearLayout form = card();
        add(content, form, 24);
        add(form, label("Код підключення", 15, palette.text, true), 0);
        add(form, label("Для мобільного інтернету на ПК відкрийте «Налаштування» → «Доступ через інтернет» і скопіюйте код Cloudflare.",
                13, palette.muted, false), 6);
        EditText input = input("Код із Windows");
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_MULTI_LINE
                | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        input.setTypeface(Typeface.MONOSPACE);
        input.setMaxLines(4);
        input.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        input.setContentDescription("Код підключення");
        add(form, input, 8);
        EditText name = input("Назва ПК · необов’язково");
        name.setSingleLine(true);
        name.setContentDescription("Назва ПК");
        name.setFilters(new android.text.InputFilter[] {new android.text.InputFilter.LengthFilter(48)});
        add(form, name, 8);
        Switch replace = new Switch(this);
        if (pc != null) {
            replace.setText("Оновити код вибраного ПК");
            replace.setTextColor(palette.text);
            styleSwitch(replace);
            add(form, replace, 8);
        }
        add(form, button("Вставити код", false, () -> {
            ClipboardManager clipboard = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
            ClipData clip = clipboard.getPrimaryClip();
            if (clip != null && clip.getItemCount() > 0) {
                input.setText(clip.getItemAt(0).coerceToText(this));
                input.setSelection(input.length());
            }
        }), 8);
        Switch sensorSwitch = new Switch(this);
        sensorSwitch.setText("Сенсори на екрані огляду");
        sensorSwitch.setTextColor(palette.text);
        sensorSwitch.setTextSize(15);
        sensorSwitch.setMinHeight(dp(50));
        sensorSwitch.setChecked(sensors);
        styleSwitch(sensorSwitch);
        add(form, sensorSwitch, 10);

        TextView error = label("", 14, palette.thermal, false);
        error.setVisibility(View.GONE);
        add(form, error, 4);
        add(form, button(pc == null ? "Підключити" : "Зберегти підключення", true, () -> {
            String code = input.getText().toString().replaceAll("\\s+", "");
            try {
                if (!code.isEmpty() || pc == null) {
                    computers.save(code, name.getText().toString().trim(), replace.isChecked());
                    loadSelectedComputer();
                }
            } catch (IllegalArgumentException invalid) {
                error.setText(invalid.getMessage());
                error.setVisibility(View.VISIBLE);
                return;
            }
            sensors = sensorSwitch.isChecked();
            preferences.edit().putBoolean("sensors", sensors).apply();
            ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE))
                    .hideSoftInputFromWindow(input.getWindowToken(), 0);
            openDashboard();
            requestBluetoothPermission();
        }), 10);
        if (pc != null) {
            String channels = pc.hasBluetooth() ? "Bluetooth" + (pc.hasCloudflare() ? " · Cloudflare" : "")
                    : pc.hasCloudflare() ? "Cloudflare налаштовано" : "Підключення через Wi-Fi / VPN";
            add(form, label(channels,
                    13, palette.muted, false), 12);
            if (pc.hasBluetooth() && Build.VERSION.SDK_INT >= 31 &&
                    checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
                add(form, button("Дозволити Bluetooth", false, this::requestBluetoothPermission), 8);
            }
        } else {
            add(content, label("Код дає доступ до показників ПК. Зберігайте його як пароль.", 14, palette.muted, false), 18);
        }
    }

    private void showSettingsSection(int section) {
        settingsSection = section;
        render();
    }

    private void renderAppearance(LinearLayout content) {
        LinearLayout appearance = card();
        add(appearance, label("Тема", 17, palette.text, true), 0);
        LinearLayout choices = row();
        choices.addView(button("За системою", "system".equals(themeMode), () -> changeTheme("system")), weighted());
        addThemeChoice(choices, "День", "day");
        addThemeChoice(choices, "Ніч", "night");
        add(appearance, choices, 9);
        add(content, appearance, 14);
    }

    private void chooseComputer() {
        List<SavedComputers.Computer> items = computers.list();
        if (items.isEmpty()) {
            return;
        }
        String[] names = new String[items.size()];
        int selected = 0;
        for (int index = 0; index < items.size(); index++) {
            SavedComputers.Computer item = items.get(index);
            names[index] = item.name.isEmpty() ? "Комп’ютер " + (index + 1) : item.name;
            if (item == computers.selected()) {
                selected = index;
            }
        }
        new android.app.AlertDialog.Builder(this).setTitle("Збережені ПК")
                .setSingleChoiceItems(names, selected, (dialog, index) -> {
                    dialog.dismiss();
                    computers.select(items.get(index));
                    loadSelectedComputer();
                    openDashboard();
                }).setNegativeButton("Закрити", null)
                .setNeutralButton("Забути вибраний", (dialog, ignored) -> forgetComputer()).show();
    }

    private void forgetComputer() {
        SavedComputers.Computer active = computers.selected();
        if (active == null) {
            return;
        }
        new android.app.AlertDialog.Builder(this).setTitle("Забути вибраний ПК?")
                .setMessage("Щоб підключити цей ПК знову, знадобиться його код.")
                .setNegativeButton("Скасувати", null).setPositiveButton("Забути", (dialog, ignored) -> {
                    computers.forget(active);
                    loadSelectedComputer();
                    if (pc == null) {
                        setup = true;
                        render();
                    } else {
                        openDashboard();
                    }
                }).show();
    }

    private void loadSelectedComputer() {
        stopPolling();
        if (pc != null) {
            pc.close();
        }
        SavedComputers.Computer active = computers.selected();
        pc = active == null ? null : PcConnection.fromCode(active.code);
        Intent alertService = new Intent(this, ThermalAlertService.class);
        if (pc == null) {
            stopService(alertService);
        } else if (preferences.getBoolean(ThermalAlertService.ENABLED, false) &&
                getSystemService(NotificationManager.class).areNotificationsEnabled()) {
            try { startForegroundService(alertService); }
            catch (IllegalStateException | SecurityException ignored) { }
        }
        host = null;
        processes = false;
        processWindow = Double.NaN;
        allProcesses = Collections.emptyList();
        search = "";
    }

    private void requestBluetoothPermission() {
        if (pc != null && pc.hasBluetooth() && Build.VERSION.SDK_INT >= 31 &&
                checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[] {Manifest.permission.BLUETOOTH_CONNECT}, BLUETOOTH_PERMISSION);
        }
    }

    private void addThemeChoice(LinearLayout choices, String caption, String mode) {
        LinearLayout.LayoutParams params = weighted();
        params.leftMargin = dp(8);
        choices.addView(button(caption, mode.equals(themeMode), () -> changeTheme(mode)), params);
    }

    private void changeTheme(String mode) {
        if (!mode.equals(themeMode)) {
            preferences.edit().putString("theme_mode", mode).apply();
            recreate();
        }
    }

    private void renderAlertSettings(LinearLayout content) {
        LinearLayout form = card();
        add(content, form, 16);
        add(form, label("Сповіщення про температуру", 18, palette.text, true), 0);
        alertSwitch = new Switch(this);
        alertSwitch.setText("Фоновий моніторинг");
        alertSwitch.setTextColor(palette.text);
        alertSwitch.setMinHeight(dp(52));
        alertSwitch.setChecked(preferences.getBoolean(ThermalAlertService.ENABLED, false));
        styleSwitch(alertSwitch);
        add(form, alertSwitch, 6);
        add(form, label("Перевірка кожні 5 с, поки ПК доступний.", 13, palette.muted, false), 0);

        int[] saved = ThermalAlertService.loadThresholds(preferences);
        EditText[] fields = new EditText[saved.length];
        LinearLayout headings = row();
        headings.addView(label("Датчик", 12, palette.muted, true), new LinearLayout.LayoutParams(dp(48), WRAP));
        addThresholdColumn(headings, label("Попередження · °C", 12, palette.muted, true));
        addThresholdColumn(headings, label("Критично · °C", 12, palette.muted, true));
        add(form, headings, 16);
        String[] names = {"CPU", "GPU"};
        for (int index = 0; index < names.length; index++) {
            LinearLayout line = row();
            line.addView(label(names[index], 14, palette.text, true), new LinearLayout.LayoutParams(dp(48), WRAP));
            for (int column = 0; column < 2; column++) {
                int offset = index * 2 + column;
                EditText degrees = input("");
                degrees.setSingleLine(true);
                degrees.setInputType(InputType.TYPE_CLASS_NUMBER);
                degrees.setFilters(new android.text.InputFilter[] {new android.text.InputFilter.LengthFilter(3)});
                degrees.setText(Integer.toString(saved[offset]));
                degrees.setContentDescription(names[index] + (column == 0 ? " попередження, °C" : " критично, °C"));
                fields[offset] = degrees;
                addThresholdColumn(line, degrees);
            }
            add(form, line, 8);
        }

        alertFeedback = label("", 13, palette.muted, false);
        alertFeedback.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        alertFeedback.setVisibility(View.GONE);
        add(form, alertFeedback, 8);
        add(form, button("Зберегти сповіщення", true, () -> saveAlerts(fields)), 10);
    }

    private void renderProtectionSettings(LinearLayout content) {
        PcConnection endpoint = pc;
        endpoint.updateNetwork(this);
        LinearLayout form = card();
        add(content, form, 16);
        add(form, label("Термозахист ПК", 18, palette.text, true), 0);
        add(form, label("ПК вмикає максимальні оберти при критичній температурі CPU або GPU, навіть якщо телефон від’єднано.",
                13, palette.muted, false), 7);
        Switch enabled = new Switch(this);
        enabled.setText("Максимум на критичній температурі");
        enabled.setTextColor(palette.text);
        enabled.setMinHeight(dp(52));
        styleSwitch(enabled);
        add(form, enabled, 4);
        LinearLayout thresholds = row();
        EditText cpu = addProtectionThreshold(thresholds, "Поріг CPU, °C");
        EditText gpu = addProtectionThreshold(thresholds, "Поріг GPU, °C");
        add(form, thresholds, 6);
        TextView state = label("Перевіряю підтримку…", 13, palette.muted, false);
        state.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        add(form, state, 9);
        JSONObject[] synced = {null};
        boolean[] saving = {false};
        TextView save = button("Зберегти термозахист", true, () -> {
            if (saving[0]) {
                return;
            }
            int cpuValue;
            int gpuValue;
            try {
                cpuValue = Integer.parseInt(cpu.getText().toString());
                gpuValue = Integer.parseInt(gpu.getText().toString());
                if (cpuValue < 70 || cpuValue > 100 || gpuValue < 60 || gpuValue > 95) {
                    throw new NumberFormatException();
                }
            } catch (NumberFormatException error) {
                state.setText("Допустимі пороги: CPU 70–100 °C, GPU 60–95 °C.");
                return;
            }
            boolean requested = enabled.isChecked();
            saving[0] = true;
            network.execute(() -> {
                try {
                    JSONObject updated = endpoint.saveProtection(requested, cpuValue, gpuValue);
                    handler.post(() -> {
                        saving[0] = false;
                        synced[0] = updated;
                        updateProtection(form, enabled, cpu, gpu, state, updated, true);
                    });
                } catch (Exception error) {
                    handler.post(() -> {
                        saving[0] = false;
                        state.setText("ПК не підтвердив збереження.");
                    });
                }
            });
        });
        add(form, save, 10);
        setProtectionEnabled(enabled, cpu, gpu, save, false);
        refreshProtection = new Runnable() {
            @Override public void run() {
                if (!resumed || refreshProtection != this || !form.isAttachedToWindow()) {
                    return;
                }
                endpoint.updateNetwork(MainActivity.this);
                network.execute(() -> {
                    try {
                        JSONObject status = endpoint.protectionStatus();
                        handler.post(() -> {
                            if (!saving[0]) {
                                JSONObject previous = synced[0];
                                boolean clean = previous == null || enabled.isChecked() == previous.optBoolean("enabled") &&
                                        cpu.getText().toString().equals(Integer.toString(previous.optInt("cpuCritical", 95))) &&
                                        gpu.getText().toString().equals(Integer.toString(previous.optInt("gpuCritical", 85)));
                                if (clean) {
                                    synced[0] = status;
                                }
                                updateProtection(form, enabled, cpu, gpu, state, status, clean);
                            }
                        });
                    } catch (Exception error) {
                        handler.post(() -> state.setText(protectionError(error)));
                    } finally {
                        handler.post(() -> {
                            if (resumed && refreshProtection == this && form.isAttachedToWindow()) {
                                handler.removeCallbacks(this);
                                handler.postDelayed(this, 5000);
                            }
                        });
                    }
                });
            }
        };
        if (resumed) {
            handler.post(refreshProtection);
        }
    }

    private static String protectionError(Exception error) {
        if (error instanceof PcConnection.RejectedException) {
            return "ПК відхилив код. Скопіюйте новий код підключення з Windows.";
        }
        if (error instanceof PcConnection.ServerResponseException &&
                ((PcConnection.ServerResponseException) error).status == 404) {
            return "На цій адресі відповідає старий агент. Перезапустіть PC Pulse на ПК.";
        }
        return "ПК не відповідає. Перевірте, чи запущено PC Pulse на Windows.";
    }


    private static final String[] LIGHTING_MODES = {"oem", "static", "breathing", "rainbow", "pulse", "two-color",
            "candle", "police", "reactive", "typing"};
    private static final String[] LIGHTING_NAMES = {"Колір Control Center", "Статичний колір", "Дихання", "Веселка",
            "Пульс", "Перелив двох кольорів", "Свічка", "Поліція", "Реакція на клавіші", "Швидкість друку"};
    private static final String[] PRESET_NAMES = {"Білий", "Блакитний", "Фіолетовий", "Рожевий", "Помаранчевий", "Зелений", "Червоний"};
    private static final String[] PRESET_CODES = {"#FFFFFF", "#329DFF", "#9747FF", "#FF55AA", "#FF7F00", "#28E87D", "#FF2727"};

    private static String lightingOwner(String owner) {
        switch (owner) {
            case "effects": return "Зараз світить вибраний профіль PC Pulse.";
            case "temperature": return "Йде 3D-навантаження: клавіатура показує температуру. Профіль повернеться після гри.";
            case "conflict": return "На ПК запущено KbRgb. Закрийте її, щоб PC Pulse керував підсвіткою.";
            case "oem": return "Використовується колір, збережений у Control Center.";
            default: return "Підсвітка недоступна на цьому ПК.";
        }
    }

    private void renderLightingSettings(LinearLayout content) {
        PcConnection endpoint = pc;
        LinearLayout section = column();
        add(content, section, 14);
        TextView note = label("", 13, palette.muted, false);
        note.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        LinearLayout forms = column();
        OemRequest request = change -> {
            if (endpoint != pc || !forms.isEnabled()) {
                return;
            }
            forms.setEnabled(false);
            note.setText(change == null ? "Зчитую профілі підсвітки…" : "Застосовую…");
            endpoint.updateNetwork(this);
            network.execute(() -> {
                try {
                    JSONObject reply = change == null ? endpoint.lightingStatus() : endpoint.saveLighting(change);
                    handler.post(() -> {
                        forms.setEnabled(true);
                        if (endpoint != pc || !section.isAttachedToWindow()) {
                            return;
                        }
                        showLightingForm(forms, reply, note);
                        note.setText(!reply.optBoolean("supported") ? "Підсвітка недоступна на цьому ПК."
                                : change == null ? "" : "Застосовано.");
                    });
                } catch (Exception error) {
                    handler.post(() -> {
                        forms.setEnabled(true);
                        String message = error instanceof PcConnection.ServerResponseException
                                && ((PcConnection.ServerResponseException) error).status == 409
                                ? "ПК не прийняв зміну. Перевірте назву й кольори." : protectionError(error);
                        note.setText(message);
                    });
                }
            });
        };
        forms.setTag(request);
        add(section, note, 6);
        add(section, forms, 0);
        section.post(() -> {
            if (section.isAttachedToWindow()) {
                request.send(null);
            }
        });
    }

    private void showLightingForm(LinearLayout forms, JSONObject status, TextView note) {
        forms.removeAllViews();
        if (!status.optBoolean("supported")) {
            return;
        }
        JSONArray list = status.optJSONArray("profiles");
        if (list == null || list.length() == 0) {
            return;
        }
        String[] names = new String[list.length()];
        for (int i = 0; i < names.length; i++) {
            names[i] = list.optJSONObject(i).optString("name");
        }
        LinearLayout quick = oemCard(forms, "Ефект підсвітки");
        add(quick, label(lightingOwner(status.optString("owner")), 14, palette.muted, false), 6);
        int activeIndex = Math.max(0, java.util.Arrays.asList(names).indexOf(status.optString("active")));
        LinearLayout chips = null;
        for (int i = 0; i < names.length; i++) {
            if (i % 2 == 0) {
                chips = row();
                add(quick, chips, 8);
            }
            String target = names[i];
            TextView chip = button(target, i == activeIndex, () -> sendLighting(forms, note,
                    () -> new JSONObject().put("activate", target)));
            chip.setContentDescription("Профіль " + target + (i == activeIndex ? ", активний" : ""));
            chips.addView(chip, weighted());
        }
        if (names.length % 2 == 1 && chips != null) {
            chips.addView(new View(this), weighted());
        }
        LinearLayout form = oemCard(forms, "Редактор профілю");
        int[] chosen = oemChoice(form, "Профіль для видалення", names, activeIndex);

        JSONObject current = list.optJSONObject(activeIndex);
        add(form, label("Редагування активного профілю", 15, palette.text, true), 16);
        EditText name = oemField(form, "Назва профілю", current.optString("name"));
        int[] mode = oemChoice(form, "Ефект", LIGHTING_NAMES,
                java.util.Arrays.asList(LIGHTING_MODES).indexOf(current.optString("mode")));
        EditText color = oemField(form, "Основний колір · #RRGGBB", current.optString("color"));
        add(form, button("Готові кольори", false, () -> new AlertDialog.Builder(this).setTitle("Основний колір")
                .setItems(PRESET_NAMES, (dialog, index) -> color.setText(PRESET_CODES[index]))
                .setNegativeButton("Скасувати", null).show()), 6);
        View swatch = new View(this);
        GradientDrawable swatchShape = new GradientDrawable();
        swatchShape.setCornerRadius(dp(6));
        swatch.setBackground(swatchShape);
        Runnable paint = () -> {
            String hex = color.getText().toString().trim().replace("#", "");
            if (hex.matches("[0-9a-fA-F]{6}")) {
                swatchShape.setColor(0xFF000000 | Integer.parseInt(hex, 16));
            }
        };
        paint.run();
        color.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int a, int b, int c) { }
            @Override public void onTextChanged(CharSequence s, int a, int b, int c) { }
            @Override public void afterTextChanged(Editable s) { paint.run(); }
        });
        form.addView(swatch, new LinearLayout.LayoutParams(MATCH, dp(18)));
        EditText color2 = oemField(form, "Другий колір (перелив) · #RRGGBB", current.optString("color2"));
        String[] speeds = {"0.25", "0.5", "0.75", "1", "1.5", "2", "3", "4"};
        int speedIndex = 3;
        for (int i = 0; i < speeds.length; i++) {
            if (Math.abs(Double.parseDouble(speeds[i]) - current.optDouble("speed", 1)) < 0.01) {
                speedIndex = i;
            }
        }
        int[] speed = oemChoice(form, "Швидкість ефекту", speeds, speedIndex);
        add(form, button("Зберегти й увімкнути", true, () -> sendLighting(forms, note, () -> {
            String c1 = color.getText().toString().trim().replace("#", "");
            String c2 = color2.getText().toString().trim().replace("#", "");
            String title = name.getText().toString().trim();
            if (!c1.matches("[0-9a-fA-F]{6}") || !c2.matches("[0-9a-fA-F]{6}") || title.isEmpty() || title.length() > 40) {
                throw new NumberFormatException();
            }
            return new JSONObject().put("save", new JSONObject().put("name", title).put("mode", LIGHTING_MODES[mode[0]])
                    .put("color", "#" + c1.toUpperCase(java.util.Locale.ROOT)).put("color2", "#" + c2.toUpperCase(java.util.Locale.ROOT))
                    .put("speed", Double.parseDouble(speeds[speed[0]])));
        })), 10);
        add(form, button("Видалити вибраний профіль", false, () -> sendLighting(forms, note,
                () -> new JSONObject().put("delete", names[chosen[0]]))), 6);
        add(form, label("Клавіатура однозонна, тому показує один колір. Під час ігор, якщо увімкнено температурну індикацію, "
                + "підсвітка тимчасово показує температуру, а потім повертає цей профіль.", 13, palette.muted, false), 10);
    }

    private void sendLighting(LinearLayout forms, TextView note, OemFields fields) {
        try {
            ((OemRequest) forms.getTag()).send(fields.read());
        } catch (Exception error) {
            note.setText("Перевірте назву та кольори (#RRGGBB).");
        }
    }

    private void renderKeyboardSettings(LinearLayout content) {
        PcConnection endpoint = pc;
        LinearLayout form = card();
        add(content, form, 14);
        add(form, label("Температура кольором клавіатури", 18, palette.text, true), 0);
        Switch enabled = new Switch(this);
        enabled.setText("Показувати нагрів підсвіткою");
        enabled.setTextColor(palette.text);
        enabled.setMinHeight(dp(48));
        styleSwitch(enabled);
        add(form, enabled, 7);
        Switch threeDOnly = new Switch(this);
        threeDOnly.setText("Лише в іграх та 3D-програмах");
        threeDOnly.setTextColor(palette.text);
        threeDOnly.setMinHeight(dp(48));
        styleSwitch(threeDOnly);
        add(form, threeDOnly, 4);
        add(form, label("Поза 3D клавіатура використовує збережений ручний колір.", 13, palette.muted, false), 3);
        LinearLayout cpu = row();
        LinearLayout gpu = row();
        EditText[] input = {addProtectionThreshold(cpu, "CPU · жовтий, °C"), addProtectionThreshold(cpu, "CPU · червоний, °C"),
                addProtectionThreshold(gpu, "GPU · жовтий, °C"), addProtectionThreshold(gpu, "GPU · червоний, °C")};
        add(form, cpu, 8);
        add(form, gpu, 8);
        TextView note = label("Перевіряю підтримку…", 13, palette.muted, false);
        note.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        add(form, note, 9);
        String[] keys = {"cpuWarm", "cpuHot", "gpuWarm", "gpuHot"};
        JSONObject[] applied = {null};
        boolean[] saving = {false};
        TextView save = button("Зберегти пороги кольорів", true, () -> {
            if (saving[0]) {
                return;
            }
            int[] thresholds = new int[input.length];
            try {
                for (int i = 0; i < input.length; i++) {
                    thresholds[i] = Integer.parseInt(input[i].getText().toString());
                }
                if (thresholds[0] < 35 || thresholds[0] >= thresholds[1] || thresholds[1] > 100 ||
                        thresholds[2] < 35 || thresholds[2] >= thresholds[3] || thresholds[3] > 95) {
                    throw new NumberFormatException();
                }
            } catch (NumberFormatException error) {
                note.setText("Жовтий поріг має бути нижчим. Межі CPU 35–100 °C і GPU 35–95 °C.");
                return;
            }
            boolean requested = enabled.isChecked();
            Boolean only3D = threeDOnly.isEnabled() ? threeDOnly.isChecked() : null;
            saving[0] = true;
            endpoint.updateNetwork(this);
            network.execute(() -> {
                try {
                    JSONObject current = endpoint.saveKeyboard(requested, thresholds, only3D);
                    handler.post(() -> {
                        saving[0] = false;
                        applied[0] = current.optJSONObject("settings");
                        showKeyboardState(current, note);
                    });
                } catch (Exception error) {
                    handler.post(() -> {
                        saving[0] = false;
                        note.setText("ПК не підтвердив збереження порогів.");
                    });
                }
            });
        });
        add(form, save, 10);
        enabled.setEnabled(false);
        threeDOnly.setEnabled(false);
        save.setEnabled(false);
        for (EditText field : input) {
            field.setEnabled(false);
        }
        refreshKeyboard = new Runnable() {
            @Override public void run() {
                if (!resumed || refreshKeyboard != this || !form.isAttachedToWindow()) {
                    return;
                }
                endpoint.updateNetwork(MainActivity.this);
                network.execute(() -> {
                    try {
                        JSONObject status = endpoint.keyboardStatus();
                        handler.post(() -> {
                            if (saving[0]) {
                                return;
                            }
                            JSONObject current = status.optJSONObject("settings");
                            boolean supported = status.optBoolean("supported");
                            enabled.setEnabled(supported);
                            threeDOnly.setEnabled(supported && current != null && current.has("threeDOnly"));
                            save.setEnabled(supported);
                            boolean clean = applied[0] == null || enabled.isChecked() == applied[0].optBoolean("enabled")
                                    && threeDOnly.isChecked() == applied[0].optBoolean("threeDOnly");
                            for (int i = 0; i < input.length; i++) {
                                input[i].setEnabled(supported);
                                clean &= applied[0] == null || input[i].getText().toString().equals(applied[0].optString(keys[i]));
                            }
                            if (clean && current != null) {
                                enabled.setChecked(current.optBoolean("enabled"));
                                threeDOnly.setChecked(current.optBoolean("threeDOnly"));
                                for (int i = 0; i < input.length; i++) {
                                    String value = current.optString(keys[i]);
                                    if (!value.contentEquals(input[i].getText())) {
                                        input[i].setText(value);
                                    }
                                }
                                applied[0] = current;
                            }
                            showKeyboardState(status, note);
                        });
                    } catch (Exception error) {
                        handler.post(() -> note.setText(protectionError(error)));
                    } finally {
                        handler.post(() -> {
                            if (resumed && refreshKeyboard == this && form.isAttachedToWindow()) {
                                handler.removeCallbacks(this);
                                handler.postDelayed(this, 5000);
                            }
                        });
                    }
                });
            }
        };
        if (resumed) {
            handler.post(refreshKeyboard);
        }
    }

    private void renderOemSettings(LinearLayout content, String page) {
        PcConnection endpoint = pc;
        LinearLayout section = column();
        add(content, section, 14);
        TextView note = label("", 13, palette.muted, false);
        note.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        LinearLayout forms = column();
        OemRequest request = change -> {
            if (endpoint != pc || !forms.isEnabled()) {
                return;
            }
            forms.setEnabled(false);
            note.setText(change == null ? "Зчитую налаштування…" : "Застосовую…");
            endpoint.updateNetwork(this);
            network.execute(() -> {
                try {
                    JSONObject reply = change == null ? endpoint.oemControls() : endpoint.saveOem(change);
                    handler.post(() -> {
                        forms.setEnabled(true);
                        if (endpoint != pc || !section.isAttachedToWindow()) {
                            return;
                        }
                        boolean applied = change == null || reply.optBoolean("applied");
                        JSONObject state = change == null ? reply : reply.optJSONObject("controls");
                        if (state != null) {
                            showOemForms(forms, state, note, page);
                        }
                        if (applied) {
                            note.setText(forms.getChildCount() == 0 ? "Керування Gigabyte недоступне на цьому ПК."
                                    : change == null ? "" : "Застосовано й підтверджено ноутбуком.");
                        } else {
                            String reason = reply.optString("error");
                            switch (reason) {
                                case "invalid": note.setText("Перевірте введені значення."); break;
                                case "thermal": note.setText("Зміну тимчасово утримує термозахист."); break;
                                case "active-curve": note.setText("Перейдіть в автоматичний режим, щоб змінити цю криву."); break;
                                case "unsupported": note.setText("Ця функція недоступна на цьому ноутбуці."); break;
                                default: note.setText("Ноутбук не підтвердив зміну, попередній стан відновлено.");
                            }
                        }
                    });
                } catch (Exception error) {
                    handler.post(() -> {
                        forms.setEnabled(true);
                        note.setText(protectionError(error));
                    });
                }
            });
        };
        forms.setTag(request);
        add(section, note, 6);
        add(section, forms, 0);
        section.post(() -> {
            if (section.isAttachedToWindow()) {
                request.send(null);
            }
        });
    }

    private interface OemRequest {
        void send(JSONObject change);
    }

    private interface OemFields {
        JSONObject read() throws Exception;
    }

    private static final String[][][] PREFERENCE_TILES = {
            {{"win", "⊞", "Блокування Win", "winLock"}, {"swap", "⇄", "Обмін Win і Fn", "swapWinFn"}, {"fn", "Fn", "Фіксація Fn", "fnLock"}},
            {{"camera", "◉", "Камера", "camera"}, {"touchpad", "▭", "Тачпад", "touchpad"}, {"airplane", "✈", "Режим польоту", "airplane"}},
            {{"num", "Num", "Num Lock", "numLock"}, {"scroll", "Scr", "Scroll Lock", "scrollLock"}, {"caps", "Caps", "Caps Lock", "capsLock"}}
    };

    private void showOemForms(LinearLayout forms, JSONObject state, TextView note, String page) {
        forms.removeAllViews();
        if (page.equals("devices")) {
            JSONObject prefs = state.optJSONObject("preferences");
            if (prefs == null) {
                return;
            }
            String[] titles = {"Клавіші", "Пристрої", "Індикатори клавіатури"};
            for (int r = 0; r < PREFERENCE_TILES.length; r++) {
                LinearLayout form = oemCard(forms, titles[r]);
                LinearLayout line = row();
                for (String[] tile : PREFERENCE_TILES[r]) {
                    boolean known = !prefs.isNull(tile[3]);
                    boolean on = prefs.optBoolean(tile[3]);
                    line.addView(preferenceTile(tile[1], tile[2], known, on, () -> {
                        if (tile[0].equals("airplane") && !on) {
                            new AlertDialog.Builder(this).setTitle("Режим польоту")
                                    .setMessage("На ПК вимкнуться Wi-Fi і Bluetooth, і телефон втратить з’єднання, доки режим не вимкнуть на самому ПК.")
                                    .setPositiveButton("Увімкнути", (d, w) -> sendPreference(forms, tile[0], true))
                                    .setNegativeButton("Скасувати", null).show();
                            return;
                        }
                        sendPreference(forms, tile[0], !on);
                    }), weighted());
                }
                add(form, line, 10);
            }
            return;
        }
        if (page.equals("cooling")) {
            JSONObject duty = state.optJSONObject("fanDuty");
            if (duty != null) {
                LinearLayout form = oemCard(forms, "Вентилятори");
                LinearLayout line = row();
                line.addView(fanGauge("CPU", duty.isNull("cpuPercent") ? -1 : duty.optInt("cpuPercent")), weighted());
                line.addView(fanGauge("GPU", duty.isNull("gpuPercent") ? -1 : duty.optInt("gpuPercent")), weighted());
                add(form, line, 10);
            }
            showFanCurves(forms, state, note);
            return;
        }
        if (page.equals("lighting")) {
            showKeyboardBrightness(forms, state, note);
            return;
        }
        if (!state.isNull("power")) {
            LinearLayout form = oemCard(forms, "Профіль живлення");
            String[] modes = {"quiet", "performance", "entertainment"};
            int selected = java.util.Arrays.asList(modes).indexOf(state.optString("power"));
            int[] mode = oemChoice(form, "Режим", new String[]{"Тихий", "Продуктивність", "Розваги"}, selected);
            oemButton(forms, form, note, "Застосувати профіль",
                    () -> new JSONObject().put("power", modes[mode[0]]));
        }
        JSONObject charge = state.optJSONObject("charge");
        if (charge != null) {
            LinearLayout form = oemCard(forms, "FlexiCharger");
            String[] modes = {"maximum", "recommended", "custom"};
            int selected = java.util.Arrays.asList(modes).indexOf(charge.optString("mode"));
            int[] mode = oemChoice(form, "Ліміт заряджання",
                    new String[]{"До 100%", "Рекомендований 70–80%", "Власні пороги"}, selected);
            String[] starts = oemChoices(charge.optJSONArray("startChoices"));
            String[] stops = oemChoices(charge.optJSONArray("stopChoices"));
            if (starts.length > 0 && stops.length > 0) {
                int[] start = oemChoice(form, "Початок заряджання, %",
                        starts, java.util.Arrays.asList(starts).indexOf(charge.optString("start")));
                int[] stop = oemChoice(form, "Зупинка заряджання, %",
                        stops, java.util.Arrays.asList(stops).indexOf(charge.optString("stop")));
                oemButton(forms, form, note, "Застосувати заряджання", () -> new JSONObject().put("chargeMode", modes[mode[0]])
                        .put("start", Integer.parseInt(starts[start[0]])).put("stop", Integer.parseInt(stops[stop[0]])));
            }
        }
    }

    private void showKeyboardBrightness(LinearLayout forms, JSONObject state, TextView note) {
        JSONObject keyboard = state.optJSONObject("keyboard");
        if (keyboard != null) {
            LinearLayout form = oemCard(forms, "Яскравість і таймер підсвітки");
            EditText color = oemField(form, "Колір Control Center · #RRGGBB", String.format(java.util.Locale.ROOT,
                    "#%02X%02X%02X", keyboard.optInt("red"), keyboard.optInt("green"), keyboard.optInt("blue")));
            color.setSingleLine(true);
            color.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(7)});
            String[] colorNames = {"Білий", "Блакитний", "Фіолетовий", "Рожевий", "Помаранчевий", "Зелений", "Червоний"};
            String[] colorCodes = {"#FFFFFF", "#329DFF", "#9747FF", "#FF55AA", "#FF7F00", "#28E87D", "#FF2727"};
            add(form, button("Обрати колір", false, () -> new AlertDialog.Builder(this).setTitle("Колір підсвітки")
                    .setItems(colorNames, (dialog, index) -> color.setText(colorCodes[index]))
                    .setNegativeButton("Скасувати", null).show()), 6);
            int[] brightness = oemChoice(form, "Яскравість", new String[]{"Вимкнено", "1", "2", "3", "4"},
                    keyboard.optInt("brightness"));
            Switch timer = new Switch(this);
            timer.setText("Вимикати підсвітку за таймером");
            timer.setTextColor(palette.text);
            timer.setChecked(keyboard.optBoolean("timerEnabled"));
            styleSwitch(timer);
            add(form, timer, 8);
            EditText seconds = oemField(form, "Таймер, секунди", keyboard.optString("timerSeconds"));
            seconds.setInputType(InputType.TYPE_CLASS_NUMBER);
            oemButton(forms, form, note, "Застосувати підсвітку", () -> {
                String hex = color.getText().toString().trim();
                if (!hex.matches("#?[0-9a-fA-F]{6}")) {
                    throw new NumberFormatException();
                }
                int rgb = Integer.parseInt(hex.replace("#", ""), 16);
                return new JSONObject().put("keyboard", new JSONObject()
                        .put("red", rgb >> 16).put("green", (rgb >> 8) & 255).put("blue", rgb & 255)
                        .put("brightness", brightness[0]).put("timerEnabled", timer.isChecked())
                        .put("timerSeconds", Integer.parseInt(seconds.getText().toString())));
            });
        }
    }

    private void showFanCurves(LinearLayout forms, JSONObject state, TextView note) {
        JSONArray profiles = state.optJSONArray("fanProfiles");
        if (profiles != null) {
            for (int index = 0; index < profiles.length(); index++) {
                JSONObject profile = profiles.optJSONObject(index);
                if (profile == null) {
                    continue;
                }
                String name = profile.optString("name");
                String caption = name;
                switch (name) {
                    case "quiet": caption = "Тихий"; break;
                    case "entertainment": caption = "Розваги"; break;
                    case "performance": caption = "Продуктивність"; break;
                }
                LinearLayout form = oemCard(forms, "Криві вентиляторів · " + caption);
                add(form, label("Крива CPU", 14, palette.text, true), 10);
                FanCurveView cpu = new FanCurveView(this, profile.optJSONArray("cpu"), palette.accent, palette.muted, palette.field);
                add(form, cpu, 6);
                add(form, label("Крива GPU", 14, palette.text, true), 12);
                FanCurveView gpu = new FanCurveView(this, profile.optJSONArray("gpu"), palette.accent, palette.muted, palette.field);
                add(form, gpu, 6);
                oemButton(forms, form, note, "Зберегти криву", () -> new JSONObject().put("fan", new JSONObject()
                        .put("name", name).put("cpu", cpu.toJson()).put("gpu", gpu.toJson())));
            }
        }
    }


    private TextView preferenceTile(String glyph, String caption, boolean known, boolean on, Runnable action) {
        TextView tile = new TextView(this);
        tile.setText(glyph + "\n" + caption);
        tile.setGravity(Gravity.CENTER);
        tile.setTextSize(13);
        tile.setMinHeight(dp(92));
        tile.setPadding(dp(4), dp(10), dp(4), dp(10));
        tile.setTextColor(!known ? palette.muted : on ? palette.accent : palette.text);
        GradientDrawable shape = new GradientDrawable();
        shape.setCornerRadius(dp(12));
        shape.setColor(on ? (palette.accent & 0x00FFFFFF) | 0x33000000 : palette.field);
        shape.setStroke(dp(on ? 2 : 1), on ? palette.accent : palette.border);
        tile.setBackground(shape);
        tile.setAlpha(known ? 1f : 0.45f);
        tile.setEnabled(known);
        tile.setContentDescription(caption + ", " + (!known ? "недоступно" : on ? "увімкнено" : "вимкнено"));
        tile.setOnClickListener(view -> action.run());
        LinearLayout.LayoutParams margins = new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1);
        margins.setMargins(dp(4), 0, dp(4), 0);
        tile.setLayoutParams(margins);
        return tile;
    }

    private void sendPreference(LinearLayout forms, String key, boolean on) {
        try {
            ((OemRequest) forms.getTag()).send(new JSONObject().put("switch", key).put("switchOn", on));
        } catch (Exception ignored) {
        }
    }

    private LinearLayout fanGauge(String name, int percent) {
        LinearLayout box = column();
        add(box, label("Вентилятор " + name, 13, palette.muted, false), 0);
        add(box, label(percent < 0 ? "—" : percent + "%", 28, palette.accent, true), 2);
        android.widget.ProgressBar bar = new android.widget.ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        bar.setMax(100);
        bar.setProgress(Math.max(0, percent));
        bar.setProgressTintList(android.content.res.ColorStateList.valueOf(palette.accent));
        add(box, bar, 4);
        return box;
    }

    private LinearLayout oemCard(LinearLayout parent, String title) {
        LinearLayout form = card();
        add(form, label(title, 18, palette.text, true), 0);
        add(parent, form, 12);
        return form;
    }

    private void oemButton(LinearLayout forms, LinearLayout form, TextView note, String title, OemFields fields) {
        TextView feedback = label("", 13, palette.muted, false);
        feedback.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        add(form, button(title, true, () -> {
            try {
                feedback.setText("");
                ((OemRequest) forms.getTag()).send(fields.read());
                note.requestFocus();
            } catch (Exception error) {
                feedback.setText("Перевірте формат введених значень.");
            }
        }), 10);
        add(form, feedback, 4);
    }

    private EditText oemField(LinearLayout form, String caption, String value) {
        add(form, label(caption, 13, palette.muted, false), 8);
        EditText field = input("");
        field.setContentDescription(caption);
        field.setText(value);
        add(form, field, 4);
        return field;
    }

    private int[] oemChoice(LinearLayout form, String title, String[] values, int selected) {
        int[] choice = {Math.max(0, selected)};
        TextView[] control = new TextView[1];
        control[0] = button(title + " · " + values[choice[0]], false, () -> new AlertDialog.Builder(this)
                .setTitle(title).setSingleChoiceItems(values, choice[0], (dialog, index) -> {
                    choice[0] = index;
                    control[0].setText(title + " · " + values[index]);
                    dialog.dismiss();
                }).setNegativeButton("Скасувати", null).show());
        add(form, control[0], 8);
        return choice;
    }

    private static String[] oemChoices(JSONArray values) {
        String[] result = new String[values == null ? 0 : values.length()];
        for (int i = 0; i < result.length; i++) {
            result[i] = values.optString(i);
        }
        return result;
    }

    private void showKeyboardState(JSONObject status, TextView note) {
        String message;
        switch (status.optString("state")) {
            case "green": message = "Зелений · нижче жовтих порогів"; break;
            case "yellow": message = "Жовтий · підвищена температура"; break;
            case "red": message = "Червоний · досягнуто червоного порога"; break;
            case "unsupported": message = "На цьому ПК керування підсвіткою недоступне."; break;
            case "off": message = "Вимкнено. Клавіатура використовує збережений колір."; break;
            case "manual": message = "Збережений колір · очікування 3D-навантаження."; break;
            case "3d-unavailable": message = "Збережений колір · лічильник 3D недоступний."; break;
            case "unavailable": message = "Драйвер поки не підтвердив зміну кольору."; break;
            default: message = "Очікування температури…";
        }
        setText(note, message);
    }

    private EditText addProtectionThreshold(LinearLayout thresholds, String caption) {
        LinearLayout column = column();
        add(column, label(caption, 12, palette.muted, true), 0);
        EditText temperature = input("");
        temperature.setSingleLine(true);
        temperature.setInputType(InputType.TYPE_CLASS_NUMBER);
        temperature.setFilters(new android.text.InputFilter[] {new android.text.InputFilter.LengthFilter(3)});
        temperature.setContentDescription(caption);
        add(column, temperature, 6);
        LinearLayout.LayoutParams params = weighted();
        if (thresholds.getChildCount() > 0) {
            params.leftMargin = dp(8);
        }
        thresholds.addView(column, params);
        return temperature;
    }

    private void updateProtection(LinearLayout form, Switch enabled, EditText cpu, EditText gpu,
                                  TextView status, JSONObject value, boolean replaceValues) {
        if (!form.isAttachedToWindow()) {
            return;
        }
        boolean supported = value.optBoolean("supported");
        if (replaceValues) {
            enabled.setChecked(value.optBoolean("enabled"));
            String cpuValue = Integer.toString(value.optInt("cpuCritical", 95));
            String gpuValue = Integer.toString(value.optInt("gpuCritical", 85));
            if (!cpuValue.contentEquals(cpu.getText())) {
                cpu.setText(cpuValue);
            }
            if (!gpuValue.contentEquals(gpu.getText())) {
                gpu.setText(gpuValue);
            }
        }
        View save = form.getChildAt(form.getChildCount() - 1);
        setProtectionEnabled(enabled, cpu, gpu, save, supported);
        String state;
        switch (value.optString("state")) {
            case "unsupported": state = "Ця модель не надає керування вентиляторами PC Pulse."; break;
            case "off": state = "Вимкнено."; break;
            case "watching": state = "ПК перевіряє температури приблизно кожні 2 с."; break;
            case "maximum": state = "Термозахист тримає максимальні оберти."; break;
            case "recovering": state = "ПК чекає стабільного охолодження."; break;
            case "manualMaximum": state = "Вентилятори вже в режимі «Максимум»."; break;
            case "critical":
            case "restricted": state = "Поточний профіль Control Center обмежує керування."; break;
            case "unconfirmed": state = "Control Center ще не підтвердив зміну режиму."; break;
            default: state = "Очікування показників датчиків.";
        }
        status.setText(state);
    }

    private static void setProtectionEnabled(View enabled, View cpu, View gpu, View save, boolean available) {
        enabled.setEnabled(available);
        cpu.setEnabled(available);
        gpu.setEnabled(available);
        save.setEnabled(available);
    }

    private void addThresholdColumn(LinearLayout row, View content) {
        LinearLayout.LayoutParams params = weighted();
        params.leftMargin = dp(8);
        row.addView(content, params);
    }

    private void saveAlerts(EditText[] fields) {
        int[] values = new int[fields.length];
        try {
            for (int index = 0; index < fields.length; index++) {
                values[index] = Integer.parseInt(fields[index].getText().toString().trim());
                if (values[index] < ThermalAlertService.MIN_THRESHOLD ||
                        values[index] > ThermalAlertService.MAX_THRESHOLD) {
                    throw new NumberFormatException();
                }
            }
        } catch (NumberFormatException invalid) {
            showAlertFeedback("Вкажіть цілі температури від 30 до 110 °C.", palette.thermal);
            return;
        }
        if (values[0] >= values[1] || values[2] >= values[3]) {
            showAlertFeedback("Критичний поріг має бути вищим за відповідне попередження.", palette.thermal);
            return;
        }
        SharedPreferences.Editor editor = preferences.edit();
        for (int index = 0; index < values.length; index++) {
            editor.putInt(ThermalAlertService.THRESHOLD_KEYS[index], values[index]);
        }
        editor.apply();
        View focused = getCurrentFocus();
        if (focused != null) {
            ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE))
                    .hideSoftInputFromWindow(focused.getWindowToken(), 0);
            focused.clearFocus();
        }
        boolean enabled = alertSwitch.isChecked();
        if (enabled && Build.VERSION.SDK_INT >= 33 &&
                checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[] {Manifest.permission.POST_NOTIFICATIONS}, NOTIFICATION_PERMISSION);
            return;
        }
        applyAlertSetting(enabled);
    }

    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        if (code == BLUETOOTH_PERMISSION && !setup) {
            restartPolling();
        }
        if (code == NOTIFICATION_PERMISSION) {
            applyAlertSetting(results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED);
            if (results.length == 0 || results[0] != PackageManager.PERMISSION_GRANTED) {
                showAlertFeedback("Увімкніть сповіщення PC Pulse в налаштуваннях Android.", palette.thermal);
            }
        }
    }

    private void applyAlertSetting(boolean enable) {
        Intent alerts = new Intent(this, ThermalAlertService.class);
        if (enable && !getSystemService(NotificationManager.class).areNotificationsEnabled()) {
            showAlertFeedback("Увімкніть сповіщення PC Pulse в налаштуваннях Android.", palette.thermal);
            return;
        }
        preferences.edit().putBoolean(ThermalAlertService.ENABLED, enable).apply();
        if (alertSwitch != null) {
            alertSwitch.setChecked(enable);
        }
        try {
            if (enable) {
                startForegroundService(alerts);
            } else if (!enable) {
                stopService(alerts);
            }
        } catch (IllegalStateException | SecurityException error) {
            preferences.edit().putBoolean(ThermalAlertService.ENABLED, false).apply();
            if (alertSwitch != null) {
                alertSwitch.setChecked(false);
            }
            showAlertFeedback("Android не запустив фоновий моніторинг.", palette.thermal);
            return;
        }
        showAlertFeedback(enable ? "Фоновий моніторинг увімкнено." : "Пороги збережено. Моніторинг вимкнено.", palette.accent);
    }

    private void showAlertFeedback(String text, int color) {
        if (alertFeedback != null) {
            alertFeedback.setText(text);
            alertFeedback.setTextColor(color);
            alertFeedback.setVisibility(View.VISIBLE);
        }
    }

    private void styleSwitch(Switch control) {
        int[][] states = {{android.R.attr.state_checked}, {}};
        control.setThumbTintList(new ColorStateList(states, new int[] {palette.accent, palette.muted}));
        control.setTrackTintList(new ColorStateList(states, new int[] {palette.primary, palette.border}));
    }

    private void openDashboard() {
        setup = false;
        render();
        restartPolling();
    }

    private void renderDashboard() {
        hasData = false;
        lastUpdate = null;
        LinearLayout summary = column();
        summary.setPadding(dp(20), dp(10), dp(20), dp(12));
        hostView = label(host == null ? pc.address() : host, 28, palette.text, true);
        hostView.setMaxLines(2);
        hostView.setEllipsize(TextUtils.TruncateAt.END);
        add(summary, hostView, 0);
        if (computers.list().size() > 1) {
            hostView.setContentDescription("Перемкнути комп’ютер");
            hostView.setOnClickListener(view -> chooseComputer());
        }
        statusView = label("Підключення…", 14, palette.muted, false);
        statusView.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        LinearLayout connectionStatus = row();
        connectionStatus.addView(statusView, weighted());
        reconnect = button("Повторити", false, this::restartPolling);
        connectionStatus.addView(reconnect, new LinearLayout.LayoutParams(WRAP, WRAP));
        reconnect.setVisibility(View.GONE);
        add(summary, connectionStatus, 4);
        root.addView(summary, new LinearLayout.LayoutParams(MATCH, WRAP));

        LinearLayout tabs = row();
        tabs.setPadding(dp(20), 0, dp(20), dp(10));
        addTabs(tabs, "Огляд", !processes, () -> selectTab(false), "Процеси", processes, () -> selectTab(true));
        root.addView(tabs, new LinearLayout.LayoutParams(MATCH, WRAP));
        if (processes) {
            renderProcessList();
        } else {
            renderOverview();
        }
    }

    private void selectTab(boolean requestedProcesses) {
        if (processes == requestedProcesses) {
            return;
        }
        View focused = getCurrentFocus();
        if (focused != null) {
            ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE))
                    .hideSoftInputFromWindow(focused.getWindowToken(), 0);
        }
        processes = requestedProcesses;
        render();
        restartPolling();
    }

    private void renderOverview() {
        ScrollView scroll = new ScrollView(this);
        scroll.setClipToPadding(false);
        root.addView(scroll, new LinearLayout.LayoutParams(MATCH, 0, 1));
        LinearLayout content = column();
        content.setPadding(dp(20), dp(4), dp(20), dp(24));
        scroll.addView(content, new ScrollView.LayoutParams(MATCH, WRAP));

        LinearLayout cards = row();
        cpu = new MetricCard("Процесор", "Завантаження CPU", palette.accent);
        memory = new MetricCard("Пам’ять", "Використано RAM", palette.memory);
        LinearLayout.LayoutParams left = new LinearLayout.LayoutParams(0, MATCH, 1);
        left.rightMargin = dp(8);
        cards.addView(cpu.container, left);
        cards.addView(memory.container, new LinearLayout.LayoutParams(0, MATCH, 1));
        add(content, cards, 0);
        temperature = new MetricCard("Температура CPU", "Очікування даних", palette.thermal);
        add(content, temperature.container, 10);
        gpuContainer = column();
        add(content, gpuContainer, 10);
        add(gpuContainer, label("Графіка", 18, palette.text, true), 8);
        add(gpuContainer, label("Очікування даних", 14, palette.muted, false), 6);

        coolingCard = card();
        add(content, coolingCard, 16);
        add(coolingCard, label("Охолодження", 18, palette.text, true), 0);
        coolingReading = label("", 14, palette.muted, false);
        add(coolingCard, coolingReading, 6);
        coolingButtons = row();
        add(coolingCard, coolingButtons, 10);
        coolingFeedback = label("", 13, palette.muted, false);
        coolingFeedback.setAccessibilityLiveRegion(View.ACCESSIBILITY_LIVE_REGION_POLITE);
        coolingFeedback.setVisibility(View.GONE);
        add(coolingCard, coolingFeedback, 7);
        coolingCard.setVisibility(View.GONE);
        displayedCoolingMode = null;

        add(content, label("Температура обладнання", 18, palette.text, true), 18);
        diskTemperatures = componentCard(content, "Накопичувачі");
        memoryTemperatures = componentCard(content, "Модулі RAM");
    }

    private TextView componentCard(LinearLayout content, String name) {
        LinearLayout component = card();
        add(component, label(name, 16, palette.text, true), 0);
        TextView values = label("Зчитування датчиків…", 14, palette.muted, false);
        add(component, values, 8);
        add(content, component, 8);
        return values;
    }

    private void updateOverview(JSONObject json) {
        String detected = json.optString("host", "");
        computers.useDetectedName(detected);
        String savedName = computers.selected().name;
        host = savedName.isEmpty() ? pc.address() : savedName;
        hostView.setText(host);
        double cpuPercent = number(json, "cpuPercent");
        cpu.update(percent(cpuPercent), Double.isNaN(cpuPercent) ? "Очікування другого виміру" : "Завантаження CPU", cpuPercent);

        JSONObject ram = json.optJSONObject("memory");
        long total = ram == null ? 0 : ram.optLong("totalBytes");
        long used = ram == null ? 0 : ram.optLong("usedBytes");
        double memoryPercent = total <= 0 ? Double.NaN : used * 100d / total;
        memory.update(percent(memoryPercent), total <= 0 ? "Дані недоступні" :
                String.format(UK, "%.1f / %.1f ГіБ", used / 1073741824d, total / 1073741824d), memoryPercent);

        boolean hardwareEnabled = json.optBoolean("sensorsEnabled");
        double cpuTemperature = number(json, "cpuTemperatureC");
        String cpuTemperatureDetail = "CPU Package або ядра";
        if ("gigabyte_control_center".equals(json.optString("cpuTemperatureSource"))) {
            cpuTemperatureDetail = "Датчик CPU · Control Center";
        }
        if (!hardwareEnabled) {
            cpuTemperatureDetail = "Сенсори вимкнено";
        } else if (Double.isNaN(cpuTemperature)) {
            switch (json.optString("cpuTemperatureStatus")) {
                case "driver_required":
                    cpuTemperatureDetail = "Потрібен драйвер PawnIO";
                    break;
                case "administrator_required":
                    cpuTemperatureDetail = "Запустіть агент від адміністратора";
                    break;
                default:
                    cpuTemperatureDetail = "Показник недоступний";
            }
        }
        temperature.update(degrees(cpuTemperature), cpuTemperatureDetail, Double.NaN);
        updateCooling(json.optJSONObject("cooling"));
        JSONObject components = json.optJSONObject("componentTemperatures");
        updateComponents(diskTemperatures, components, "disks", hardwareEnabled, json.has("componentTemperatures"));
        updateComponents(memoryTemperatures, components, "memory", hardwareEnabled, json.has("componentTemperatures"));

        JSONArray cards = json.optJSONArray("gpus");
        int count = cards == null ? 0 : cards.length();
        if (count == 0) {
            while (gpuContainer.getChildCount() > 2) {
                gpuContainer.removeViewAt(gpuContainer.getChildCount() - 1);
            }
            TextView placeholder = (TextView) gpuContainer.getChildAt(1);
            placeholder.setVisibility(View.VISIBLE);
            placeholder.setText(hardwareEnabled ? "Показники GPU недоступні" : "Показники GPU вимкнено");
            return;
        }
        gpuContainer.getChildAt(1).setVisibility(View.GONE);
        while (gpuContainer.getChildCount() > count + 2) {
            gpuContainer.removeViewAt(gpuContainer.getChildCount() - 1);
        }
        for (int i = 0; i < count; i++) {
            LinearLayout card;
            if (i + 2 >= gpuContainer.getChildCount()) {
                card = card();
                add(card, label("", 15, palette.text, true), 0);
                LinearLayout metrics = row();
                metrics.addView(metricColumn("Завантаження", palette.accent), weighted());
                metrics.addView(metricColumn("Температура", palette.thermal), weighted());
                add(card, metrics, 9);
                add(gpuContainer, card, 8);
            } else {
                card = (LinearLayout) gpuContainer.getChildAt(i + 2);
            }
            JSONObject gpu = cards.optJSONObject(i);
            if (gpu != null) {
                ((TextView) card.getChildAt(0)).setText(gpu.optString("name", "GPU"));
                LinearLayout metrics = (LinearLayout) card.getChildAt(1);
                setText((TextView) ((LinearLayout) metrics.getChildAt(0)).getChildAt(0), percent(number(gpu, "loadPercent")));
                setText((TextView) ((LinearLayout) metrics.getChildAt(1)).getChildAt(0), degrees(number(gpu, "temperatureC")));
            }
        }
    }

    private LinearLayout metricColumn(String name, int accent) {
        LinearLayout column = column();
        add(column, label("—", 28, accent, true), 0);
        add(column, label(name, 12, palette.muted, false), 4);
        return column;
    }

    private void updateComponents(TextView view, JSONObject data, String key, boolean enabled, boolean compatible) {
        if (data == null) {
            setText(view, !enabled ? "Сенсори вимкнено"
                    : compatible ? "Зчитування датчиків…" : "Поточний агент не передає ці датчики");
            return;
        }
        JSONArray entries = data.optJSONArray(key);
        if (entries == null || entries.length() == 0) {
            setText(view, "Драйвер не надав показників");
            return;
        }
        List<String> lines = new ArrayList<>(entries.length());
        for (int i = 0; i < entries.length(); i++) {
            JSONObject item = entries.optJSONObject(i);
            if (item != null) {
                lines.add(item.optString("name") + "   ·   " + degrees(number(item, "temperatureC")));
            }
        }
        setText(view, TextUtils.join("\n", lines));
    }

    private void updateCooling(JSONObject result) {
        coolingCard.setVisibility(result == null ? View.GONE : View.VISIBLE);
        if (result == null) {
            return;
        }
        String mode = result.optString("mode");
        String name;
        switch (mode) {
            case "automatic":
                name = "Автоматичний режим";
                break;
            case "maximum":
                name = "Максимальні оберти";
                break;
            case "custom":
                name = "Власний профіль Control Center";
                break;
            default:
                name = "Режим недоступний";
        }
        setText(coolingReading, name + "\nCPU " + rpm(result, "cpuFanRpm") + "  ·  GPU " + rpm(result, "gpuFanRpm"));
        boolean canControl = result.optBoolean("canControl");
        if (!mode.equals(displayedCoolingMode) || canControl != displayedCanControl) {
            displayedCoolingMode = mode;
            displayedCanControl = canControl;
            coolingButtons.removeAllViews();
            coolingButtons.setVisibility(canControl ? View.VISIBLE : View.GONE);
            if (canControl) {
                addTabs(coolingButtons, "Авто", "automatic".equals(mode), () -> changeCooling(false),
                        "Максимум", "maximum".equals(mode), () -> changeCooling(true));
            }
        }
        setCoolingButtonsEnabled(true);
    }

    private void changeCooling(boolean maximum) {
        String requested = maximum ? "maximum" : "automatic";
        if (requested.equals(displayedCoolingMode)) {
            return;
        }
        stopPolling();
        final int ticket = generation;
        final PcConnection connection = pc;
        connection.updateNetwork(this);
        showCoolingFeedback("Зміна режиму…", palette.muted);
        setCoolingButtonsEnabled(false);
        request = network.submit(() -> {
            try {
                JSONObject response = connection.setCoolingMode(maximum);
                handler.post(() -> {
                    if (generation != ticket) {
                        return;
                    }
                    updateCooling(response);
                    setCoolingButtonsEnabled(true);
                    showCoolingFeedback(maximum ? "Максимальні оберти увімкнено." : "Автоматичний режим увімкнено.", palette.accent);
                    restartPolling();
                });
            } catch (Exception error) {
                handler.post(() -> {
                    if (generation != ticket) {
                        return;
                    }
                    setCoolingButtonsEnabled(true);
                    showCoolingFeedback(error instanceof PcConnection.ConflictException
                            ? "Термозахист або Control Center утримує поточний режим."
                            : "Не вдалося зв’язатися з агентом.", palette.thermal);
                    restartPolling();
                });
            }
        });
    }

    private void setCoolingButtonsEnabled(boolean enabled) {
        for (int index = 0; index < coolingButtons.getChildCount(); index++) {
            coolingButtons.getChildAt(index).setEnabled(enabled);
        }
    }

    private void showCoolingFeedback(String message, int color) {
        coolingFeedback.setVisibility(View.VISIBLE);
        coolingFeedback.setTextColor(color);
        setText(coolingFeedback, message);
    }

    private static String rpm(JSONObject cooling, String key) {
        return cooling.isNull(key) ? "—" : cooling.optInt(key) + " об/хв";
    }

    private void renderProcessList() {
        LinearLayout content = column();
        content.setPadding(dp(20), dp(2), dp(20), dp(10));
        root.addView(content, new LinearLayout.LayoutParams(MATCH, 0, 1));

        EditText filter = input("Пошук за назвою або PID");
        filter.setContentDescription("Пошук за назвою або PID");
        filter.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        filter.setSingleLine(true);
        filter.setText(search);
        add(content, filter, 0);
        LinearLayout sort = row();
        add(content, sort, 8);
        showSortButtons(sort);
        processSummary = label("Очікування списку процесів", 13, palette.muted, false);
        add(content, processSummary, 8);

        ListView list = new ListView(this);
        processList = list;
        list.setDivider(null);
        list.setItemsCanFocus(false);
        LinearLayout.LayoutParams listParams = new LinearLayout.LayoutParams(MATCH, 0, 1);
        listParams.topMargin = dp(4);
        content.addView(list, listParams);
        processAdapter = new ProcessAdapter();
        list.setAdapter(processAdapter);
        list.setOnItemClickListener((parent, view, position, id) -> confirmProcessTermination(processAdapter.getItem(position)));
        allProcesses = Collections.emptyList();
        filter.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {
                search = s.toString();
                applyProcessFilter();
                list.setSelection(0);
            }
            @Override public void afterTextChanged(Editable s) {}
        });
    }

    private void confirmProcessTermination(ProcessInfo process) {
        PcConnection endpoint = pc;
        if (endpoint == null || process.started == 0) {
            return;
        }
        new android.app.AlertDialog.Builder(this).setTitle("Завершити процес?")
                .setMessage(process.name + " (PID " + process.pid + "). Незбережені дані можуть бути втрачені.")
                .setNegativeButton("Скасувати", null)
                .setPositiveButton("Завершити", (dialog, ignored) -> {
                    endpoint.updateNetwork(this);
                    network.execute(() -> {
                        String result;
                        try {
                            result = endpoint.terminateProcess(process.pid, process.started).optString("result");
                        } catch (Exception error) {
                            result = "unavailable";
                        }
                        final String outcome = result;
                        handler.post(() -> {
                            if (pc != endpoint || !resumed) {
                                return;
                            }
                            String message;
                            switch (outcome) {
                                case "ended": message = "Процес завершено."; restartPolling(); break;
                                case "changed": message = "Процес змінився. Виберіть рядок знову."; break;
                                case "protected": message = "Цей процес захищено."; break;
                                default: message = "Windows не підтвердила завершення процесу.";
                            }
                            android.widget.Toast.makeText(this, message, android.widget.Toast.LENGTH_SHORT).show();
                        });
                    });
                }).show();
    }

    private void showSortButtons(LinearLayout sort) {
        sort.removeAllViews();
        addTabs(sort, "За CPU", !sortByRam, () -> changeSort(sort, false),
                "За пам’яттю", sortByRam, () -> changeSort(sort, true));
    }

    private void changeSort(LinearLayout sort, boolean ram) {
        if (sortByRam != ram) {
            sortByRam = ram;
            showSortButtons(sort);
            applyProcessFilter();
            processList.setSelection(0);
        }
    }

    private void applyProcessFilter() {
        if (!hasData) {
            return;
        }
        String query = search.trim().toLowerCase(UK);
        List<ProcessInfo> visible = new ArrayList<>();
        for (ProcessInfo process : allProcesses) {
            if (query.isEmpty() || process.name.toLowerCase(UK).contains(query)
                    || Integer.toString(process.pid).contains(query)) {
                visible.add(process);
            }
        }
        Comparator<ProcessInfo> byRam = Comparator.comparingLong((ProcessInfo item) -> item.bytes).reversed();
        Comparator<ProcessInfo> byCpu = Comparator.comparingDouble((ProcessInfo item) ->
                Double.isNaN(item.cpu) ? -1 : item.cpu).reversed();
        visible.sort((sortByRam ? byRam : byCpu)
                .thenComparingInt(item -> item.pid));
        String count = query.isEmpty()
                ? "Процесів: " + visible.size()
                : "Знайдено: " + visible.size() + " із " + allProcesses.size();
        String sort = sortByRam ? "Пам’ять" : "CPU";
        String sampled = Double.isFinite(processWindow)
                ? String.format(UK, " · CPU за %.1f с", processWindow) : "";
        processSummary.setText(count + " · " + sort + sampled);
        processAdapter.submit(visible);
    }

    private void restartPolling() {
        stopPolling();
        failures = 0;
        if (resumed && pc != null && !setup) {
            handler.post(poll);
        }
    }

    private void stopPolling() {
        generation++;
        handler.removeCallbacks(poll);
        if (request != null) {
            request.cancel(true);
            request = null;
        }
    }

    private void requestSnapshot() {
        if (!resumed || setup || pc == null) {
            return;
        }
        final int ticket = generation;
        final boolean processTab = processes;
        final boolean readSensors = sensors;
        final PcConnection endpoint = pc;
        endpoint.updateNetwork(this);
        request = network.submit(() -> {
            try {
                JSONObject json = endpoint.fetch(processTab, readSensors);
                List<ProcessInfo> entries = processTab ? readProcesses(json) : null;
                String updatedAt = localTime(json.optString("sampledAt"));
                handler.post(() -> {
                    if (ticket != generation) {
                        return;
                    }
                    failures = 0;
                    hasData = true;
                    lastUpdate = updatedAt;
                    reconnect.setVisibility(View.GONE);
                    if (processTab) {
                        allProcesses = entries;
                        processWindow = number(json, "cpuWindowSeconds");
                        applyProcessFilter();
                    } else {
                        updateOverview(json);
                    }
                    String channel = endpoint.address();
                    String route = "Cloudflare".equals(channel) || "Bluetooth".equals(channel) ? " · " + channel : "";
                    setStatus("Оновлено о " + updatedAt + route, palette.accent);
                    handler.postDelayed(poll, processTab ? 5_000 : 2_000);
                });
            } catch (Exception error) {
                handler.post(() -> {
                    if (ticket != generation) {
                        return;
                    }
                    failures = Math.min(4, failures + 1);
                    long retryDelay = Math.min(15_000L, 2_000L << (failures - 1));
                    String message = "ПК недоступний. Перевірте мережу й агент.";
                    if (error instanceof PcConnection.RejectedException) {
                        message = "Ключ відхилено. Вставте актуальний код ПК.";
                        retryDelay = 30_000L;
                    } else if (error instanceof SSLException) {
                        message = "Не вдалося підтвердити сертифікат ПК. Перевірте код і час.";
                        retryDelay = 30_000L;
                    }
                    setStatus(message + (lastUpdate == null ? "" : " Останні дані о " + lastUpdate + "."), palette.thermal);
                    reconnect.setVisibility(View.VISIBLE);
                    handler.postDelayed(poll, retryDelay);
                });
            }
        });
    }

    private static List<ProcessInfo> readProcesses(JSONObject json) throws Exception {
        JSONArray items = json.getJSONArray("processes");
        List<ProcessInfo> result = new ArrayList<>(items.length());
        for (int i = 0; i < items.length(); i++) {
            JSONObject item = items.getJSONObject(i);
            result.add(new ProcessInfo(item.getInt("pid"), item.getString("name"),
                    item.getLong("workingSetBytes"), number(item, "cpuPercent"), item.optLong("started")));
        }
        return result;
    }

    private static String localTime(String timestamp) {
        try {
            return OffsetDateTime.parse(timestamp).atZoneSameInstant(ZoneId.systemDefault()).toLocalTime().format(CLOCK);
        } catch (DateTimeParseException invalid) {
            return LocalTime.now().format(CLOCK);
        }
    }

    private void setStatus(String value, int color) {
        statusView.setTextColor(color);
        setText(statusView, value);
    }

    private static double number(JSONObject json, String name) {
        return json.isNull(name) ? Double.NaN : json.optDouble(name);
    }

    private static String percent(double value) {
        return Double.isNaN(value) ? "—" : String.format(UK, "%.0f%%", value);
    }

    private static String degrees(double value) {
        return Double.isNaN(value) ? "—" : String.format(UK, "%.0f °C", value);
    }

    private LinearLayout column() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.VERTICAL);
        return layout;
    }

    private LinearLayout row() {
        LinearLayout layout = new LinearLayout(this);
        layout.setOrientation(LinearLayout.HORIZONTAL);
        layout.setGravity(Gravity.CENTER_VERTICAL);
        return layout;
    }

    private LinearLayout card() {
        LinearLayout layout = column();
        layout.setPadding(dp(14), dp(12), dp(14), dp(12));
        layout.setBackground(surface(palette.panel, palette.border, 14));
        return layout;
    }

    private LinearLayout.LayoutParams weighted() {
        return new LinearLayout.LayoutParams(0, WRAP, 1);
    }

    private void add(LinearLayout parent, View view, int top) {
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(MATCH, WRAP);
        params.topMargin = dp(top);
        parent.addView(view, params);
    }

    private void addTabs(LinearLayout row, String leftText, boolean leftActive, Runnable leftAction,
                         String rightText, boolean rightActive, Runnable rightAction) {
        LinearLayout.LayoutParams left = weighted();
        left.rightMargin = dp(8);
        row.addView(button(leftText, leftActive, leftAction), left);
        row.addView(button(rightText, rightActive, rightAction), weighted());
    }

    private TextView label(String content, int size, int color, boolean strong) {
        TextView text = new TextView(this);
        text.setText(content);
        text.setTextSize(size);
        text.setTextColor(color);
        text.setIncludeFontPadding(false);
        text.setLineSpacing(dp(2), 1f);
        if (strong) {
            text.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        }
        return text;
    }

    private TextView button(String caption, boolean primary, Runnable action) {
        TextView control = label(caption, 14, primary ? 0xffffffff : palette.text, true);
        control.setGravity(Gravity.CENTER);
        control.setMinHeight(dp(48));
        control.setPadding(dp(10), dp(7), dp(10), dp(7));
        control.setBackground(new RippleDrawable(ColorStateList.valueOf(0x3089abff),
                surface(primary ? palette.primary : palette.field, primary ? 0xff4b8acc : palette.border, 8), null));
        control.setFocusable(true);
        control.setOnClickListener(view -> action.run());
        control.setAccessibilityDelegate(new View.AccessibilityDelegate() {
            @Override public void onInitializeAccessibilityNodeInfo(View host,
                    android.view.accessibility.AccessibilityNodeInfo info) {
                super.onInitializeAccessibilityNodeInfo(host, info);
                info.setClassName(android.widget.Button.class.getName());
            }
        });
        return control;
    }

    private EditText input(String hint) {
        EditText input = new EditText(this);
        input.setHint(hint);
        input.setHintTextColor(palette.muted);
        input.setTextColor(palette.text);
        input.setTextSize(15);
        input.setMinHeight(dp(48));
        input.setPadding(dp(12), dp(9), dp(12), dp(9));
        input.setBackground(surface(palette.field, palette.border, 8));
        return input;
    }

    private GradientDrawable surface(int color, int stroke, int radius) {
        GradientDrawable background = new GradientDrawable();
        background.setColor(color);
        background.setCornerRadius(dp(radius));
        background.setStroke(dp(1), stroke);
        return background;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private static void setText(TextView view, String value) {
        if (!TextUtils.equals(view.getText(), value)) {
            view.setText(value);
        }
    }

    private final class MetricCard {
        final LinearLayout container;
        final TextView value;
        final TextView subtitle;
        final ProgressBar bar;

        MetricCard(String name, String detail, int accent) {
            container = card();
            GradientDrawable face = new GradientDrawable(GradientDrawable.Orientation.TL_BR, new int[] {
                    blend(palette.panel, accent, day ? 0.055 : 0.13), palette.panel
            });
            face.setCornerRadius(dp(16));
            face.setStroke(dp(1), blend(palette.border, accent, 0.22));
            container.setBackground(face);
            add(container, label(name, 14, palette.muted, true), 0);
            value = label("—", 39, accent, true);
            add(container, value, 8);
            subtitle = label(detail, 13, palette.muted, false);
            add(container, subtitle, 6);
            bar = new ProgressBar(MainActivity.this, null, android.R.attr.progressBarStyleHorizontal);
            bar.setMax(100);
            bar.setProgressTintList(ColorStateList.valueOf(accent));
            bar.setProgressBackgroundTintList(ColorStateList.valueOf(palette.border));
            LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(MATCH, dp(7));
            params.topMargin = dp(11);
            container.addView(bar, params);
            bar.setVisibility(View.GONE);
        }

        void update(String measurement, String detail, double progress) {
            setText(value, measurement);
            setText(subtitle, detail);
            bar.setVisibility(Double.isNaN(progress) ? View.GONE : View.VISIBLE);
            if (!Double.isNaN(progress)) {
                bar.setProgress((int) Math.round(progress));
            }
        }
    }

    private final class ProcessAdapter extends BaseAdapter {
        private List<ProcessInfo> entries = Collections.emptyList();

        void submit(List<ProcessInfo> values) {
            entries = values;
            notifyDataSetChanged();
        }

        @Override public int getCount() { return entries.size(); }
        @Override public ProcessInfo getItem(int index) { return entries.get(index); }
        @Override public long getItemId(int index) { return getItem(index).pid; }
        @Override public boolean hasStableIds() { return true; }
        @Override public boolean areAllItemsEnabled() { return false; }
        @Override public boolean isEnabled(int index) { return getItem(index).started > 0; }

        @Override public View getView(int index, View recycled, ViewGroup parent) {
            LinearLayout wrapper = recycled == null ? column() : (LinearLayout) recycled;
            if (recycled == null) {
                LinearLayout line = row();
                line.setPadding(dp(12), dp(9), dp(12), dp(9));
                line.setBackground(surface(palette.panel, palette.border, 12));
                LinearLayout description = column();
                TextView name = label("", 14, palette.text, true);
                name.setMaxLines(2);
                name.setEllipsize(TextUtils.TruncateAt.END);
                add(description, name, 0);
                add(description, label("", 12, palette.muted, false), 4);
                line.addView(description, weighted());
                TextView load = label("", 13, palette.accent, true);
                load.setGravity(Gravity.END);
                load.setPadding(dp(5), 0, dp(5), 0);
                line.addView(load, new LinearLayout.LayoutParams(dp(55), WRAP));
                TextView ram = label("", 13, palette.memory, false);
                ram.setGravity(Gravity.END);
                line.addView(ram, new LinearLayout.LayoutParams(dp(77), WRAP));
                add(wrapper, line, 5);
                wrapper.setTag(new ProcessViews(name, (TextView) description.getChildAt(1), load, ram));
            }
            ProcessViews views = (ProcessViews) wrapper.getTag();
            ProcessInfo item = getItem(index);
            views.cpu.setTextColor(sortByRam ? palette.muted : palette.accent);
            views.ram.setTextColor(sortByRam ? palette.memory : palette.muted);
            setText(views.name, item.name);
            setText(views.pid, "PID " + item.pid);
            setText(views.cpu, Double.isNaN(item.cpu) ? "—" : String.format(UK, "%.1f%%", item.cpu));
            setText(views.ram, item.bytes >= 1073741824L
                    ? String.format(UK, "%.1f ГіБ", item.bytes / 1073741824d)
                    : String.format(UK, "%.0f МіБ", item.bytes / 1048576d));
            return wrapper;
        }
    }

    private static int blend(int first, int second, double amount) {
        int red = (int) (((first >> 16) & 255) * (1 - amount) + ((second >> 16) & 255) * amount);
        int green = (int) (((first >> 8) & 255) * (1 - amount) + ((second >> 8) & 255) * amount);
        int blue = (int) ((first & 255) * (1 - amount) + (second & 255) * amount);
        return 0xff000000 | red << 16 | green << 8 | blue;
    }

    private static final class ProcessInfo {
        final int pid;
        final String name;
        final long bytes;
        final double cpu;
        final long started;

        ProcessInfo(int pid, String name, long bytes, double cpu, long started) {
            this.pid = pid;
            this.name = name;
            this.bytes = bytes;
            this.cpu = cpu;
            this.started = started;
        }
    }

    private static final class ProcessViews {
        final TextView name;
        final TextView pid;
        final TextView cpu;
        final TextView ram;

        ProcessViews(TextView name, TextView pid, TextView cpu, TextView ram) {
            this.name = name;
            this.pid = pid;
            this.cpu = cpu;
            this.ram = ram;
        }
    }
}
