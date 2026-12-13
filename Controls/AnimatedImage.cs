using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace WinMasterPro.Controls;

/// <summary>
/// Canlı görsel: resim hafifçe süzülür, arkasından sürekli genişleyip kaybolan halkalar yayılır
/// ve ekrana ilk geldiğinde büyüyerek belirir. Sayfa başlıklarında ve açılan kategorilerin
/// tepesinde, o bölümün bilgisayarın neresiyle ilgili olduğunu göstermek için kullanılır.
/// Canlandırmalar yalnızca görsel ekrandayken çalışır.
/// </summary>
public class AnimatedImage : Grid
{
    private readonly Image _image;
    private readonly Ellipse[] _rings;
    private readonly ScaleTransform[] _ringScales;
    private readonly TranslateTransform _float = new();
    private readonly ScaleTransform _pop = new(1, 1);

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(AnimatedImage),
        new PropertyMetadata(null, (d, e) => ((AnimatedImage)d)._image.Source = e.NewValue as ImageSource));

    public ImageSource? Source
    {
        get => (ImageSource?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    public AnimatedImage()
    {
        Width = 112;
        Height = 112;

        var ringBrush = new SolidColorBrush(Color.FromArgb(0xAA, 0x4C, 0xC2, 0xFF));
        ringBrush.Freeze();

        _rings = new Ellipse[2];
        _ringScales = new ScaleTransform[2];
        for (int i = 0; i < _rings.Length; i++)
        {
            _ringScales[i] = new ScaleTransform(0.55, 0.55);
            _rings[i] = new Ellipse
            {
                Stroke = ringBrush,
                StrokeThickness = 2.5,
                Opacity = 0,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _ringScales[i]
            };
            Children.Add(_rings[i]);
        }

        var transforms = new TransformGroup();
        transforms.Children.Add(_pop);
        transforms.Children.Add(_float);
        _image = new Image
        {
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = transforms
        };
        RenderOptions.SetBitmapScalingMode(_image, BitmapScalingMode.HighQuality);
        Children.Add(_image);

        SizeChanged += (_, _) => _image.Margin = new Thickness(Math.Min(ActualWidth, ActualHeight) * 0.19);
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) Start();
            else Stop();
        };
    }

    private void Start()
    {
        // Belirme: küçükten hafif taşarak büyür
        var pop = new DoubleAnimation(0.55, 1, TimeSpan.FromMilliseconds(520))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 }
        };
        _pop.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
        _pop.BeginAnimation(ScaleTransform.ScaleYProperty, pop);

        // Süzülme
        _float.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(2, -4, TimeSpan.FromSeconds(1.9))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });

        // Yayılan halkalar (ikincisi yarım tur gecikmeli)
        for (int i = 0; i < _rings.Length; i++)
        {
            var delay = TimeSpan.FromSeconds(i * 1.3);
            var duration = TimeSpan.FromSeconds(2.6);

            var grow = new DoubleAnimation(0.55, 1.0, duration) { BeginTime = delay, RepeatBehavior = RepeatBehavior.Forever };
            var fade = new DoubleAnimation(0.75, 0, duration) { BeginTime = delay, RepeatBehavior = RepeatBehavior.Forever };
            _ringScales[i].BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            _ringScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            _rings[i].BeginAnimation(OpacityProperty, fade);
        }
    }

    private void Stop()
    {
        _pop.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _pop.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _float.BeginAnimation(TranslateTransform.YProperty, null);
        for (int i = 0; i < _rings.Length; i++)
        {
            _ringScales[i].BeginAnimation(ScaleTransform.ScaleXProperty, null);
            _ringScales[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
            _rings[i].BeginAnimation(OpacityProperty, null);
        }
    }
}
