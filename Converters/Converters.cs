using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinMasterPro.Models;

namespace WinMasterPro.Converters;

/// <summary>true → Visible, false → Collapsed. ConverterParameter="invert" ile tersine çevrilir.</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool flag = value is bool b && b;
        if (parameter is string s && s.Equals("invert", StringComparison.OrdinalIgnoreCase)) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        !(value is bool b && b);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        !(value is bool b && b);
}

/// <summary>null ya da boş metin → Collapsed.</summary>
public sealed class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value == null || (value is string s && s.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Sağlık düzeyini rozet rengine çevirir.</summary>
public sealed class HealthLevelToBrushConverter : IValueConverter
{
    private static readonly Brush Ok = Frozen(0x2E, 0x9E, 0x5B);
    private static readonly Brush Warning = Frozen(0xD9, 0x8E, 0x04);
    private static readonly Brush Critical = Frozen(0xD1, 0x34, 0x38);
    private static readonly Brush Info = Frozen(0x3A, 0x7B, 0xD5);

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is HealthLevel level
            ? level switch
            {
                HealthLevel.Ok => Ok,
                HealthLevel.Warning => Warning,
                HealthLevel.Critical => Critical,
                _ => Info
            }
            : Info;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Görsel anahtarını (ör. "islemci") gömülü PNG'ye çevirir. Görsel bulunamazsa boş döner;
/// eksik bir görsel uygulamayı asla çökertmez.
/// </summary>
public sealed class ImageKeyConverter : IValueConverter
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value as string;
        if (string.IsNullOrWhiteSpace(key)) key = "bilgisayar";
        if (Cache.TryGetValue(key, out var cached)) return cached;

        ImageSource? image = null;
        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri($"pack://application:,,,/Assets/Images/{key}.png", UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
        }
        catch
        {
            // görsel yoksa kart görselsiz gösterilir
        }

        Cache[key] = image;
        return image;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>
/// Resim dosyasının yolunu küçük bir önizlemeye çevirir (dosyayı kilitlemeden). Resim değilse boş döner.
/// </summary>
public sealed class ThumbnailConverter : IValueConverter
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".jfif" };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        // Windows'un önbelleğe aldığı arka plan dosyası (TranscodedWallpaper) uzantısızdır ama bir resimdir.
        if (value is not string path || path.Length == 0 ||
            !(Extensions.Contains(System.IO.Path.GetExtension(path)) ||
              System.IO.Path.GetFileName(path).StartsWith("TranscodedWallpaper", StringComparison.OrdinalIgnoreCase))) return null;
        try
        {
            using var stream = new System.IO.FileStream(path, System.IO.FileMode.Open, System.IO.FileAccess.Read,
                System.IO.FileShare.ReadWrite | System.IO.FileShare.Delete);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = 160;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}

/// <summary>Terminal kutusunun yeni satır geldikçe en alta kaymasını sağlayan ekli davranış.</summary>
public static class TextBoxBehaviors
{
    public static readonly DependencyProperty AutoScrollProperty = DependencyProperty.RegisterAttached(
        "AutoScroll", typeof(bool), typeof(TextBoxBehaviors), new PropertyMetadata(false, OnAutoScrollChanged));

    public static bool GetAutoScroll(DependencyObject element) => (bool)element.GetValue(AutoScrollProperty);
    public static void SetAutoScroll(DependencyObject element, bool value) => element.SetValue(AutoScrollProperty, value);

    private static void OnAutoScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.TextChanged -= OnTextChanged;
        if (e.NewValue is true) box.TextChanged += OnTextChanged;
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is TextBox box) box.ScrollToEnd();
    }
}
