using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WinMasterPro.Controls;

/// <summary>
/// Yalnızca başlığı (görsel + ad + alt yazı) görünen, tıklanınca içeriği canlandırılarak açılan kart.
/// Kategori kartı ve tek ayar/araç satırı için aynı denetim kullanılır (stil farkıyla).
/// <para>Header = başlığın sağında duran içerik (anahtar, düğme, rozet). Content = açılınca görünen gövde.</para>
/// </summary>
[TemplatePart(Name = PartRoot, Type = typeof(FrameworkElement))]
[TemplatePart(Name = PartHeader, Type = typeof(UIElement))]
[TemplatePart(Name = PartHover, Type = typeof(Border))]
[TemplatePart(Name = PartChevron, Type = typeof(FrameworkElement))]
public class ExpanderCard : HeaderedContentControl
{
    private const string PartRoot = "PART_Root";
    private const string PartHeader = "PART_Header";
    private const string PartHover = "PART_Hover";
    private const string PartChevron = "PART_Chevron";

    private static readonly Color HoverOff = Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF);
    private static readonly Color HoverOn = Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF);

    private FrameworkElement? _root;
    private RotateTransform? _chevronRotation;
    private SolidColorBrush? _hoverBrush;
    private bool _entrancePlayed;

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(ExpanderCard),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            (d, e) => ((ExpanderCard)d).AnimateChevron((bool)e.NewValue)));

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ExpanderCard), new PropertyMetadata(""));

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(ExpanderCard), new PropertyMetadata(""));

    public static readonly DependencyProperty ImageProperty = DependencyProperty.Register(
        nameof(Image), typeof(ImageSource), typeof(ExpanderCard), new PropertyMetadata(null));

    public static readonly DependencyProperty ImageSizeProperty = DependencyProperty.Register(
        nameof(ImageSize), typeof(double), typeof(ExpanderCard), new PropertyMetadata(46.0));

    public static readonly DependencyProperty TitleSizeProperty = DependencyProperty.Register(
        nameof(TitleSize), typeof(double), typeof(ExpanderCard), new PropertyMetadata(16.0));

    public static readonly DependencyProperty HeaderPaddingProperty = DependencyProperty.Register(
        nameof(HeaderPadding), typeof(Thickness), typeof(ExpanderCard), new PropertyMetadata(new Thickness(14, 12, 8, 12)));

    /// <summary>Kart açılınca gövdenin tepesinde büyük, canlı görsel ve açıklama gösterilsin mi?</summary>
    public static readonly DependencyProperty ShowHeroProperty = DependencyProperty.Register(
        nameof(ShowHero), typeof(bool), typeof(ExpanderCard), new PropertyMetadata(false));

    /// <summary>Büyük görselin yanında gösterilen açıklama.</summary>
    public static readonly DependencyProperty HeroTextProperty = DependencyProperty.Register(
        nameof(HeroText), typeof(string), typeof(ExpanderCard), new PropertyMetadata(""));

    public bool ShowHero
    {
        get => (bool)GetValue(ShowHeroProperty);
        set => SetValue(ShowHeroProperty, value);
    }

    public string HeroText
    {
        get => (string)GetValue(HeroTextProperty);
        set => SetValue(HeroTextProperty, value);
    }

    public bool IsExpanded
    {
        get => (bool)GetValue(IsExpandedProperty);
        set => SetValue(IsExpandedProperty, value);
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public ImageSource? Image
    {
        get => (ImageSource?)GetValue(ImageProperty);
        set => SetValue(ImageProperty, value);
    }

    public double ImageSize
    {
        get => (double)GetValue(ImageSizeProperty);
        set => SetValue(ImageSizeProperty, value);
    }

    public double TitleSize
    {
        get => (double)GetValue(TitleSizeProperty);
        set => SetValue(TitleSizeProperty, value);
    }

    public Thickness HeaderPadding
    {
        get => (Thickness)GetValue(HeaderPaddingProperty);
        set => SetValue(HeaderPaddingProperty, value);
    }

    public ExpanderCard()
    {
        Focusable = false;
        Loaded += (_, _) => PlayEntrance();
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();

        _root = GetTemplateChild(PartRoot) as FrameworkElement;

        if (GetTemplateChild(PartChevron) is FrameworkElement chevron)
        {
            _chevronRotation = new RotateTransform(IsExpanded ? 90 : 0);
            chevron.RenderTransformOrigin = new Point(0.5, 0.5);
            chevron.RenderTransform = _chevronRotation;
        }

        if (GetTemplateChild(PartHover) is Border hover)
        {
            _hoverBrush = new SolidColorBrush(HoverOff);
            hover.Background = _hoverBrush;
        }

        if (GetTemplateChild(PartHeader) is UIElement header)
        {
            header.MouseEnter += (_, _) => AnimateHover(true);
            header.MouseLeave += (_, _) => AnimateHover(false);
        }

        // Kapalı bir kategorinin içindeki kartlar şablonunu Loaded olayından SONRA alır.
        if (IsLoaded) PlayEntrance();
    }

    private void AnimateChevron(bool expanded)
    {
        _chevronRotation?.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation
        {
            To = expanded ? 90 : 0,
            Duration = TimeSpan.FromMilliseconds(220),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void AnimateHover(bool over)
    {
        _hoverBrush?.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation
        {
            To = over ? HoverOn : HoverOff,
            Duration = TimeSpan.FromMilliseconds(160)
        });
    }

    /// <summary>Kart ekrana ilk geldiğinde aşağıdan yukarı kayarak belirir.</summary>
    private void PlayEntrance()
    {
        if (_entrancePlayed || _root == null) return;
        _entrancePlayed = true;

        var shift = new TranslateTransform(0, 12);
        _root.RenderTransform = shift;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        _root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
        shift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(320)) { EasingFunction = ease });
    }
}
