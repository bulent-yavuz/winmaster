using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinMasterPro.Controls;

/// <summary>İçeriği değiştiğinde (sekme geçişi) yeni sayfayı sağdan kaydırarak ve belirginleştirerek gösterir.</summary>
public class TransitionContentControl : ContentControl
{
    private readonly TranslateTransform _shift = new();

    public TransitionContentControl()
    {
        RenderTransform = _shift;
        Focusable = false;
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent == null) return;

        var duration = TimeSpan.FromMilliseconds(300);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        _shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(28, 0, duration) { EasingFunction = ease });
    }
}
