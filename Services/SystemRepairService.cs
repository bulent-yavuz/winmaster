using System.Text;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// SFC, DISM, ağ sıfırlama, Windows Update sıfırlama ve simge önbelleği onarımı gibi işlemleri
/// çalıştırır; her satır çıktıyı anında (canlı) arayüze aktarır.
/// </summary>
public sealed class SystemRepairService
{
    /// <summary>Çıktısı yönlendirilmeden, kabuk üzerinden başlatılacak adım (ör. explorer.exe).</summary>
    private const string ShellStartMarker = "@shellstart";

    /// <summary>Arguments alanındaki PowerShell betiğini çalıştıran adım.</summary>
    private const string PowerShellMarker = "@powershell";

    public IReadOnlyList<RepairAction> Actions { get; } = new List<RepairAction>
    {
        new()
        {
            Id = "sfc",
            Category = "Sistem Dosyaları",
            Image = "onarim",
            Title = "SFC - Sistem Dosyalarını Tara ve Onar",
            Description = "Korunan Windows dosyalarını denetler, bozuk olanları önbellekteki sağlam kopyasıyla değiştirir.",
            Duration = "10-20 dk",
            Steps = new[] { new RepairStep("sfc.exe", "/scannow", UnicodeOutput: true) }
        },
        new()
        {
            Id = "dism_check",
            Category = "Sistem Dosyaları",
            Image = "saglik",
            Title = "DISM - Hızlı Sağlık Denetimi",
            Description = "Bileşen deposunda daha önce işaretlenmiş bir bozulma olup olmadığını saniyeler içinde bildirir.",
            Duration = "< 1 dk",
            Steps = new[] { new RepairStep("Dism.exe", "/Online /Cleanup-Image /CheckHealth") }
        },
        new()
        {
            Id = "dism_scan",
            Category = "Sistem Dosyaları",
            Image = "arama",
            Title = "DISM - Derin Tarama",
            Description = "Bileşen deposunu baştan sona tarar; onarım yapmaz, yalnızca bozulma olup olmadığını saptar.",
            Duration = "5-10 dk",
            Steps = new[] { new RepairStep("Dism.exe", "/Online /Cleanup-Image /ScanHealth") }
        },
        new()
        {
            Id = "dism_restore",
            Category = "Sistem Dosyaları",
            Image = "onarim",
            Title = "DISM - Windows Görüntüsünü Onar",
            Description = "Bozuk bileşenleri Windows Update üzerinden indirip onarır. SFC'nin onaramadığı durumlarda önce bu çalıştırılır.",
            Duration = "10-30 dk",
            Steps = new[] { new RepairStep("Dism.exe", "/Online /Cleanup-Image /RestoreHealth") }
        },
        new()
        {
            Id = "network",
            Category = "Ağ & İnternet",
            Image = "ag",
            Title = "Ağ Yığınını Sıfırla",
            Description = "Winsock kataloğunu ve TCP/IP ayarlarını sıfırlar, DNS önbelleğini temizler, WinHTTP proxy ayarını kaldırır. " +
                          "Elle girilmiş sabit IP/DNS ayarları silinebilir.",
            Duration = "< 1 dk",
            NeedsRestart = true,
            Steps = new[]
            {
                new RepairStep("netsh.exe", "winsock reset"),
                new RepairStep("netsh.exe", "int ip reset", IgnoreExitCode: true),
                new RepairStep("netsh.exe", "winhttp reset proxy"),
                new RepairStep("ipconfig.exe", "/flushdns")
            }
        },
        new()
        {
            Id = "wu_reset",
            Category = "Windows Update",
            Image = "guncelleme",
            Title = "Windows Update Bileşenlerini Sıfırla",
            Description = "Güncelleme servislerini durdurur, SoftwareDistribution ve catroot2 klasörlerini '.old' olarak yeniden adlandırır " +
                          "ve servisleri tekrar başlatır. Takılan / hata veren güncellemelerin klasik çözümüdür.",
            Duration = "1-2 dk",
            Steps = new[]
            {
                new RepairStep("net.exe", "stop wuauserv /y", IgnoreExitCode: true),
                new RepairStep("net.exe", "stop bits /y", IgnoreExitCode: true),
                new RepairStep("net.exe", "stop cryptsvc /y", IgnoreExitCode: true),
                new RepairStep("net.exe", "stop msiserver /y", IgnoreExitCode: true),
                new RepairStep("cmd.exe", "/c if exist \"%SystemRoot%\\SoftwareDistribution.old\" rd /s /q \"%SystemRoot%\\SoftwareDistribution.old\"", IgnoreExitCode: true),
                new RepairStep("cmd.exe", "/c if exist \"%SystemRoot%\\SoftwareDistribution\" ren \"%SystemRoot%\\SoftwareDistribution\" SoftwareDistribution.old"),
                new RepairStep("cmd.exe", "/c if exist \"%SystemRoot%\\System32\\catroot2.old\" rd /s /q \"%SystemRoot%\\System32\\catroot2.old\"", IgnoreExitCode: true),
                new RepairStep("cmd.exe", "/c if exist \"%SystemRoot%\\System32\\catroot2\" ren \"%SystemRoot%\\System32\\catroot2\" catroot2.old", IgnoreExitCode: true),
                new RepairStep("net.exe", "start cryptsvc", IgnoreExitCode: true),
                new RepairStep("net.exe", "start bits", IgnoreExitCode: true),
                new RepairStep("net.exe", "start wuauserv", IgnoreExitCode: true)
            }
        },
        new()
        {
            Id = "icon_cache",
            Category = "Görünüm & Simgeler",
            Image = "ekran",
            Title = "Simge Önbelleğini Yeniden Oluştur",
            Description = "Bozuk, beyaz ya da yanlış görünen simgeleri düzeltir. Dosya Gezgini kısa süreliğine kapanıp açılır; açık klasör pencereleri kapanır.",
            Duration = "< 1 dk",
            Steps = new[]
            {
                new RepairStep("taskkill.exe", "/f /im explorer.exe", IgnoreExitCode: true),
                new RepairStep("cmd.exe", "/c del /a /f /q \"%LocalAppData%\\IconCache.db\"", IgnoreExitCode: true),
                new RepairStep("cmd.exe", "/c del /a /f /q \"%LocalAppData%\\Microsoft\\Windows\\Explorer\\iconcache_*.db\"", IgnoreExitCode: true),
                new RepairStep(ShellStartMarker, "explorer.exe")
            }
        },
        new()
        {
            Id = "chkdsk",
            Category = "Disk",
            Image = "disk",
            Title = "Disk Hata Taraması (Çevrimiçi)",
            Description = "Sistem sürücüsünün dosya sistemini bilgisayarı yeniden başlatmadan tarar; bulunan sorunları bir sonraki açılışta onarılmak üzere işaretler.",
            Duration = "2-10 dk",
            Steps = new[] { new RepairStep("chkdsk.exe", Environment.GetEnvironmentVariable("SystemDrive") + " /scan") }
        },
        new()
        {
            Id = "store",
            Category = "Uygulamalar",
            Image = "uygulama",
            Title = "Microsoft Store'u Yeniden Kaydet",
            Description = "Açılmayan ya da hata veren Microsoft Store uygulamasını sisteme yeniden kaydeder.",
            Duration = "< 1 dk",
            Steps = new[]
            {
                new RepairStep(PowerShellMarker,
                    "Get-AppxPackage -AllUsers Microsoft.WindowsStore | ForEach-Object { " +
                    "Write-Output ('Yeniden kaydediliyor: ' + $_.PackageFullName); " +
                    "Add-AppxPackage -DisableDevelopmentMode -Register (Join-Path $_.InstallLocation 'AppXManifest.xml') }")
            }
        }
    };

    /// <summary>Onarımın tüm adımlarını sırayla çalıştırır. Tüm adımlar başarılıysa true döner.</summary>
    public async Task<bool> RunAsync(RepairAction action, Action<string> log, CancellationToken ct)
    {
        log($"══════ {action.Title} ══════");
        bool allOk = true;

        foreach (var step in action.Steps)
        {
            ct.ThrowIfCancellationRequested();

            if (step.File == ShellStartMarker)
            {
                log("> " + step.Arguments);
                bool isExplorer = step.Arguments.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
                if (isExplorer && await Task.Run(() => ProcessRunner.WaitForExplorer(1500), ct))
                    log("  Dosya Gezgini Windows tarafından yeniden başlatıldı.");
                else
                    ProcessRunner.ShellStart(step.Arguments);
                continue;
            }

            int code;
            if (step.File == PowerShellMarker)
            {
                log("> powershell: " + step.Arguments);
                code = await ProcessRunner.RunPowerShellAsync(step.Arguments, log, ct);
            }
            else
            {
                log($"> {step.File} {step.Arguments}");
                code = await ProcessRunner.RunAsync(step.File, step.Arguments, log, ct,
                    step.UnicodeOutput ? Encoding.Unicode : null);
            }

            if (code != 0)
            {
                if (step.IgnoreExitCode)
                {
                    log($"  (çıkış kodu {code} - bu adım için önemsiz)");
                }
                else
                {
                    allOk = false;
                    log($"  ! Adım hata koduyla bitti: {code} (0x{code:X})");
                }
            }
        }

        log(allOk ? "✔ İşlem tamamlandı." : "✖ İşlem tamamlandı ancak bazı adımlar hata verdi. Yukarıdaki çıktıyı inceleyin.");
        if (action.NeedsRestart) log("ℹ Değişikliklerin tam etkili olması için bilgisayarı yeniden başlatın.");
        log("");
        return allOk;
    }
}
