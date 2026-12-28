using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using MozaBridge.Core;

namespace MozaBridge.App;

// The "RPM LEDs" page: SimHub telemetry driving the wheel's 10 RPM LEDs.
public partial class MainWindow
{
    TelemetryServer? telemetry;
    readonly DispatcherTimer rpmTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    readonly Ellipse[] rpmDots = new Ellipse[RpmLedSettings.Count];
    readonly Ellipse[] rpmRings = new Ellipse[RpmLedSettings.Count];
    readonly bool[] rpmSelected = new bool[RpmLedSettings.Count];
    byte[]? pluginDll;
    Version? pluginDllVersion;
    int shownMask = -1;
    RpmScheme? rpmScheme;             // null when the user has picked their own colors

    RpmLeds Rpm => engine.RpmLeds;

    void InitRpm()
    {
        // Settings -> driver
        var o = Rpm.Settings;
        o.Enabled = settings.RpmEnabled;
        o.StartPercent = Math.Clamp(settings.RpmStartPercent, 0, 95);
        o.FlashAtRedline = settings.RpmFlashAtRedline;
        o.PitLimiterPattern = settings.RpmPitLimiter;
        o.Fill = Enum.TryParse<RpmFill>(settings.RpmFill, out var fill) ? fill : RpmFill.LeftToRight;
        o.Area = Enum.TryParse<RpmArea>(settings.RpmArea, out var area) ? area : RpmArea.All;
        rpmScheme = Enum.TryParse<RpmScheme>(settings.RpmScheme, out var sch) ? sch : null;   // null = custom colors
        if (rpmScheme is { } scheme) o.Palette = o.SchemePalette(scheme);
        else if (settings.RpmPalette is { Count: RpmLedSettings.Count } saved)
            o.Palette = saved.Select(h => Rgb.TryParse(h, out var c) ? c : WheelSettings.FactoryButtonColor).ToArray();

        bool was = ready; ready = false;
        RpmFillCombo.SelectedItem = RpmFillCombo.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == o.Fill.ToString());
        RpmAreaCombo.SelectedItem = RpmAreaCombo.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == o.Area.ToString());
        (rpmScheme switch { RpmScheme.GreenYellowRed => RpmSchemeGyr, RpmScheme.GreenRedBlue => RpmSchemeGrb, _ => RpmSchemeCustom }).IsChecked = true;
        RpmEnabledCheck.IsChecked = o.Enabled;
        RpmStartSlider.Value = o.StartPercent;
        RpmStartText.Text = $"{o.StartPercent:0}%";
        RpmFlashCheck.IsChecked = o.FlashAtRedline;
        RpmLimiterCheck.IsChecked = o.PitLimiterPattern;
        ready = was;

        for (int i = 0; i < RpmLedSettings.Count; i++)
        {
            int idx = i;
            var ring = new Ellipse { Width = 34, Height = 34, StrokeThickness = 3, Stroke = Brushes.Transparent };
            var dot = new Ellipse { Width = 22, Height = 22, IsHitTestVisible = false };
            // The wheel has three LEDs on the left, ten across the top and three on the right.
            double gap = i is 3 or 13 ? 22 : 2;
            var cell = new Grid { Width = 34, Height = 34, Margin = new Thickness(gap, 0, 2, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = $"RPM LED {i + 1}" };
            cell.Children.Add(ring); cell.Children.Add(dot);
            cell.MouseLeftButtonUp += (_, _) => { rpmSelected[idx] = !rpmSelected[idx]; shownMask = -1; };
            RpmPreview.Children.Add(cell);
            rpmDots[i] = dot; rpmRings[i] = ring;
        }

        foreach (var (name, color) in LedPresetColors)
        {
            var c = color;
            var p = new Border
            {
                Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(ToColor(c)), BorderBrush = (Brush)FindResource("CardBorderBrush"), BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, ToolTip = $"{name}  {c.Hex}",
            };
            p.MouseLeftButtonUp += (_, _) => SetRpmColor(c);
            RpmPresets.Children.Add(p);
        }

        try
        {
            using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(SimHubPlugin.DllName);
            if (s != null)
            {
                using var ms = new MemoryStream(); s.CopyTo(ms); pluginDll = ms.ToArray();
                string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "moza-plugin-version.dll");
                File.WriteAllBytes(tmp, pluginDll);
                var v = FileVersionInfo.GetVersionInfo(tmp);
                pluginDllVersion = new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
                try { File.Delete(tmp); } catch { }
            }
        }
        catch { pluginDll = null; }

        try { telemetry = new TelemetryServer(Rpm); }
        catch (SocketException) { Log($"Telemetry: UDP port {TelemetryServer.DefaultPort} is in use (is another copy of the app running?). RPM LEDs won't get game data."); }

        RefreshPluginStatus();
        rpmTimer.Tick += (_, _) => RpmTick();
        rpmTimer.Start();
    }

    void SaveRpmSettings()
    {
        var o = Rpm.Settings;
        settings.RpmEnabled = o.Enabled;
        settings.RpmStartPercent = o.StartPercent;
        settings.RpmFlashAtRedline = o.FlashAtRedline;
        settings.RpmPitLimiter = o.PitLimiterPattern;
        settings.RpmPalette = o.Palette.Select(c => c.Hex).ToList();
        settings.RpmFill = o.Fill.ToString();
        settings.RpmArea = o.Area.ToString();
        settings.RpmScheme = rpmScheme?.ToString() ?? "Custom";
        settings.Save();
    }

    void SetPalette(Rgb[] pal)
    {
        Rpm.Settings.Palette = pal;
        Rpm.PaletteChanged();
        shownMask = -1;
        SaveRpmSettings();
    }

    void SetRpmColor(Rgb c)
    {
        if (!rpmSelected.Any(s => s)) { SimHubDetail.Text = "Click one or more LEDs in the live view first, then pick a color."; return; }
        var pal = (Rgb[])Rpm.Settings.Palette.Clone();
        for (int i = 0; i < pal.Length; i++) if (rpmSelected[i]) pal[i] = c;
        rpmScheme = null;
        bool was = ready; ready = false; RpmSchemeCustom.IsChecked = true; ready = was;
        SetPalette(pal);
    }

    void RpmScheme_Checked(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        rpmScheme = sender == RpmSchemeGyr ? RpmScheme.GreenYellowRed : sender == RpmSchemeGrb ? RpmScheme.GreenRedBlue : null;
        if (rpmScheme is { } s) { Array.Fill(rpmSelected, false); SetPalette(Rpm.Settings.SchemePalette(s)); }
        else SaveRpmSettings();
    }

    void RpmLayout_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        var o = Rpm.Settings;
        if (RpmFillCombo.SelectedItem is ComboBoxItem { Tag: string f }) o.Fill = Enum.Parse<RpmFill>(f);
        if (RpmAreaCombo.SelectedItem is ComboBoxItem { Tag: string a }) o.Area = Enum.Parse<RpmArea>(a);
        // A scheme follows the fill pattern, so recolor; custom colors stay as they are.
        if (rpmScheme is { } s) SetPalette(o.SchemePalette(s));
        else { shownMask = -1; SaveRpmSettings(); }
    }

    void RpmSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var o = Rpm.Settings;
        o.Enabled = RpmEnabledCheck.IsChecked == true;
        o.FlashAtRedline = RpmFlashCheck.IsChecked == true;
        o.PitLimiterPattern = RpmLimiterCheck.IsChecked == true;
        SaveRpmSettings();
    }

    void RpmStart_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RpmStartText == null) return;
        RpmStartText.Text = $"{e.NewValue:0}%";
        if (!ready) return;
        Rpm.Settings.StartPercent = e.NewValue;
        SaveRpmSettings();
    }

    void RpmTest_Changed(object sender, RoutedEventArgs e) =>
        Rpm.SetTest(RpmTestCheck.IsChecked == true ? RpmTestSlider.Value : null);

    void RpmTestSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (RpmTestText == null) return;
        RpmTestText.Text = $"{e.NewValue:0}%";
        if (RpmTestCheck.IsChecked == true) Rpm.SetTest(e.NewValue);
    }

    void RpmTick()
    {
        if (RpmPage.Visibility != Visibility.Visible) return;

        // SimHub status
        var latest = Rpm.Latest;
        bool fresh = latest is { AgeMs: < 1500 };
        string bridgeNote = engine.State != BridgeState.Ready ? " Start the bridge on the Bridge page to light the LEDs."
            : engine.ThroughAzom ? " Sharing the hub with AZOM: if AZOM also drives the RPM LEDs, switch one of them off." : "";
        if (RpmTestCheck.IsChecked == true)
        {
            SimHubIcon.Level = IconLevel.Pending;
            SimHubStatus.Text = "Test mode";
            SimHubDetail.Text = "The slider is driving the LEDs; game data is ignored until you untick it." + bridgeNote;
        }
        else if (fresh && latest!.Value.Sample.GameRunning)
        {
            var s = latest.Value.Sample;
            SimHubIcon.Level = Rpm.Settings.Enabled ? IconLevel.Lit : IconLevel.Pending;
            SimHubStatus.Text = $"Receiving from {(string.IsNullOrEmpty(s.Game) ? "SimHub" : s.Game)}";
            SimHubDetail.Text = (Rpm.Settings.Enabled ? "" : "Telemetry is switched off, so the LEDs keep their idle effect. ") + bridgeNote.Trim();
        }
        else if (fresh)
        {
            SimHubIcon.Level = IconLevel.Pending;
            SimHubStatus.Text = "SimHub connected, no car on track";
            SimHubDetail.Text = (string.IsNullOrEmpty(latest!.Value.Sample.Game) ? "" : $"Game: {latest.Value.Sample.Game}. ") + "The LEDs light once you're driving." + bridgeNote;
        }
        else
        {
            SimHubIcon.Level = IconLevel.Dim;
            SimHubStatus.Text = "Waiting for SimHub";
            SimHubDetail.Text = "Start SimHub with the MOZA Mustang GTD Bridge telemetry plugin enabled." + bridgeNote;
        }

        RpmReadout.Text = fresh && latest!.Value.Sample.GameRunning
            ? $"{latest.Value.Sample.Rpm,6:0} rpm   {latest.Value.Sample.RpmPercent,3:0}%" + (latest.Value.Sample.RedlineReached ? "   SHIFT" : "") + (latest.Value.Sample.PitLimiter ? "   LIMITER" : "")
            : "";

        // LED preview
        int mask = Rpm.Active ? Rpm.CurrentMask : 0;
        if (mask == shownMask) return;
        shownMask = mask;
        var pal = Rpm.Settings.Palette;
        var (step, _) = Rpm.Settings.FillSteps();
        for (int i = 0; i < RpmLedSettings.Count; i++)
        {
            var col = ToColor(pal[i]);
            bool on = (mask & (1 << i)) != 0;
            rpmDots[i].Fill = new SolidColorBrush(on ? col : step[i] < 0 ? Color.FromRgb(0x1A, 0x1F, 0x26) : Color.FromArgb(0x38, col.R, col.G, col.B));
            rpmDots[i].Effect = on ? new DropShadowEffect { Color = col, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.95 } : null;
            rpmRings[i].Stroke = rpmSelected[i] ? accentBrush : Brushes.Transparent;
        }
    }

    void RefreshPluginStatus()
    {
        string? sh = SimHubPlugin.FindSimHub();
        if (sh == null)
        {
            PluginStatus.Text = "SimHub isn't installed on this PC.";
            InstallPluginButton.IsEnabled = false;
            return;
        }
        var installed = SimHubPlugin.InstalledVersion(sh);
        if (pluginDll == null)
        {
            PluginStatus.Text = installed is { } iv ? $"Plugin {iv.ToString(3)} is installed in SimHub." : "This build doesn't include the SimHub plugin.";
            InstallPluginButton.IsEnabled = false;
            return;
        }
        InstallPluginButton.IsEnabled = true;
        if (installed == null)
        {
            PluginStatus.Text = $"The plugin isn't installed in SimHub yet ({sh.TrimEnd('\\')}).";
            InstallPluginButton.Content = "Install SimHub plugin";
        }
        else if (pluginDllVersion != null && installed < pluginDllVersion)
        {
            PluginStatus.Text = $"Plugin {installed.ToString(3)} is installed; this app has {pluginDllVersion.ToString(3)}.";
            InstallPluginButton.Content = "Update SimHub plugin";
        }
        else
        {
            PluginStatus.Text = $"Plugin {installed.ToString(3)} is installed in SimHub. If SimHub asks about a new plugin, enable it.";
            InstallPluginButton.Content = "Reinstall plugin";
        }
    }

    async void InstallPlugin_Click(object sender, RoutedEventArgs e)
    {
        string? sh = SimHubPlugin.FindSimHub();
        if (sh == null || pluginDll == null) return;
        InstallPluginButton.IsEnabled = false;
        PluginStatus.Text = "Installing (Windows will ask for administrator permission)...";
        string? err = await Task.Run(() => SimHubPlugin.Install(pluginDll, sh));
        RefreshPluginStatus();
        if (err != null) { PluginStatus.Text = err; Log("SimHub plugin: " + err); return; }
        string next = SimHubPlugin.SimHubRunning() ? "Restart SimHub to load it, then enable it when SimHub asks." : "Start SimHub and enable the plugin when it asks.";
        PluginStatus.Text = $"Plugin installed. {next}";
        Log($"SimHub plugin installed in {sh}. {next}");
    }

    void StopRpm()
    {
        rpmTimer.Stop();
        Rpm.SetTest(null);
        telemetry?.Dispose();
    }
}
