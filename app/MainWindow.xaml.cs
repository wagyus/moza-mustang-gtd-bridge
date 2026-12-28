using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MozaBridge.Core;

namespace MozaBridge.App;

public partial class MainWindow : Window
{
    const int TestButtons = 120;      // vJoy buttons the wheel can produce (121-128 are unused)
    const int FlashMs = 300;          // keep short pulses visible on the Test page

    readonly BridgeEngine engine = new();
    readonly AppSettings settings = AppSettings.Load();
    readonly WheelSettings wheel;
    readonly ConcurrentQueue<string> logQueue = new();
    readonly DispatcherTimer uiTimer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    readonly DispatcherTimer slowTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Stopwatch clock = Stopwatch.StartNew();

    readonly Brush cellBrush, accentBrush, textBrush, darkTextBrush, mutedBrush, dangerBrush;

    bool ready;                       // controls are loaded; change events may save settings
    BridgeOptions? runningOptions;
    (BridgeState State, string Detail, bool Running)? shownState;
    bool hubBusy, slowBusy, wheelValuesLoaded;
    IReadOnlyList<HubGamepad> hubs = [];
    List<ConflictingApps.App> conflicts = [];

    // Test Inputs page
    readonly Border[] cells = new Border[TestButtons + 1];
    readonly bool[] cellLit = new bool[TestButtons + 1];
    readonly long[] flashUntil = new long[TestButtons + 1];
    readonly int[] seenCounts = new int[TestButtons + 1];
    readonly int[] testCounts = new int[TestButtons + 1];
    readonly List<int> recent = [];
    VjoyOutput? testOutput;
    int totalPresses, lastButton;

    public MainWindow()
    {
        InitializeComponent();
        cellBrush = (Brush)FindResource("CellBrush");
        accentBrush = (Brush)FindResource("AccentBrush");
        textBrush = (Brush)FindResource("TextBrush");
        mutedBrush = (Brush)FindResource("MutedBrush");
        dangerBrush = (Brush)FindResource("DangerBrush");
        darkTextBrush = new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x10));
        wheel = new WheelSettings(engine, () => settings.PortOrNull);

        var ver = Assembly.GetExecutingAssembly().GetName().Version;
        VersionText.Text = $"Version {ver?.ToString(3)} · unofficial";

        BuildButtonGrid();
        InitLeds();
        InitRpm();
        LoadSettingsIntoControls();

        engine.Log += line => logQueue.Enqueue(line);
        uiTimer.Tick += (_, _) => UiTick();
        slowTimer.Tick += async (_, _) => await SlowTick();
        Loaded += async (_, _) =>
        {
            Log($"MOZA Mustang GTD Bridge {ver?.ToString(3)}. Close Pit House before starting the bridge.");
            uiTimer.Start();
            slowTimer.Start();
            await SlowTick();
            if (settings.AutoStart) StartBridge();
        };
        ready = true;
    }

    // ================= Bridge =================

    BridgeOptions BuildOptions() => new()
    {
        Port = settings.PortOrNull,
        VjoyId = (uint)Math.Clamp(settings.VjoyId, 1, 16),
        HoldRotaries = settings.HoldRotaries,
        RotarySteps = settings.RotarySteps,
        PulseMs = Math.Clamp(settings.PulseMs, 20, 500),
    };

    void StartBridge()
    {
        runningOptions = BuildOptions();
        engine.Start(runningOptions);
        UpdateRestartBanner();
    }

    async Task StopBridgeAsync()
    {
        StartStopButton.IsEnabled = TestStartButton.IsEnabled = false;
        await Task.Run(engine.Stop);
        StartStopButton.IsEnabled = TestStartButton.IsEnabled = true;
        UpdateRestartBanner();
    }

    async void StartStop_Click(object sender, RoutedEventArgs e)
    {
        if (engine.IsRunning) await StopBridgeAsync();
        else StartBridge();
    }

    async void RestartBridge_Click(object sender, RoutedEventArgs e)
    {
        await StopBridgeAsync();
        StartBridge();
    }

    void UiTick()
    {
        // Log
        if (!logQueue.IsEmpty)
        {
            var sb = new System.Text.StringBuilder();
            while (logQueue.TryDequeue(out var line)) sb.AppendLine(line);
            LogBox.AppendText(sb.ToString());
            if (LogBox.Text.Length > 400_000) LogBox.Text = LogBox.Text[^200_000..];
            LogBox.ScrollToEnd();
        }

        // Bridge state
        var st = (engine.State, engine.StateDetail, engine.IsRunning);
        if (shownState != st)
        {
            shownState = st;
            ShowBridgeState(st.State, st.StateDetail, st.IsRunning);
        }
        PollRateText.Text = engine.State == BridgeState.Ready && engine.PollRate > 0 ? $"{engine.PollRate:0} polls/s" : "";

        UpdateTestPage();
    }

    void ShowBridgeState(BridgeState state, string detail, bool running)
    {
        (string title, IconLevel level) = state switch
        {
            BridgeState.Starting => ("Starting...", IconLevel.Pending),
            BridgeState.WaitingForHub => ("Waiting for hub", IconLevel.Pending),
            BridgeState.PortBusy => ("Hub port busy", IconLevel.Pending),
            BridgeState.WaitingForWheel => ("Waiting for wheel", IconLevel.Pending),
            BridgeState.Ready => ("Ready", IconLevel.Lit),
            BridgeState.Faulted => ("Can't start", IconLevel.Dim),
            _ => ("Stopped", IconLevel.Dim),
        };
        WheelIcon.Level = SidebarWheel.Level = TestWheelIcon.Level = level;
        BridgeTitle.Text = title;
        BridgeTitle.Foreground = state == BridgeState.Faulted ? dangerBrush : textBrush;
        BridgeDetail.Text = state == BridgeState.Stopped && string.IsNullOrEmpty(detail)
            ? "Start the bridge to send the wheel's controls to vJoy." : detail;

        StartStopButton.Content = running ? "Stop bridge" : "Start bridge";
        StartStopButton.Style = (Style)FindResource(running ? "SubtleButton" : "AccentButton");
        TestStartButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        TestHint.Text = state switch
        {
            BridgeState.Ready => "Live. Press any control on the wheel; this shows exactly what vJoy receives.",
            _ when running => $"{title}: {detail}",
            BridgeState.Faulted => $"The bridge couldn't start: {detail}",
            _ => "The bridge isn't running. Start it to test the wheel's inputs.",
        };
        UpdateRestartBanner();
    }

    // ================= Hub gamepads and conflicting programs =================

    async Task SlowTick()
    {
        if (slowBusy) return;
        slowBusy = true;
        try
        {
            var h = await Task.Run(HubGamepads.Query);
            var c = await Task.Run(ConflictingApps.Find);
            hubs = h; conflicts = c;
            ShowHubs();
            ShowConflicts();
        }
        catch (Exception ex) { Log("Status check failed: " + ex.Message); }
        finally { slowBusy = false; }
    }

    void ShowHubs()
    {
        static (IconLevel, string) Describe(HubGamepad? g) => g?.State switch
        {
            GamepadState.Active => (IconLevel.Lit, "Visible to games"),
            GamepadState.Disabled => (IconLevel.Dim, "Disabled"),
            GamepadState.RestartRequired => (IconLevel.Pending, "Restart Windows to finish"),
            GamepadState.Inactive => (IconLevel.Dim, "Not active"),
            _ => (IconLevel.Dim, "Hub not connected"),
        };
        var g1 = hubs.FirstOrDefault(h => h.Number == 1);
        var g2 = hubs.FirstOrDefault(h => h.Number == 2);
        (Hub1Icon.Level, Hub1State.Text) = Describe(g1);
        (Hub2Icon.Level, Hub2State.Text) = Describe(g2);

        bool anyActive = hubs.Any(h => h.State == GamepadState.Active);
        bool anyPending = hubs.Any(h => h.State == GamepadState.RestartRequired);
        bool allMissing = hubs.All(h => h.State == GamepadState.NotPresent);
        HubHint.Text = allMissing ? "The Universal Hub isn't connected."
            : anyActive ? "Windows lists these as game controllers, so games can pick them up as extra devices. They carry none of the wheel's inputs."
            : anyPending ? "A change is waiting for a Windows restart."
            : "Hidden from games. The hub's serial port, which the bridge uses, stays on.";
        DisableHubsButton.IsEnabled = !hubBusy && anyActive;
        EnableHubsButton.IsEnabled = !hubBusy && hubs.Any(h => h.DisabledInstanceIds.Count > 0);
    }

    async void DisableHubs_Click(object sender, RoutedEventArgs e) => await ChangeHubs(enable: false);
    async void EnableHubs_Click(object sender, RoutedEventArgs e) => await ChangeHubs(enable: true);

    async Task ChangeHubs(bool enable)
    {
        hubBusy = true;
        ShowHubs();
        Log(enable ? "Re-enabling the hub gamepads (Windows will ask for permission)..." : "Disabling the hub gamepads (Windows will ask for permission)...");
        try
        {
            var current = await Task.Run(HubGamepads.Query);
            string output = await Task.Run(() => enable ? HubGamepads.Enable(current) : HubGamepads.Disable(current));
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) Log("  " + line);
        }
        catch (Exception ex) { Log("Failed: " + ex.Message); }
        finally { hubBusy = false; }
        await SlowTick();
    }

    void ShowConflicts()
    {
        if (conflicts.Count == 0) { ConflictBanner.Visibility = Visibility.Collapsed; return; }
        var names = conflicts.Select(c => c.FriendlyName).Distinct().ToList();
        ConflictText.Text = names.Count == 1
            ? $"{names[0]} is running. It holds the hub's serial port or the vJoy device, so the bridge can't connect."
            : $"{string.Join(", ", names)} are running. They hold the hub's serial port or the vJoy device, so the bridge can't connect.";
        ConflictBanner.Visibility = Visibility.Visible;
    }

    async void CloseConflicts_Click(object sender, RoutedEventArgs e)
    {
        CloseConflictsButton.IsEnabled = false;
        try
        {
            var list = conflicts.ToList();
            string result = await Task.Run(() => ConflictingApps.Close(list));
            foreach (var line in result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) Log(line);
        }
        catch (Exception ex) { Log("Couldn't close programs: " + ex.Message); }
        finally { CloseConflictsButton.IsEnabled = true; }
        await SlowTick();
    }

    // ================= Log =================

    void Log(string msg) => logQueue.Enqueue($"[{DateTime.Now:HH:mm:ss}] {msg}");

    void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(LogBox.Text); } catch { /* clipboard busy */ }
    }

    void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    // ================= Test Inputs =================

    void BuildButtonGrid()
    {
        for (int b = 1; b <= TestButtons; b++)
        {
            var cell = new Border
            {
                Height = 30, Margin = new Thickness(2), CornerRadius = new CornerRadius(5),
                Background = cellBrush, ToolTip = $"vJoy {b}: {WheelMapper.Describe(b)}",
                Child = new TextBlock { Text = b.ToString(), FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = mutedBrush },
            };
            cells[b] = cell;
            ButtonGrid.Children.Add(cell);
        }
    }

    void UpdateTestPage()
    {
        long now = clock.ElapsedMilliseconds;
        var o = engine.IsRunning ? engine.Output : null;
        if (!ReferenceEquals(o, testOutput))
        {
            testOutput = o;
            for (int b = 1; b <= TestButtons; b++) seenCounts[b] = o?.PressCount(b) ?? 0;
        }

        for (int b = 1; b <= TestButtons; b++)
        {
            bool down = false;
            if (o != null)
            {
                int c = o.PressCount(b);
                if (c > seenCounts[b])
                {
                    int d = c - seenCounts[b];
                    seenCounts[b] = c; testCounts[b] += d; totalPresses += d;
                    flashUntil[b] = now + FlashMs; lastButton = b;
                    recent.Remove(b); recent.Insert(0, b);
                    if (recent.Count > 8) recent.RemoveAt(recent.Count - 1);
                    ShowLastButton();
                }
                down = o.IsDown(b);
            }
            bool lit = down || now < flashUntil[b];
            if (lit != cellLit[b])
            {
                cellLit[b] = lit;
                cells[b].Background = lit ? accentBrush : cellBrush;
                ((TextBlock)cells[b].Child).Foreground = lit ? darkTextBrush : mutedBrush;
            }
        }

        bool lastLit = lastButton > 0 && cellLit[lastButton];
        LastButtonBadge.Background = lastLit ? accentBrush : cellBrush;
        LastButtonNumber.Foreground = lastLit ? darkTextBrush : textBrush;

        // Shift paddles (vJoy 49 / 50)
        Paddle49Box.Background = cellLit[49] ? accentBrush : cellBrush;
        Paddle50Box.Background = cellLit[50] ? accentBrush : cellBrush;
        Paddle49Count.Text = Presses(testCounts[49]);
        Paddle50Count.Text = Presses(testCounts[50]);
        Paddle49Count.Foreground = cellLit[49] ? darkTextBrush : mutedBrush;
        Paddle50Count.Foreground = cellLit[50] ? darkTextBrush : mutedBrush;

        // Clutch
        int l = o?.ClutchLeft ?? 0, r = o?.ClutchRight ?? 0, z = Math.Max(l, r);
        ClutchLeftFill.Height = 170.0 * l / 255;
        ClutchRightFill.Height = 170.0 * r / 255;
        ClutchZFill.Width = Math.Max(0, ClutchZTrack.ActualWidth * z / 255);
        ClutchLeftText.Text = $"{l * 100 / 255}%";
        ClutchRightText.Text = $"{r * 100 / 255}%";
        ClutchZText.Text = $"{z * 100 / 255}%";
        SplitHint.Visibility = o != null && engine.State == BridgeState.Ready && !o.SplitMode ? Visibility.Visible : Visibility.Collapsed;
    }

    static string Presses(int n) => n == 1 ? "1 press" : $"{n} presses";

    void ShowLastButton()
    {
        LastButtonNumber.Text = lastButton.ToString();
        LastButtonNumber.FontSize = lastButton >= 100 ? 32 : 38;
        LastButtonName.Text = WheelMapper.Describe(lastButton);
        TotalPressesText.Text = $"{Presses(totalPresses)} detected";
        RecentText.Text = "Recent: " + string.Join("  ·  ", recent.Select(b => $"{b} {WheelMapper.Describe(b)}"));
    }

    void ResetTest_Click(object sender, RoutedEventArgs e)
    {
        Array.Clear(testCounts); recent.Clear(); totalPresses = 0; lastButton = 0;
        LastButtonNumber.Text = "-"; LastButtonNumber.FontSize = 38;
        LastButtonName.Text = "Press any control on the wheel";
        TotalPressesText.Text = "0 presses detected";
        RecentText.Text = "";
    }

    // ================= Settings =================

    void LoadSettingsIntoControls()
    {
        FillPorts();
        for (int i = 1; i <= 16; i++) VjoyCombo.Items.Add($"Device {i}");
        VjoyCombo.SelectedIndex = Math.Clamp(settings.VjoyId, 1, 16) - 1;
        HoldRotariesCheck.IsChecked = settings.HoldRotaries;
        RotaryStepsCheck.IsChecked = settings.RotarySteps;
        PulseSlider.Value = Math.Clamp(settings.PulseMs, 40, 250);
        PulseText.Text = $"{PulseSlider.Value:0} ms";
        AutoStartCheck.IsChecked = settings.AutoStart;
        ApplyWheelButton.IsEnabled = false;
        RpmText.Text = ButtonLedText.Text = "-";
    }

    void FillPorts()
    {
        PortCombo.Items.Clear();
        PortCombo.Items.Add("Auto-detect");
        foreach (var p in HubPort.ListPorts()) PortCombo.Items.Add(p);
        if (settings.PortOrNull is string saved && !PortCombo.Items.Contains(saved)) PortCombo.Items.Add(saved);
        PortCombo.SelectedItem = settings.PortOrNull ?? "Auto-detect";
    }

    void RefreshPorts_Click(object sender, RoutedEventArgs e)
    {
        bool was = ready; ready = false;
        FillPorts();
        ready = was;
    }

    void Setting_Changed(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        settings.Port = PortCombo.SelectedItem as string is { } p && p != "Auto-detect" ? p : "Auto";
        settings.VjoyId = VjoyCombo.SelectedIndex + 1;
        settings.HoldRotaries = HoldRotariesCheck.IsChecked == true;
        settings.RotarySteps = RotaryStepsCheck.IsChecked == true;
        settings.PulseMs = (int)PulseSlider.Value;
        settings.AutoStart = AutoStartCheck.IsChecked == true;
        settings.Save();
        UpdateRestartBanner();
    }

    void PulseSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (PulseText != null) PulseText.Text = $"{e.NewValue:0} ms";
        Setting_Changed(sender, e);
    }

    void LedSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RpmText == null || ButtonLedText == null || !wheelValuesLoaded) return;
        RpmText.Text = $"{RpmSlider.Value:0}";
        ButtonLedText.Text = $"{ButtonLedSlider.Value:0}";
    }

    void UpdateRestartBanner()
    {
        if (RestartBanner == null) return;
        RestartBanner.Visibility = engine.IsRunning && runningOptions != null && runningOptions != BuildOptions()
            ? Visibility.Visible : Visibility.Collapsed;
    }

    async void ReadWheel_Click(object sender, RoutedEventArgs e)
    {
        ReadWheelButton.IsEnabled = ApplyWheelButton.IsEnabled = false;
        WheelSettingsStatus.Text = "Reading from the wheel...";
        try
        {
            var mode = await wheel.ReadPaddleModeAsync();
            var rpm = await wheel.ReadBrightnessAsync(WheelSettings.LedGroup.Rpm);
            var btn = await wheel.ReadBrightnessAsync(WheelSettings.LedGroup.Buttons);
            if (mode == null && rpm == null && btn == null)
            {
                WheelSettingsStatus.Text = "No answer from the wheel. Is it connected to the hub?";
                return;
            }
            PaddleModeCombo.SelectedIndex = mode is { } m ? (int)m - 1 : -1;
            wheelValuesLoaded = true;
            RpmSlider.Value = rpm ?? 0;
            ButtonLedSlider.Value = btn ?? 0;
            RpmText.Text = rpm?.ToString() ?? "?";
            ButtonLedText.Text = btn?.ToString() ?? "?";
            WheelSettingsStatus.Text = $"Read from the wheel: paddle mode {mode?.ToString() ?? "?"}, RPM LEDs {rpm?.ToString() ?? "?"}, button LEDs {btn?.ToString() ?? "?"}.";
            Log(WheelSettingsStatus.Text);
            ApplyWheelButton.IsEnabled = true;
        }
        catch (Exception ex) { WheelSettingsStatus.Text = ex.Message; }
        finally { ReadWheelButton.IsEnabled = true; }
    }

    async void ApplyWheel_Click(object sender, RoutedEventArgs e)
    {
        if (!wheelValuesLoaded) return;
        ReadWheelButton.IsEnabled = ApplyWheelButton.IsEnabled = false;
        WheelSettingsStatus.Text = "Saving to the wheel...";
        try
        {
            var failed = new List<string>();
            if (PaddleModeCombo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out int mode))
                if (!await wheel.WritePaddleModeAsync((WheelSettings.PaddleMode)mode)) failed.Add("paddle mode");
            if (!await wheel.WriteBrightnessAsync(WheelSettings.LedGroup.Rpm, (int)RpmSlider.Value)) failed.Add("RPM LEDs");
            if (!await wheel.WriteBrightnessAsync(WheelSettings.LedGroup.Buttons, (int)ButtonLedSlider.Value)) failed.Add("button LEDs");
            WheelSettingsStatus.Text = failed.Count == 0
                ? $"Saved to the wheel: paddle mode {(PaddleModeCombo.SelectedItem as ComboBoxItem)?.Content}, RPM LEDs {RpmSlider.Value:0}, button LEDs {ButtonLedSlider.Value:0}."
                : "The wheel didn't confirm: " + string.Join(", ", failed) + ". Read the values again to check.";
            Log(WheelSettingsStatus.Text);
        }
        catch (Exception ex) { WheelSettingsStatus.Text = ex.Message; }
        finally { ReadWheelButton.IsEnabled = ApplyWheelButton.IsEnabled = true; }
    }

    // ================= Navigation and shutdown =================

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (BridgePage == null || TestPage == null || SettingsPage == null || RpmPage == null) return;
        BridgePage.Visibility = sender == NavBridge ? Visibility.Visible : Visibility.Collapsed;
        TestPage.Visibility = sender == NavTest ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = sender == NavSettings ? Visibility.Visible : Visibility.Collapsed;
        RpmPage.Visibility = sender == NavRpm ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavRpm) RefreshPluginStatus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        uiTimer.Stop();
        slowTimer.Stop();
        StopRpm();
        engine.Dispose();   // stops the bridge and releases vJoy
        base.OnClosing(e);
    }
}
