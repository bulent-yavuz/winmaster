using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>13) Görünüm &amp; Kilit Ekranı: arka plan, ekran kapanma / uyku süreleri, ekran koruyucu, kilit ve parola ekranı.</summary>
public partial class PersonalizationViewModel : ObservableObject, IPageViewModel
{
    /// <summary>Dakika seçenekleri; 0 = hiçbir zaman.</summary>
    private static readonly int[] Minutes = { 1, 2, 3, 5, 10, 15, 20, 30, 45, 60, 120, 180, 240, 300, 0 };
    private static readonly int[] LockDisplaySeconds = { 30, 60, 120, 300, 600, 900, 1800, 0 };
    private static readonly int[] AutoLockMinutes = { 0, 1, 2, 3, 5, 10, 15, 30, 60 };
    private static readonly int[] SaverMinuteValues = { 1, 2, 3, 5, 10, 15, 20, 30, 60 };

    private static readonly string[] ImageFilter = { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".jfif", ".webp" };

    private readonly PersonalizationService _service;
    private bool _loaded;

    public IReadOnlyList<string> TimeoutOptions { get; } = Minutes.Select(MinuteText).ToList();
    public IReadOnlyList<string> LockDisplayOptions { get; } = LockDisplaySeconds.Select(s => s == 0 ? "Hiçbir zaman" : s < 60 ? $"{s} saniye" : MinuteText(s / 60)).ToList();
    public IReadOnlyList<string> AutoLockOptions { get; } = AutoLockMinutes.Select(m => m == 0 ? "Kapalı (kendiliğinden kilitlenmez)" : MinuteText(m) + " hareketsizlikte kilitle").ToList();
    public IReadOnlyList<string> SaverMinuteOptions { get; } = SaverMinuteValues.Select(MinuteText).ToList();
    public IReadOnlyList<string> WallpaperStyles { get; } = PersonalizationService.WallpaperStyles.Select(s => s.Name).ToList();
    public IReadOnlyList<string> ColorNames { get; } = new[] { "Siyah", "Koyu gri", "Lacivert", "Koyu yeşil", "Bordo", "Mor", "Windows mavisi", "Beyaz" };
    private static readonly (byte R, byte G, byte B)[] Colors = { (0, 0, 0), (45, 45, 48), (10, 36, 84), (16, 74, 54), (96, 20, 32), (64, 32, 96), (0, 120, 215), (255, 255, 255) };

    public ObservableCollection<ScreenSaverOption> ScreenSavers { get; } = new();
    public ObservableCollection<TweakItemViewModel> LookTweaks { get; } = new();
    public ObservableCollection<TweakItemViewModel> LockTweaks { get; } = new();

    [ObservableProperty] private string _status = "";

    public PersonalizationViewModel(PersonalizationService service, RegistryTweakService registry)
    {
        _service = service;
        try
        {
            var catalog = DataService.LoadTweaks();
            int build = SystemInfoService.CurrentBuild;
            void Fill(ObservableCollection<TweakItemViewModel> target, params string[] ids)
            {
                foreach (var id in ids)
                {
                    if (catalog.Tweaks.FirstOrDefault(t => t.Id == id) is not { } def) continue;
                    var item = new TweakItemViewModel(def, registry, build);
                    item.Message += m => Status = m;
                    target.Add(item);
                }
            }
            Fill(LookTweaks, "dark_mode", "disable_transparency");
            Fill(LockTweaks, "lockscreen_hide_notifications", "disable_lockscreen_tips", "lockscreen_no_blur", "disable_lock_screen");
        }
        catch (Exception ex)
        {
            Status = "tweaks.json okunamadı: " + ex.Message;
        }
    }

    private static string MinuteText(int minutes) =>
        minutes == 0 ? "Hiçbir zaman" : minutes < 60 ? $"{minutes} dakika" : minutes % 60 == 0 ? $"{minutes / 60} saat" : $"{minutes} dakika";

    private static string SecondsText(int seconds) =>
        seconds < 0 ? "okunamadı" : seconds == 0 ? "hiçbir zaman" : seconds < 60 ? $"{seconds} sn" : MinuteText(seconds / 60);

    /// <summary>Listede verilen değere en yakın seçeneğin sırası (0 = hiçbir zaman, yalnızca tam eşleşir).</summary>
    private static int Nearest(int[] options, int value)
    {
        int exact = Array.IndexOf(options, value);
        if (exact >= 0 || value <= 0) return Math.Max(exact, 0);
        return Enumerable.Range(0, options.Length).Where(i => options[i] > 0).OrderBy(i => Math.Abs(options[i] - value)).First();
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        foreach (var saver in _service.GetScreenSavers()) ScreenSavers.Add(saver);
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        ReadWallpaper();
        ReadScreenSaver();
        ReadLock();
        foreach (var item in LookTweaks.Concat(LockTweaks)) item.Refresh();
        await ReadPowerAsync();
    }

    private static void Open(string target, string arguments = "")
    {
        try
        {
            ProcessRunner.ShellStart(target, arguments);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Açılamadı: " + ex.Message);
        }
    }

    // ================================================================== ARKA PLAN

    [ObservableProperty] private string _wallpaperPath = "";
    [ObservableProperty] private string _wallpaperSubtitle = "Masaüstü resmini, yerleşimini ya da düz rengini değiştirin";
    [ObservableProperty] private int _wallpaperStyleIndex;
    [ObservableProperty] private int _colorIndex;

    private void ReadWallpaper()
    {
        var (path, style) = _service.GetWallpaper();
        WallpaperPath = "";          // aynı yol yeniden atanınca önizleme yenilensin
        WallpaperPath = path;
        WallpaperStyleIndex = style;
        WallpaperSubtitle = path.Length > 0 ? "Şu anki resim: " + Path.GetFileName(path) : "Şu anda düz renk kullanılıyor";
    }

    private static string? PickImage(string title)
    {
        var file = Dialogs.PickFiles(title).FirstOrDefault();
        if (file == null) return null;
        if (!ImageFilter.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
        {
            Dialogs.Info("Bu dosya bir resim değil. JPG, PNG ya da BMP türünde bir resim seçin.");
            return null;
        }
        return file;
    }

    private void ApplyWallpaper(string path)
    {
        try
        {
            _service.SetWallpaper(path, WallpaperStyleIndex);
            ReadWallpaper();
            Status = "Masaüstü arka planı değiştirildi: " + Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Arka plan değiştirilemedi: " + ex.Message);
        }
    }

    [RelayCommand]
    private void PickWallpaper()
    {
        if (PickImage("Masaüstü arka planı olacak resmi seçin") is { } file) ApplyWallpaper(file);
    }

    [RelayCommand]
    private void ApplyWallpaperStyle()
    {
        if (WallpaperPath.Length == 0 || !File.Exists(WallpaperPath))
        {
            Dialogs.Info("Yerleşim yalnızca bir resim seçiliyken uygulanır. Önce \"Resim Seç\" ile bir resim belirleyin.");
            return;
        }
        ApplyWallpaper(WallpaperPath);
    }

    [RelayCommand]
    private void ApplySolidColor()
    {
        try
        {
            var (r, g, b) = Colors[Math.Clamp(ColorIndex, 0, Colors.Length - 1)];
            _service.SetSolidColor(r, g, b);
            ReadWallpaper();
            Status = "Masaüstü düz renk yapıldı: " + ColorNames[ColorIndex];
        }
        catch (Exception ex)
        {
            Dialogs.Error("Renk uygulanamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenWallpaperLocation()
    {
        if (WallpaperPath.Length > 0 && File.Exists(WallpaperPath)) ProcessRunner.RevealInExplorer(WallpaperPath);
    }

    [RelayCommand] private void OpenBackgroundSettings() => Open("ms-settings:personalization-background");
    [RelayCommand] private void OpenColorSettings() => Open("ms-settings:personalization-colors");
    [RelayCommand] private void OpenThemeSettings() => Open("ms-settings:themes");

    // ================================================================== EKRAN KAPANMA / UYKU

    [ObservableProperty] private string _powerSubtitle = "Ekran kaç dakika sonra kapansın, bilgisayar ne zaman uyusun";
    [ObservableProperty] private int _monitorAcIndex;
    [ObservableProperty] private int _monitorDcIndex;
    [ObservableProperty] private int _sleepAcIndex;
    [ObservableProperty] private int _sleepDcIndex;
    [ObservableProperty] private int _lockDisplayIndex;
    [ObservableProperty] private bool _isPowerBusy;
    private bool _powerReadable;

    private async Task ReadPowerAsync()
    {
        try
        {
            var p = await _service.GetPowerAsync();
            // Okunamayan değer (-1) seçimi değiştirmez; yoksa "Uygula" yanlışlıkla "hiçbir zaman" yazardı.
            if (p.MonitorAc >= 0) MonitorAcIndex = Nearest(Minutes, p.MonitorAc == 0 ? 0 : Math.Max(1, p.MonitorAc / 60));
            if (p.MonitorDc >= 0) MonitorDcIndex = Nearest(Minutes, p.MonitorDc == 0 ? 0 : Math.Max(1, p.MonitorDc / 60));
            if (p.SleepAc >= 0) SleepAcIndex = Nearest(Minutes, p.SleepAc == 0 ? 0 : Math.Max(1, p.SleepAc / 60));
            if (p.SleepDc >= 0) SleepDcIndex = Nearest(Minutes, p.SleepDc == 0 ? 0 : Math.Max(1, p.SleepDc / 60));
            LockDisplayIndex = Nearest(LockDisplaySeconds, p.LockDisplayAc < 0 ? 60 : p.LockDisplayAc);
            _powerReadable = p.MonitorAc >= 0 && p.SleepAc >= 0;
            WakePassword = p.WakePassword ?? true;
            WakePasswordSupported = p.WakePassword != null;
            PowerSubtitle = p.MonitorAc < 0
                ? "Güç ayarları okunamadı"
                : $"Ekran: prizde {SecondsText(p.MonitorAc)}, pilde {SecondsText(p.MonitorDc)}  •  Uyku: prizde {SecondsText(p.SleepAc)}, pilde {SecondsText(p.SleepDc)}";
        }
        catch (Exception ex)
        {
            PowerSubtitle = "Güç ayarları okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ApplyPowerAsync()
    {
        if (IsPowerBusy) return;
        if (!_powerReadable && !Dialogs.Confirm("Şu anki güç ayarları okunamadı; listede görünen süreler gerçek değerler olmayabilir.\n\nSeçili süreler yine de uygulansın mı?")) return;
        IsPowerBusy = true;
        try
        {
            await _service.SetTimeoutsAsync(Minutes[MonitorAcIndex], Minutes[MonitorDcIndex], Minutes[SleepAcIndex], Minutes[SleepDcIndex]);
            await ReadPowerAsync();
            Status = "Ekran kapanma ve uyku süreleri uygulandı";
        }
        catch (Exception ex)
        {
            Dialogs.Error("Süreler uygulanamadı: " + ex.Message);
        }
        finally
        {
            IsPowerBusy = false;
        }
    }

    [RelayCommand]
    private async Task NeverSleepAsync()
    {
        MonitorAcIndex = MonitorDcIndex = SleepAcIndex = SleepDcIndex = Array.IndexOf(Minutes, 0);
        await ApplyPowerAsync();
    }

    [RelayCommand] private void OpenPowerSettings() => Open("ms-settings:powersleep");

    // ================================================================== EKRAN KORUYUCU

    [ObservableProperty] private string _saverSubtitle = "";
    [ObservableProperty] private ScreenSaverOption? _selectedSaver;
    [ObservableProperty] private int _saverMinuteIndex = 4;
    [ObservableProperty] private bool _saverSecure;

    private void ReadScreenSaver()
    {
        var state = _service.GetScreenSaver();
        SelectedSaver = ScreenSavers.FirstOrDefault(s => state.Active && s.Path.Equals(state.Path, StringComparison.OrdinalIgnoreCase)) ?? ScreenSavers.FirstOrDefault();
        SaverMinuteIndex = Nearest(SaverMinuteValues, Math.Max(1, state.TimeoutSeconds / 60));
        SaverSecure = state.Secure;
        SaverSubtitle = state.Active
            ? $"{SelectedSaver?.Name}  •  {SecondsText(state.TimeoutSeconds)} sonra" + (state.Secure ? "  •  dönüşte parola sorar" : "  •  dönüşte parola sormaz")
            : "Ekran koruyucu kapalı";
    }

    [RelayCommand]
    private void ApplyScreenSaver()
    {
        try
        {
            _service.SetScreenSaver(SelectedSaver?.Path ?? "", SaverMinuteValues[SaverMinuteIndex] * 60, SaverSecure);
            ReadScreenSaver();
            Status = "Ekran koruyucu ayarları uygulandı";
        }
        catch (Exception ex)
        {
            Dialogs.Error("Ekran koruyucu ayarlanamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void PreviewScreenSaver()
    {
        if (SelectedSaver is { Path.Length: > 0 } saver) Open(saver.Path, "/s");
        else Dialogs.Info("Önizleme için listeden bir ekran koruyucu seçin.");
    }

    [RelayCommand] private void OpenScreenSaverDialog() => Open("control.exe", "desk.cpl,,1");

    // ================================================================== KİLİT VE PAROLA EKRANI

    [ObservableProperty] private string _lockSubtitle = "";
    [ObservableProperty] private int _autoLockIndex;
    [ObservableProperty] private bool _wakePassword = true;
    [ObservableProperty] private bool _wakePasswordSupported = true;
    [ObservableProperty] private string _lockImagePath = "";
    [ObservableProperty] private string _lockImageSubtitle = "";
    [ObservableProperty] private bool _hasForcedLockImage;

    private void ReadLock()
    {
        int seconds = _service.GetAutoLockSeconds();
        AutoLockIndex = Nearest(AutoLockMinutes, seconds <= 0 ? 0 : Math.Max(1, seconds / 60));
        LockSubtitle = seconds > 0 ? $"Otomatik kilit: {SecondsText(seconds)} hareketsizlikte" : "Otomatik kilit kapalı; bilgisayar başından kalkınca açık kalır";

        var image = _service.GetForcedLockImage();
        LockImagePath = "";
        LockImagePath = image;
        HasForcedLockImage = image.Length > 0;
        LockImageSubtitle = HasForcedLockImage ? "Sabitlenmiş resim: " + Path.GetFileName(image) : "Resim sabitlenmemiş; Windows'un kendi ayarı geçerli";
    }

    [RelayCommand]
    private async Task ApplyLockAsync()
    {
        try
        {
            int minutes = AutoLockMinutes[AutoLockIndex];
            _service.SetAutoLockSeconds(minutes * 60);
            await _service.SetLockDisplayTimeoutAsync(LockDisplaySeconds[LockDisplayIndex]);
            string wake = "";
            if (WakePasswordSupported)
            {
                try
                {
                    await _service.SetWakePasswordAsync(WakePassword);
                }
                catch
                {
                    wake = "  •  \"uyanınca parola\" bu bilgisayarda Ayarlar > Oturum açma seçenekleri'nden yapılır";
                }
            }
            ReadLock();
            Status = (minutes > 0 ? $"Otomatik kilit {MinuteText(minutes)} olarak ayarlandı; bilgisayar YENİDEN BAŞLATILINCA etkinleşir" : "Otomatik kilit kapatıldı (yeniden başlatınca)") + wake;
        }
        catch (Exception ex)
        {
            Dialogs.Error("Kilit ayarları uygulanamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void PickLockImage()
    {
        if (PickImage("Kilit ekranında görünecek resmi seçin") is not { } file) return;
        if (!Dialogs.Confirm("Bu resim kilit ekranına TÜM kullanıcılar için sabitlenecek.\n\n" +
                             "Sabitken Ayarlar > Kişiselleştirme > Kilit ekranı'ndaki resim seçeneği kilitlenir (\"bazı ayarlar kuruluşunuz tarafından yönetiliyor\" yazar). " +
                             "\"Sabitlemeyi Kaldır\" düğmesi her şeyi eski hâline döndürür.\n\nDevam edilsin mi?")) return;
        try
        {
            _service.SetForcedLockImage(file);
            ReadLock();
            Status = "Kilit ekranı resmi sabitlendi. Görmek için Win + L ile kilitleyin; görünmezse bilgisayarı yeniden başlatın.";
        }
        catch (Exception ex)
        {
            Dialogs.Error("Kilit ekranı resmi ayarlanamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void RemoveLockImage()
    {
        try
        {
            _service.RemoveForcedLockImage();
            ReadLock();
            Status = "Kilit ekranı resmi serbest bırakıldı; artık Ayarlar'dan seçilebilir";
        }
        catch (Exception ex)
        {
            Dialogs.Error("Kaldırılamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void LockNow()
    {
        try
        {
            PersonalizationService.LockNow();
        }
        catch (Exception ex)
        {
            Dialogs.Error("Kilitlenemedi: " + ex.Message);
        }
    }

    [RelayCommand] private void OpenLockScreenSettings() => Open("ms-settings:lockscreen");
    [RelayCommand] private void OpenSignInOptions() => Open("ms-settings:signinoptions");
    [RelayCommand] private void OpenUserAccounts() => Open("netplwiz.exe");
}
