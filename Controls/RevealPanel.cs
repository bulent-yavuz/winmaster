using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace WinMasterPro.Controls;

/// <summary>
/// İçeriğini yüksekliğini ve saydamlığını canlandırarak açıp kapatan kapsayıcı.
/// Kapalıyken içerik hiç ölçülmez; böylece kapalı kategorilerin içindeki kartlar
/// ancak ilk açılışta oluşturulur (uzun listelerde arayüz hızlı kalır).
/// </summary>
public class RevealPanel : Decorator
{
    private static readonly Duration AnimationDuration = new(TimeSpan.FromMilliseconds(240));

    public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
        nameof(IsOpen), typeof(bool), typeof(RevealPanel),
        new PropertyMetadata(false, (d, e) => ((RevealPanel)d).Animate((bool)e.NewValue)));

    /// <summary>0 = tamamen kapalı, 1 = tamamen açık.</summary>
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(RevealPanel),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure,
            (d, e) => ((RevealPanel)d).OnProgressChanged((double)e.NewValue)));

    public bool IsOpen
    {
        get => (bool)GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public RevealPanel()
    {
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;
        Opacity = 0;
    }

    private void Animate(bool open)
    {
        var animation = new DoubleAnimation
        {
            To = open ? 1.0 : 0.0,
            Duration = AnimationDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        BeginAnimation(ProgressProperty, animation);
    }

    private void OnProgressChanged(double value)
    {
        Opacity = Math.Clamp(value, 0, 1);
        Visibility = value > 0.001 ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var child = Child;
        if (child == null) return new Size(0, 0);

        child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        var desired = child.DesiredSize;
        return new Size(desired.Width, desired.Height * Math.Clamp(Progress, 0, 1));
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var child = Child;
        child?.Arrange(new Rect(0, 0, arrangeSize.Width, Math.Max(child.DesiredSize.Height, arrangeSize.Height)));
        return arrangeSize;
    }
}
