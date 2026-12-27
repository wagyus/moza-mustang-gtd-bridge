using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace MozaBridge.App;

public enum IconLevel { Dim, Pending, Lit }

/// <summary>A vector icon that is dim, pulsing amber (pending) or lit with a soft glow.</summary>
public sealed class GlowIcon : UserControl
{
    static readonly Color DimColor = Color.FromRgb(0x3A, 0x40, 0x4A);
    static readonly Color PendingColor = Color.FromRgb(0xD2, 0x99, 0x22);

    readonly System.Windows.Shapes.Path path = new() { Stretch = Stretch.Uniform };
    readonly SolidColorBrush fill = new(DimColor);
    readonly DropShadowEffect glow = new() { ShadowDepth = 0, BlurRadius = 24, Opacity = 0, Color = DimColor };

    public static readonly DependencyProperty GeometryProperty = DependencyProperty.Register(
        nameof(Geometry), typeof(Geometry), typeof(GlowIcon),
        new PropertyMetadata(null, (d, e) => ((GlowIcon)d).path.Data = (Geometry?)e.NewValue));

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(IconLevel), typeof(GlowIcon),
        new PropertyMetadata(IconLevel.Dim, (d, _) => ((GlowIcon)d).Apply()));

    public static readonly DependencyProperty LitColorProperty = DependencyProperty.Register(
        nameof(LitColor), typeof(Color), typeof(GlowIcon),
        new PropertyMetadata(Color.FromRgb(0x3F, 0xB9, 0x50), (d, _) => ((GlowIcon)d).Apply()));

    public Geometry? Geometry { get => (Geometry?)GetValue(GeometryProperty); set => SetValue(GeometryProperty, value); }
    public IconLevel Level { get => (IconLevel)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public Color LitColor { get => (Color)GetValue(LitColorProperty); set => SetValue(LitColorProperty, value); }

    public GlowIcon()
    {
        path.Fill = fill;
        path.Effect = glow;
        Content = path;
        Apply();
    }

    void Apply()
    {
        var duration = new Duration(TimeSpan.FromMilliseconds(350));
        Color target = Level switch { IconLevel.Lit => LitColor, IconLevel.Pending => PendingColor, _ => DimColor };
        fill.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(target, duration));
        glow.Color = target;
        glow.BeginAnimation(DropShadowEffect.OpacityProperty,
            new DoubleAnimation(Level switch { IconLevel.Lit => 0.95, IconLevel.Pending => 0.45, _ => 0 }, duration));

        if (Level == IconLevel.Pending)
            path.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0.45, new Duration(TimeSpan.FromMilliseconds(900)))
            { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() });
        else
        {
            path.BeginAnimation(OpacityProperty, null);
            path.Opacity = 1;
        }
    }
}
