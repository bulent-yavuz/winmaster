using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.ViewModels;

/// <summary>Sayfa görünür olduğunda çağrılan sözleşme (tembel yükleme için).</summary>
public interface IPageViewModel
{
    Task OnActivatedAsync();
}

/// <summary>
/// Görsel anahtarları (ör. "islemci"). Anahtar, arayüzde ImageKeyConverter ile
/// exe içine gömülü Assets/Images/&lt;anahtar&gt;.png görseline çevrilir.
/// </summary>
public static class Img
{
    public const string Default = "bilgisayar";
    public static string Key(string? key) => string.IsNullOrWhiteSpace(key) ? Default : key;
}

/// <summary>
/// Açılıp kapanan bir kategori: başlıkta görsel, ad ve özet; içinde o kategorinin öğeleri.
/// Tüm sayfalar aynı yapıyı kullanır.
/// </summary>
public partial class GroupViewModel<T> : ObservableObject
{
    public string Name { get; }
    public string Image { get; }
    public string Description { get; }
    public ObservableCollection<T> Items { get; } = new();

    [ObservableProperty]
    private string _subtitle = "";

    [ObservableProperty]
    private bool _isExpanded;

    public GroupViewModel(string name, string imageKey, string description = "")
    {
        Name = name;
        Image = Img.Key(imageKey);
        Description = description;
        Subtitle = description;
    }

    public void SetItems(IEnumerable<T> items)
    {
        Items.Clear();
        foreach (var item in items) Items.Add(item);
    }
}

/// <summary>Onay / bilgi / hata pencereleri. ViewModel'lerin doğrudan MessageBox'a bağımlı olmaması için tek noktada toplanır.</summary>
public static class Dialogs
{
    private const string Title = "WinMaster Pro";

    public static bool Confirm(string message, string? title = null) =>
        Show(message, title ?? Title, MessageBoxButton.YesNo, MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public static bool ConfirmWarning(string message, string? title = null) =>
        Show(message, title ?? Title, MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    public static void Info(string message) =>
        Show(message, Title, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Error(string message) =>
        Show(message, Title, MessageBoxButton.OK, MessageBoxImage.Error);

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image,
        MessageBoxResult defaultResult = MessageBoxResult.OK)
    {
        var owner = Application.Current?.MainWindow;
        return owner is { IsLoaded: true }
            ? System.Windows.MessageBox.Show(owner, message, title, buttons, image, defaultResult)
            : System.Windows.MessageBox.Show(message, title, buttons, image, defaultResult);
    }

    /// <summary>Klasör seçme penceresi. Vazgeçilirse null döner.</summary>
    public static string? PickFolder(string title)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = title, Multiselect = false };
        var owner = Application.Current?.MainWindow;
        bool? result = owner is { IsLoaded: true } ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return result == true && !string.IsNullOrEmpty(dialog.FolderName) ? dialog.FolderName : null;
    }

    /// <summary>Bir ya da birden çok dosya seçme penceresi. Vazgeçilirse boş liste döner.</summary>
    public static IReadOnlyList<string> PickFiles(string title)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = title, Multiselect = true, CheckFileExists = true };
        var owner = Application.Current?.MainWindow;
        bool? result = owner is { IsLoaded: true } ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        return result == true ? dialog.FileNames : Array.Empty<string>();
    }

    public static void CopyToClipboard(string text)
    {
        try
        {
            Clipboard.SetDataObject(text, true);
        }
        catch
        {
            // pano başka bir süreç tarafından kilitlenmiş olabilir
        }
    }
}

/// <summary>
/// Canlı terminal çıktısı. Arka plan iş parçacıklarından gelen satırlar kuyruğa alınır ve
/// arayüzü boğmamak için 120 ms'de bir toplu olarak ekrana yazılır.
/// </summary>
public partial class ConsoleLog : ObservableObject
{
    private const int MaxChars = 200_000;

    private readonly ConcurrentQueue<string> _pending = new();
    private readonly StringBuilder _buffer = new();
    private readonly DispatcherTimer _timer;

    [ObservableProperty]
    private string _text = "";

    public ConsoleLog()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _timer.Tick += (_, _) => Flush();
        _timer.Start();
    }

    public void Append(string line) => _pending.Enqueue(line);

    public void Clear()
    {
        while (_pending.TryDequeue(out _))
        {
        }
        _buffer.Clear();
        Text = "";
    }

    private void Flush()
    {
        if (_pending.IsEmpty) return;
        while (_pending.TryDequeue(out var line)) _buffer.AppendLine(line);
        if (_buffer.Length > MaxChars) _buffer.Remove(0, _buffer.Length - MaxChars);
        Text = _buffer.ToString();
    }
}
