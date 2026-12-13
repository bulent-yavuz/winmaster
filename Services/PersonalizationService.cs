using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace WinMasterPro.Services;

/// <summary>Ekranın kapanma / uyku süreleri (saniye; 0 = hiçbir zaman, -1 = okunamadı).</summary>
public sealed record PowerTimeouts(int MonitorAc, int MonitorDc, int SleepAc, int SleepDc, int LockDisplayAc, int LockDisplayDc, bool? WakePassword);

public sealed record ScreenSaverState(bool Active, int TimeoutSeconds, bool Secure, string Path);

public sealed record ScreenSaverOption(string Name, string Path)
{
    public override string ToString() => Name;
}

/// <summary>
/// Görünüm ve kilit ayarları: masaüstü arka planı, ekranın kapanma ve uyku süreleri, ekran koruyucu,
/// hareketsizlikte otomatik kilit, uyanınca parola sorma, kilit ekranı resmi.
/// Kayıt defterine yazan her işlem önce yedek alır; güç ayarları Windows'un powercfg aracıyla yapılır.
/// </summary>
public sealed class PersonalizationService
{
    private const string DesktopKey = @"Control Panel\Desktop";
    private const string ColorsKey = @"Control Panel\Colors";
    private const string PolicySystemKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
    private const string LockCspKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\PersonalizationCSP";

    private readonly RegistryTweakService _registry;

    public PersonalizationService(RegistryTweakService registry)
    {
        _registry = registry;
    }

    // ================================================================== MASAÜSTÜ ARKA PLANI

    /// <summary>Yerleşim seçenekleri: ad, WallpaperStyle, TileWallpaper.</summary>
    public static readonly (string Name, string Style, string Tile)[] WallpaperStyles =
    {
        ("Doldur (ekranı kaplar, taşan kısım kırpılır)", "10", "0"),
        ("Sığdır (resmin tamamı görünür)", "6", "0"),
        ("Uzat (ekrana yayılır, oran bozulabilir)", "2", "0"),
        ("Döşe (yan yana tekrarlanır)", "0", "1"),
        ("Ortala (özgün boyutunda)", "0", "0"),
        ("Yay (birden çok ekrana tek resim)", "22", "0")
    };

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, StringBuilder? value, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, string? value, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint param, IntPtr value, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetSysColors(int count, int[] elements, int[] colors);

    private const uint SpiSetScreenSaveTimeout = 0x000F, SpiSetScreenSaveActive = 0x0011, SpiSetDeskWallpaper = 0x0014,
        SpiGetDeskWallpaper = 0x0073, SpiSetScreenSaveSecure = 0x0077, UpdateAndNotify = 0x03;

    public (string Path, int StyleIndex) GetWallpaper()
    {
        var buffer = new StringBuilder(520);
        SystemParametersInfo(SpiGetDeskWallpaper, (uint)buffer.Capacity, buffer, 0);

        int index = 0;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DesktopKey, false);
            var style = key?.GetValue("WallpaperStyle")?.ToString() ?? "10";
            var tile = key?.GetValue("TileWallpaper")?.ToString() ?? "0";
            int found = Array.FindIndex(WallpaperStyles, s => s.Style == style && s.Tile == tile);
            if (found >= 0) index = found;
        }
        catch
        {
            // varsayılan: Doldur
        }
        return (buffer.ToString(), index);
    }

    /// <summary>Arka plan resmini ve yerleşimini değiştirir; hemen uygulanır.</summary>
    public void SetWallpaper(string imagePath, int styleIndex)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("Resim bulunamadı.", imagePath);
        var style = WallpaperStyles[Math.Clamp(styleIndex, 0, WallpaperStyles.Length - 1)];

        _registry.CreateBackup(new[] { ("HKCU", DesktopKey, "WallPaper"), ("HKCU", DesktopKey, "WallpaperStyle"), ("HKCU", DesktopKey, "TileWallpaper") },
            "Masaüstü arka planı değiştirildi", "duvar_kagidi");

        using (var key = Registry.CurrentUser.CreateSubKey(DesktopKey, true))
        {
            key.SetValue("WallpaperStyle", style.Style, RegistryValueKind.String);
            key.SetValue("TileWallpaper", style.Tile, RegistryValueKind.String);
        }

        if (!SystemParametersInfo(SpiSetDeskWallpaper, 0, imagePath, UpdateAndNotify))
            throw new InvalidOperationException("Windows arka planı değiştirmeyi reddetti (hata " + Marshal.GetLastWin32Error() + "). Bir kuruluş ilkesi arka planı kilitlemiş olabilir.");
    }

    /// <summary>Resim yerine düz renk arka plan.</summary>
    public void SetSolidColor(byte r, byte g, byte b)
    {
        _registry.CreateBackup(new[] { ("HKCU", DesktopKey, "WallPaper"), ("HKCU", ColorsKey, "Background") },
            "Masaüstü düz renk yapıldı", "duvar_kagidi");

        using (var key = Registry.CurrentUser.CreateSubKey(ColorsKey, true))
            key.SetValue("Background", $"{r} {g} {b}", RegistryValueKind.String);

        SystemParametersInfo(SpiSetDeskWallpaper, 0, "", UpdateAndNotify);
        SetSysColors(1, new[] { 1 /* COLOR_DESKTOP */ }, new[] { r | (g << 8) | (b << 16) });
    }

    // ================================================================== EKRAN KAPANMA / UYKU SÜRELERİ

    /// <summary>
    /// powercfg çıktısındaki AC ve DC değerlerini ayıklar. Etiketler Windows'un diline göre değiştiği için
    /// metne değil sıraya bakılır: çıktıdaki SON iki onaltılık sayı prizdeki ve pildeki geçerli değerdir.
    /// </summary>
    public static (int Ac, int Dc) ParsePowerIndexes(string output)
    {
        var matches = Regex.Matches(output, @"0x([0-9a-fA-F]{8})\s*$", RegexOptions.Multiline);
        if (matches.Count < 2) return (-1, -1);
        int Value(Match m) => unchecked((int)uint.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        return (Value(matches[^2]), Value(matches[^1]));
    }

    private static async Task<(int Ac, int Dc)> QueryAsync(string subgroup, string setting)
    {
        var (code, output) = await ProcessRunner.CaptureAsync("powercfg.exe", $"/qh SCHEME_CURRENT {subgroup} {setting}");
        return code == 0 ? ParsePowerIndexes(output) : (-1, -1);
    }

    public async Task<PowerTimeouts> GetPowerAsync()
    {
        var monitor = await QueryAsync("SUB_VIDEO", "VIDEOIDLE");
        var sleep = await QueryAsync("SUB_SLEEP", "STANDBYIDLE");
        var lockDisplay = await QueryAsync("SUB_VIDEO", "VIDEOCONLOCK");
        var wake = await QueryAsync("SUB_NONE", "CONSOLELOCK");
        return new PowerTimeouts(monitor.Ac, monitor.Dc, sleep.Ac, sleep.Dc, lockDisplay.Ac, lockDisplay.Dc,
            wake.Ac < 0 ? null : wake.Ac != 0);
    }

    private static async Task RunAsync(string arguments, Action<string>? log)
    {
        var (code, output) = await ProcessRunner.CaptureAsync("powercfg.exe", arguments);
        log?.Invoke($"powercfg {arguments}" + (code == 0 ? "" : $"  ->  HATA {code}: {output.Trim()}"));
        if (code != 0) throw new InvalidOperationException($"powercfg {arguments} başarısız oldu: {output.Trim()}");
    }

    /// <summary>Ekranın kapanma ve bilgisayarın uykuya geçme sürelerini ayarlar (dakika; 0 = hiçbir zaman).</summary>
    public async Task SetTimeoutsAsync(int monitorAcMinutes, int monitorDcMinutes, int sleepAcMinutes, int sleepDcMinutes, Action<string>? log = null)
    {
        await RunAsync($"/change monitor-timeout-ac {monitorAcMinutes}", log);
        await RunAsync($"/change monitor-timeout-dc {monitorDcMinutes}", log);
        await RunAsync($"/change standby-timeout-ac {sleepAcMinutes}", log);
        await RunAsync($"/change standby-timeout-dc {sleepDcMinutes}", log);
    }

    /// <summary>Bilgisayar KİLİTLİYKEN ekranın kaç saniye sonra kapanacağı (Windows varsayılanı 60 sn).</summary>
    public async Task SetLockDisplayTimeoutAsync(int seconds, Action<string>? log = null)
    {
        await RunAsync($"/setacvalueindex SCHEME_CURRENT SUB_VIDEO VIDEOCONLOCK {seconds}", log);
        await RunAsync($"/setdcvalueindex SCHEME_CURRENT SUB_VIDEO VIDEOCONLOCK {seconds}", log);
        await RunAsync("/setactive SCHEME_CURRENT", log);
    }

    /// <summary>Uykudan uyanınca parola sorulsun mu?</summary>
    public async Task SetWakePasswordAsync(bool require, Action<string>? log = null)
    {
        int value = require ? 1 : 0;
        await RunAsync($"/setacvalueindex SCHEME_CURRENT SUB_NONE CONSOLELOCK {value}", log);
        await RunAsync($"/setdcvalueindex SCHEME_CURRENT SUB_NONE CONSOLELOCK {value}", log);
        await RunAsync("/setactive SCHEME_CURRENT", log);
    }

    // ================================================================== EKRAN KORUYUCU

    public List<ScreenSaverOption> GetScreenSavers()
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["scrnsave.scr"] = "Boş (siyah ekran)", ["Mystify.scr"] = "Gizem (Mystify)", ["Bubbles.scr"] = "Baloncuklar",
            ["Ribbons.scr"] = "Şeritler", ["PhotoScreensaver.scr"] = "Fotoğraflar", ["ssText3d.scr"] = "3B Metin"
        };
        var list = new List<ScreenSaverOption> { new("(Ekran koruyucu yok)", "") };
        try
        {
            foreach (var file in Directory.GetFiles(Environment.SystemDirectory, "*.scr").OrderBy(f => f))
            {
                var name = Path.GetFileName(file);
                list.Add(new ScreenSaverOption(known.TryGetValue(name, out var title) ? title : Path.GetFileNameWithoutExtension(name), file));
            }
        }
        catch
        {
            // liste yalnızca "yok" seçeneğiyle kalır
        }
        return list;
    }

    public ScreenSaverState GetScreenSaver()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DesktopKey, false);
            string Text(string name) => key?.GetValue(name)?.ToString() ?? "";
            var path = Text("SCRNSAVE.EXE");
            int.TryParse(Text("ScreenSaveTimeOut"), out var timeout);
            return new ScreenSaverState(Text("ScreenSaveActive") == "1" && path.Length > 0, timeout <= 0 ? 600 : timeout, Text("ScreenSaverIsSecure") == "1", path);
        }
        catch
        {
            return new ScreenSaverState(false, 600, false, "");
        }
    }

    /// <summary>Ekran koruyucuyu ayarlar. path boşsa ekran koruyucu kapatılır.</summary>
    public void SetScreenSaver(string path, int timeoutSeconds, bool secure)
    {
        bool active = path.Length > 0;
        _registry.CreateBackup(new[]
        {
            ("HKCU", DesktopKey, "SCRNSAVE.EXE"), ("HKCU", DesktopKey, "ScreenSaveActive"),
            ("HKCU", DesktopKey, "ScreenSaveTimeOut"), ("HKCU", DesktopKey, "ScreenSaverIsSecure")
        }, "Ekran koruyucu ayarları değiştirildi", "ekran_koruyucu");

        using (var key = Registry.CurrentUser.CreateSubKey(DesktopKey, true))
        {
            if (active) key.SetValue("SCRNSAVE.EXE", path, RegistryValueKind.String);
            else key.DeleteValue("SCRNSAVE.EXE", false);
            key.SetValue("ScreenSaveActive", active ? "1" : "0", RegistryValueKind.String);
            key.SetValue("ScreenSaveTimeOut", timeoutSeconds.ToString(CultureInfo.InvariantCulture), RegistryValueKind.String);
            key.SetValue("ScreenSaverIsSecure", secure && active ? "1" : "0", RegistryValueKind.String);
        }

        // Oturumu kapatıp açmayı beklemeden etkinleşsin.
        SystemParametersInfo(SpiSetScreenSaveTimeout, (uint)timeoutSeconds, IntPtr.Zero, UpdateAndNotify);
        SystemParametersInfo(SpiSetScreenSaveActive, active ? 1u : 0u, IntPtr.Zero, UpdateAndNotify);
        SystemParametersInfo(SpiSetScreenSaveSecure, secure && active ? 1u : 0u, IntPtr.Zero, UpdateAndNotify);
    }

    // ================================================================== OTOMATİK KİLİT

    /// <summary>Hareketsizlikte otomatik kilitlenme süresi (saniye); 0 = kapalı.</summary>
    public int GetAutoLockSeconds()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(PolicySystemKey, false);
            return key?.GetValue("InactivityTimeoutSecs") is int seconds ? seconds : 0;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Klavye ve fareye dokunulmadığında bilgisayarı kendiliğinden kilitler (Windows'un "etkileşimli oturum:
    /// makine hareketsizlik sınırı" güvenlik seçeneği). Bilgisayar yeniden başlatılınca etkinleşir.
    /// </summary>
    public void SetAutoLockSeconds(int seconds)
    {
        _registry.CreateBackup(new[] { ("HKLM", PolicySystemKey, "InactivityTimeoutSecs") }, "Otomatik kilit süresi değiştirildi", "otomatik_kilit");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.CreateSubKey(PolicySystemKey, true);
        if (seconds > 0) key.SetValue("InactivityTimeoutSecs", seconds, RegistryValueKind.DWord);
        else key.DeleteValue("InactivityTimeoutSecs", false);
    }

    public static void LockNow() => ProcessRunner.ShellStart("rundll32.exe", "user32.dll,LockWorkStation");

    // ================================================================== KİLİT EKRANI RESMİ

    private static string LockImageDir
    {
        get
        {
            var dir = Path.Combine(AppPaths.RootDir, "KilitEkrani");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Uygulamanın sabitlediği kilit ekranı resmi (yoksa boş).</summary>
    public string GetForcedLockImage()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(LockCspKey, false);
            return key?.GetValue("LockScreenImagePath")?.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// Kilit ekranı resmini tüm kullanıcılar için sabitler (Windows'un cihaz yönetimi anahtarıyla). Resim
    /// ProgramData altına kopyalanır ki özgün dosya silinse de çalışsın. Bu ayar etkinken Ayarlar'daki kilit
    /// ekranı resmi seçeneği kilitlenir; <see cref="RemoveForcedLockImage"/> eski hâline döndürür.
    /// Microsoft bu anahtarı Pro, Enterprise ve Education sürümleri için belgeler; Home'da çalışmayabilir.
    /// </summary>
    public string SetForcedLockImage(string imagePath)
    {
        if (!File.Exists(imagePath)) throw new FileNotFoundException("Resim bulunamadı.", imagePath);
        var target = Path.Combine(LockImageDir, "kilit-ekrani" + Path.GetExtension(imagePath).ToLowerInvariant());
        File.Copy(imagePath, target, true);

        BackupLockKey("Kilit ekranı resmi sabitlendi");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.CreateSubKey(LockCspKey, true);
        key.SetValue("LockScreenImagePath", target, RegistryValueKind.String);
        key.SetValue("LockScreenImageUrl", target, RegistryValueKind.String);
        key.SetValue("LockScreenImageStatus", 1, RegistryValueKind.DWord);
        return target;
    }

    public void RemoveForcedLockImage()
    {
        BackupLockKey("Kilit ekranı resmi serbest bırakıldı");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(LockCspKey, true);
        if (key == null) return;
        foreach (var name in new[] { "LockScreenImagePath", "LockScreenImageUrl", "LockScreenImageStatus" }) key.DeleteValue(name, false);
    }

    private void BackupLockKey(string title) =>
        _registry.CreateBackup(new[] { ("HKLM", LockCspKey, "LockScreenImagePath"), ("HKLM", LockCspKey, "LockScreenImageUrl"), ("HKLM", LockCspKey, "LockScreenImageStatus") },
            title, "kilit_ekrani");
}
