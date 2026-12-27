using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using MozaBridge.Core;

namespace MozaBridge.App;

// Settings page: the "Button LEDs" card, drawn as the wheel seen from the seat.
public partial class MainWindow
{
    /// <summary>Where each lit button sits on the 400x400 wheel drawing, by the bridge's button number.</summary>
    static readonly (int Button, double X, double Y, bool Left, char Label)[] LedLayout =
    [
        // Left side: top, outer middle, inner middle, then the lower arc from top to bottom.
        (19,  89,  98, true, 'B'), (20,  35, 193, true, 'B'), (21, 102, 194, true, 'B'),
        (22,  93, 257, true, 'L'), (23, 118, 280, true, 'L'), (24, 139, 309, true, 'L'),
        // Right side: top, inner middle, outer middle, then the lower arc from top to bottom.
        (32, 292,  98, false, 'B'), (34, 291, 190, false, 'B'), (33, 342, 190, false, 'B'),
        (35, 294, 251, false, 'R'), (36, 270, 278, false, 'R'), (37, 250, 309, false, 'R'),
    ];

    static readonly (string Name, Rgb Color)[] LedPresetColors =
    [
        ("Factory (pale cyan)", WheelSettings.FactoryButtonColor),
        ("White", new(0xFF, 0xFF, 0xFF)),
        ("Red", new(0xFF, 0x00, 0x00)),
        ("Orange", new(0xFF, 0x50, 0x00)),
        ("Yellow", new(0xFF, 0xD0, 0x00)),
        ("Green", new(0x00, 0xFF, 0x00)),
        ("Cyan", new(0x00, 0xFF, 0xFF)),
        ("Blue", new(0x00, 0x40, 0xFF)),
        ("Purple", new(0x80, 0x00, 0xFF)),
        ("Magenta", new(0xFF, 0x00, 0xFF)),
        ("Off", new(0x00, 0x00, 0x00)),
    ];

    readonly IReadOnlyList<(int Led, int Button)> leds = WheelSettings.ButtonLeds;
    Rgb?[] ledWheel = [];             // last colors read from or confirmed by the wheel
    Rgb?[] ledEdit = [];              // colors shown in the UI
    bool[] ledSelected = [];
    bool[] ledLeft = [];
    Ellipse[] ledRings = [];
    Ellipse[] ledSwatches = [];
    TextBlock[] ledLabels = [];
    bool ledEditorSync;               // true while the editor controls are being set from code

    void InitLeds()
    {
        var border = (Brush)FindResource("CardBorderBrush");
        int n = leds.Count;
        ledWheel = new Rgb?[n]; ledEdit = new Rgb?[n]; ledSelected = new bool[n]; ledLeft = new bool[n];
        ledRings = new Ellipse[n]; ledSwatches = new Ellipse[n]; ledLabels = new TextBlock[n];

        for (int i = 0; i < n; i++)
        {
            int idx = i;
            var (button, px, py, left, labelAt) = LedLayout.First(p => p.Button == leds[i].Button);
            double x = 220 + (px - 200) * 1.1, y = 220 + (py - 200) * 1.1;   // layout is for 400x400; the drawing is 440x440
            ledLeft[i] = left;

            var ring = new Ellipse { Width = 36, Height = 36, StrokeThickness = 3, Stroke = Brushes.Transparent, Fill = Brushes.Transparent };
            var swatch = new Ellipse { Width = 26, Height = 26, Fill = cellBrush, Stroke = mutedBrush, StrokeThickness = 1, IsHitTestVisible = false };
            var dot = new Grid { Width = 36, Height = 36, Cursor = Cursors.Hand, Background = Brushes.Transparent, ToolTip = $"Button {button} (LED {leds[i].Led})" };
            dot.Children.Add(ring); dot.Children.Add(swatch);
            dot.MouseLeftButtonUp += (_, _) => ToggleLed(idx);
            Canvas.SetLeft(dot, x - 18); Canvas.SetTop(dot, y - 18);

            var label = new TextBlock { Text = button.ToString(), FontSize = 12, FontWeight = FontWeights.SemiBold, Width = 34, IsHitTestVisible = false, TextAlignment = labelAt switch { 'L' => TextAlignment.Right, 'R' => TextAlignment.Left, _ => TextAlignment.Center } };
            (double lx, double ly) = labelAt switch { 'L' => (x - 54, y - 8), 'R' => (x + 20, y - 8), _ => (x - 17, y + 17) };
            Canvas.SetLeft(label, lx); Canvas.SetTop(label, ly);

            LedWheel.Children.Add(dot); LedWheel.Children.Add(label);
            ledRings[i] = ring; ledSwatches[i] = swatch; ledLabels[i] = label;
        }

        foreach (var (name, color) in LedPresetColors)
        {
            var c = color;
            var p = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 8, 6),
                Background = new SolidColorBrush(ToColor(c)), BorderBrush = border, BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, ToolTip = $"{name}  {c.Hex}",
            };
            if (c == default) p.Child = new TextBlock { Text = "off", FontSize = 9, Foreground = mutedBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            p.MouseLeftButtonUp += (_, _) => SetEditorColor(c, applyToSelection: true);
            LedPresets.Children.Add(p);
        }

        SetEditorColor(WheelSettings.FactoryButtonColor, applyToSelection: false);
        ApplyLedsButton.IsEnabled = false;
        RefreshLedTiles();
    }

    static Color ToColor(Rgb c) => Color.FromRgb(c.R, c.G, c.B);

    void ToggleLed(int i)
    {
        ledSelected[i] = !ledSelected[i];
        // Picking up a single button loads its color into the editor.
        if (ledSelected[i] && ledSelected.Count(s => s) == 1 && ledEdit[i] is { } c) SetEditorColor(c, applyToSelection: false);
        RefreshLedTiles();
    }

    void SelectLeds(Func<int, bool> which)
    {
        for (int i = 0; i < ledSelected.Length; i++) ledSelected[i] = which(i);
        RefreshLedTiles();
    }

    void LedSelectAll_Click(object sender, RoutedEventArgs e) => SelectLeds(_ => true);
    void LedSelectNone_Click(object sender, RoutedEventArgs e) => SelectLeds(_ => false);
    void LedSelectLeft_Click(object sender, RoutedEventArgs e) => SelectLeds(i => ledLeft[i]);
    void LedSelectRight_Click(object sender, RoutedEventArgs e) => SelectLeds(i => !ledLeft[i]);
    void LedFactory_Click(object sender, RoutedEventArgs e) => SetEditorColor(WheelSettings.FactoryButtonColor, applyToSelection: true);

    void LedRgb_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (LedRText == null || LedGText == null || LedBText == null || ledEditorSync) return;
        SetEditorColor(new Rgb((byte)LedR.Value, (byte)LedG.Value, (byte)LedB.Value), applyToSelection: true);
    }

    void LedHexBox_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) CommitHex(); }
    void LedHexBox_LostFocus(object sender, RoutedEventArgs e) => CommitHex();

    void CommitHex()
    {
        if (Rgb.TryParse(LedHexBox.Text, out var c)) SetEditorColor(c, applyToSelection: true);
        else LedHexBox.Text = new Rgb((byte)LedR.Value, (byte)LedG.Value, (byte)LedB.Value).Hex;
    }

    void SetEditorColor(Rgb c, bool applyToSelection)
    {
        ledEditorSync = true;
        LedR.Value = c.R; LedG.Value = c.G; LedB.Value = c.B;
        ledEditorSync = false;
        LedRText.Text = c.R.ToString(); LedGText.Text = c.G.ToString(); LedBText.Text = c.B.ToString();
        LedHexBox.Text = c.Hex;
        LedPreview.Background = new SolidColorBrush(ToColor(c));

        if (!applyToSelection) return;
        if (!ledSelected.Any(s => s)) { LedStatus.Text = "Select one or more buttons on the wheel first, then pick a color."; return; }
        for (int i = 0; i < leds.Count; i++) if (ledSelected[i]) ledEdit[i] = c;
        RefreshLedTiles();
    }

    void RefreshLedTiles()
    {
        int pending = 0;
        for (int i = 0; i < leds.Count; i++)
        {
            bool changed = ledEdit[i] is { } e && ledWheel[i] != e;
            if (changed) pending++;
            if (ledEdit[i] is { } c)
            {
                var col = ToColor(c);
                ledSwatches[i].Fill = new SolidColorBrush(col);
                ledSwatches[i].StrokeThickness = c == default ? 1 : 0;
                ledSwatches[i].Effect = c == default ? null : new DropShadowEffect { Color = col, BlurRadius = 18, ShadowDepth = 0, Opacity = 0.95 };
            }
            else
            {
                ledSwatches[i].Fill = cellBrush; ledSwatches[i].Effect = null; ledSwatches[i].StrokeThickness = 1;
            }
            ledRings[i].Stroke = ledSelected[i] ? accentBrush : Brushes.Transparent;
            ledLabels[i].Text = changed ? $"{leds[i].Button}*" : leds[i].Button.ToString();
            ledLabels[i].Foreground = changed ? accentBrush : textBrush;
        }

        var sel = Enumerable.Range(0, leds.Count).Where(i => ledSelected[i]).Select(i => leds[i].Button).Order().ToList();
        LedSelectionText.Text = sel.Count switch
        {
            0 => "No buttons selected",
            12 => "All 12 buttons selected",
            1 => $"Button {sel[0]} selected" + (ledEdit[leds.ToList().FindIndex(l => l.Button == sel[0])] is { } one ? $" ({one.Hex})" : ""),
            _ => $"{sel.Count} buttons selected: {string.Join(", ", sel)}",
        };

        if (ApplyLedsButton.IsEnabled || pending > 0)
            LedStatus.Text = pending > 0
                ? $"{pending} change{(pending == 1 ? "" : "s")} not on the wheel yet (marked *). Apply to save them."
                : "Everything matches the wheel.";
    }

    async void ReadLeds_Click(object sender, RoutedEventArgs e)
    {
        ReadLedsButton.IsEnabled = ApplyLedsButton.IsEnabled = false;
        LedStatus.Text = "Reading button colors from the wheel...";
        try
        {
            var colors = await wheel.ReadButtonColorsAsync(leds.Select(l => l.Led).ToList());
            if (colors.All(c => c == null)) { LedStatus.Text = "No answer from the wheel. Is it connected to the hub?"; return; }
            ledWheel = colors;
            ledEdit = (Rgb?[])colors.Clone();
            ApplyLedsButton.IsEnabled = true;
            int i0 = Array.FindIndex(ledSelected, s => s);
            if (ledEdit[i0 < 0 ? 0 : i0] is { } first) SetEditorColor(first, applyToSelection: false);
            RefreshLedTiles();
            int missing = colors.Count(c => c == null);
            LedStatus.Text = missing == 0 ? "Read all 12 button colors from the wheel." : $"Read the button colors, but {missing} didn't answer (shown grey).";
            Log(LedStatus.Text);
        }
        catch (Exception ex) { LedStatus.Text = ex.Message; }
        finally { ReadLedsButton.IsEnabled = true; }
    }

    async void ApplyLeds_Click(object sender, RoutedEventArgs e)
    {
        var changes = Enumerable.Range(0, leds.Count)
            .Where(i => ledEdit[i] is { } c && ledWheel[i] != c)
            .Select(i => (leds[i].Led, ledEdit[i]!.Value)).ToList();
        if (changes.Count == 0) { LedStatus.Text = "Nothing to save: every color already matches the wheel."; return; }

        ReadLedsButton.IsEnabled = ApplyLedsButton.IsEnabled = false;
        LedStatus.Text = $"Saving {changes.Count} color{(changes.Count == 1 ? "" : "s")} to the wheel...";
        try
        {
            var failed = await wheel.WriteButtonColorsAsync(changes);
            foreach (var (led, color) in changes)
                if (!failed.Contains(led)) ledWheel[IndexOfLed(led)] = color;
            RefreshLedTiles();
            LedStatus.Text = failed.Length == 0
                ? $"Saved {changes.Count} button color{(changes.Count == 1 ? "" : "s")} to the wheel."
                : "The wheel didn't confirm buttons " + string.Join(", ", failed.Select(l => leds[IndexOfLed(l)].Button)) + ". Read the colors again to check.";
            Log(LedStatus.Text);
        }
        catch (Exception ex) { LedStatus.Text = ex.Message; }
        finally { ReadLedsButton.IsEnabled = ApplyLedsButton.IsEnabled = true; }
    }

    int IndexOfLed(int led)
    {
        for (int i = 0; i < leds.Count; i++) if (leds[i].Led == led) return i;
        return -1;
    }
}
