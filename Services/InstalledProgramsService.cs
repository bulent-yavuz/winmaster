using System.IO;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Bilgisayarda kurulu programları kayıt defterinden okur (Denetim Masası'ndaki "Programlar" listesinin kaynağı):
/// ad, sürüm, yayıncı, kurulum tarihi, boyut, 32/64 bit. Her programı ne işe yaradığına göre sınıflandırır ve
/// şu anda çalışıp çalışmadığını gösterir. Store uygulamaları Debloat sekmesindedir.
/// </summary>
public sealed class InstalledProgramsService
{
    /// <summary>Kategori, görsel, ne işe yaradığı ve ad/yayıncıda aranacak anahtar sözcükler. Sıra önemlidir: ilk eşleşen kazanır.</summary>
    private static readonly (string Category, string Image, string Purpose, string[] Keys)[] Rules =
    {
        ("Sistem Bileşenleri ve Çalışma Kitaplıkları", "servis", "Başka programların çalışmak için ihtiyaç duyduğu altyapı. Tek başına kullanılmaz; kaldırılırsa ona bağlı programlar açılmayabilir.",
            new[] { "visual c++", "redistributable", ".net ", "dotnet", "runtime", "directx", "webview2", "java", "jre", "jdk", "openal", "physx", "vulkan", "windows sdk", "windows software development kit", "vcredist", "msxml", "silverlight", "update health", "windows desktop runtime", "asp.net", "crystal reports runtime", "access database engine", "sql server native client", "odbc driver", "ole db driver", "clr types" }),
        ("Sürücüler ve Donanım Yazılımları", "surucu", "Bir donanımın (ekran kartı, ses, yazıcı, ağ kartı...) çalışmasını sağlayan sürücü ya da üreticinin yardımcı yazılımı.",
            new[] { "driver", "sürücü", "nvidia", "geforce", "radeon", "amd software", "amd chipset", "intel(r)", "intel®", "realtek", "chipset", "synaptics", "elan", "canon", "epson", "hp smart", "hp laserjet", "hp deskjet", "brother", "samsung printer", "logitech", "razer", "corsair", "steelseries", "wacom", "bluetooth", "thunderbolt", "dolby", "nahimic", "waves maxx", "generic plus", "scangear", "mf scan" }),
        ("Muhasebe, ERP ve Resmî İşlemler", "rapor", "Muhasebe, ticari yazılım, e-fatura / e-defter, bordro ya da resmî kurum (GİB, SGK, e-imza) işlemleri için kullanılan program.",
            new[] { "logo", "logo tiger", "logo go", "netsis", "mikro", "eta", "luca", "zirve", "paraşüt", "parasut", "nebim", "akınsoft", "akinsoft", "datasoft", "uyumsoft", "e-fatura", "efatura", "e-defter", "edefter", "e-imza", "eimza", "arksigner", "akis", "safesign", "e-güven", "tubitak", "beyanname", "bdp", "gib", "sgk", "bordro", "muhasebe", "erp", "sap", "quickbooks" }),
        ("Veritabanı ve Sunucu", "disk", "Verileri saklayan ve başka programlara sunan veritabanı ya da sunucu yazılımı. Ticari programlar çoğunlukla buna bağlıdır.",
            new[] { "sql server", "mysql", "postgresql", "mariadb", "mongodb", "oracle", "firebird", "sqlite", "redis", "iis", "apache", "nginx", "xampp", "wamp", "management studio" }),
        ("Yazılım Geliştirme", "terminal", "Program yazmak, derlemek ve sürümlemek için kullanılan geliştirici aracı.",
            new[] { "visual studio", "vs code", "vscode", "jetbrains", "rider", "intellij", "pycharm", "android studio", "git", "github", "node.js", "nodejs", "python", "flutter", "dart", "docker", "postman", "unity", "notepad++", "sublime", "cmake", "powershell 7", "windows terminal", "wsl", "nuget", "yarn", "anaconda", "eclipse", "xamarin" }),
        ("Güvenlik ve VPN", "guvenlik_duvari", "Virüs koruması, güvenlik duvarı, VPN ya da parola yöneticisi.",
            new[] { "antivirus", "anti-virus", "kaspersky", "eset", "avast", "avg", "bitdefender", "norton", "mcafee", "malwarebytes", "defender", "trend micro", "sophos", "vpn", "openvpn", "wireguard", "forticlient", "berqnet", "globalprotect", "anyconnect", "bitwarden", "keepass", "1password", "lastpass", "firewall" }),
        ("İnternet Tarayıcıları", "ag", "İnternet sitelerinde gezinmek için kullanılan tarayıcı.",
            new[] { "google chrome", "mozilla firefox", "microsoft edge", "opera stable", "opera gx", "opera browser", "brave", "vivaldi", "yandex", "tor browser", "safari" }),
        ("Ofis ve Belge", "rapor", "Yazı, tablo, sunum, PDF ve not işleri için kullanılan program.",
            new[] { "microsoft office", "microsoft 365", "office 16", "word", "excel", "powerpoint", "outlook", "onenote", "microsoft access", "libreoffice", "openoffice", "wps office", "adobe acrobat", "acrobat reader", "foxit", "pdf", "sumatra", "nitro", "notion", "evernote", "obsidian" }),
        ("İletişim ve Toplantı", "kullanici", "Mesajlaşma, görüntülü görüşme, e-posta ya da uzaktan toplantı programı.",
            new[] { "whatsapp", "telegram", "skype", "zoom", "microsoft teams", "teams", "discord", "slack", "signal", "viber", "thunderbird", "webex", "google meet", "bip" }),
        ("Uzak Bağlantı ve Destek", "vpn", "Başka bir bilgisayara uzaktan bağlanmak ya da uzaktan destek almak için kullanılan program.",
            new[] { "anydesk", "teamviewer", "rustdesk", "ammyy", "ultraviewer", "vnc", "remote desktop", "alpemix", "supremo", "parsec", "putty", "winscp", "filezilla", "mobaxterm" }),
        ("Bulut ve Yedekleme", "yedek", "Dosyaları internetteki depolama alanıyla eşitleyen ya da yedeğini alan program.",
            new[] { "onedrive", "google drive", "dropbox", "icloud", "yandex.disk", "megasync", "synology", "qnap", "acronis", "veeam", "macrium", "backup", "yedek", "nextcloud" }),
        ("Resim, Tasarım ve Çizim", "resim", "Fotoğraf düzenleme, grafik tasarım, teknik çizim ya da 3B modelleme programı.",
            new[] { "photoshop", "illustrator", "indesign", "lightroom", "adobe", "corel", "gimp", "inkscape", "paint.net", "autocad", "autodesk", "sketchup", "solidworks", "blender", "figma", "canva", "irfanview", "faststone", "xnview", "krita", "ideCAD", "sta4cad", "netcad", "revit", "3ds max" }),
        ("Müzik, Video ve Medya", "ses", "Müzik ve video oynatma, kayıt, düzenleme ya da yayın programı.",
            new[] { "vlc", "media player", "k-lite", "codec", "spotify", "itunes", "winamp", "foobar", "audacity", "obs studio", "premiere", "after effects", "davinci", "handbrake", "camtasia", "kmplayer", "potplayer", "aimp", "shotcut", "capcut", "youtube", "netflix" }),
        ("Oyunlar ve Oyun Platformları", "oyun", "Oyun ya da oyun indirme / başlatma platformu.",
            new[] { "steam", "epic games", "origin", "ea app", "ubisoft", "battle.net", "riot", "valorant", "league of legends", "gog", "minecraft", "xbox", "rockstar", "game", "oyun" }),
        ("Sıkıştırma ve Dosya Araçları", "gezgin", "Arşiv açma / sıkıştırma, dosya yönetimi, disk ve temizlik araçları.",
            new[] { "winrar", "7-zip", "winzip", "peazip", "total commander", "everything", "ccleaner", "treesize", "windirstat", "crystaldisk", "rufus", "daemon tools", "poweriso", "ultraiso", "recuva", "defraggler", "teracopy", "winmaster" }),
        ("Microsoft ve Windows Bileşenleri", "bilgisayar", "Microsoft'un Windows ile birlikte gelen ya da onu tamamlayan bileşeni.",
            new[] { "microsoft", "windows" })
    };

    public Task<List<InstalledProgram>> GetProgramsAsync(CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var list = new List<InstalledProgram>();
            const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
            Read(RegistryHive.LocalMachine, RegistryView.Registry64, path, "64 bit", "Tüm kullanıcılar", list);
            Read(RegistryHive.LocalMachine, RegistryView.Registry32, path, "32 bit", "Tüm kullanıcılar", list);
            Read(RegistryHive.CurrentUser, RegistryView.Default, path, "Kullanıcıya özel", "Yalnızca bu kullanıcı", list);
            ct.ThrowIfCancellationRequested();

            // Aynı program iki kayıtla görünebilir (ör. hem 32 hem 64 bit kaydı): ad + sürüm ile tekilleştir.
            var unique = list.GroupBy(p => (p.Name.ToLowerInvariant(), p.Version))
                .Select(g => g.OrderByDescending(p => p.UninstallCommand.Length > 0).ThenByDescending(p => p.SizeBytes).First())
                .ToList();

            var running = RunningFolders();
            foreach (var program in unique)
            {
                Classify(program);
                if (program.InstallLocation.Length > 3)
                {
                    var prefix = program.InstallLocation.TrimEnd('\\') + "\\";
                    program.IsRunning = running.Any(r => r.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                }
            }
            return unique.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }, ct);
    }

    private static void Read(RegistryHive hive, RegistryView view, string path, string architecture, string scope, List<InstalledProgram> list)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(path, false);
            if (uninstall == null) return;

            foreach (var name in uninstall.GetSubKeyNames())
            {
                try
                {
                    using var key = uninstall.OpenSubKey(name, false);
                    if (key == null) continue;
                    string Text(string value) => key.GetValue(value)?.ToString()?.Trim() ?? "";

                    var display = Text("DisplayName");
                    if (display.Length == 0) continue;
                    // Güncelleme ve yama kayıtları program değildir.
                    if (Text("ParentKeyName").Length > 0 || Text("ReleaseType") is "Update" or "Hotfix" or "Security Update") continue;
                    if (name.StartsWith("KB", StringComparison.OrdinalIgnoreCase) && name.Length <= 10) continue;

                    DateTime? installed = null;
                    if (DateTime.TryParseExact(Text("InstallDate"), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                        installed = date;

                    var location = Text("InstallLocation").Trim('"');
                    if (installed == null && location.Length > 3)
                    {
                        try
                        {
                            if (Directory.Exists(location)) installed = Directory.GetCreationTime(location);
                        }
                        catch
                        {
                            // tarih okunamadı
                        }
                    }

                    long size = key.GetValue("EstimatedSize") is int kb && kb > 0 ? kb * 1024L : 0;
                    var command = Text("UninstallString");
                    // MSI paketlerinde /I "değiştir" penceresini açar; kaldırmak için /X gerekir.
                    if (command.StartsWith("MsiExec", StringComparison.OrdinalIgnoreCase))
                        command = command.Replace("/I{", "/X{", StringComparison.OrdinalIgnoreCase);

                    list.Add(new InstalledProgram
                    {
                        Name = display,
                        Version = Text("DisplayVersion"),
                        Publisher = Text("Publisher"),
                        InstallDate = installed,
                        SizeBytes = size,
                        InstallLocation = location,
                        UninstallCommand = command,
                        Architecture = architecture,
                        Scope = scope,
                        IsSystemComponent = key.GetValue("SystemComponent") is int flag && flag == 1,
                        HelpLink = Text("URLInfoAbout").Length > 0 ? Text("URLInfoAbout") : Text("HelpLink")
                    });
                }
                catch
                {
                    // tek kayıt okunamadı
                }
            }
        }
        catch
        {
            // anahtar okunamadı
        }
    }

    /// <summary>Çalışan süreçlerin exe yolları (yetki yetmeyen sistem süreçleri atlanır).</summary>
    private static List<string> RunningFolders()
    {
        var paths = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                var file = process.MainModule?.FileName;
                if (!string.IsNullOrEmpty(file)) paths.Add(file);
            }
            catch
            {
                // korumalı süreç
            }
            finally
            {
                process.Dispose();
            }
        }
        return paths;
    }

    public static void Classify(InstalledProgram program)
    {
        var text = (program.Name + " | " + program.Publisher).ToLowerInvariant() + " ";
        foreach (var rule in Rules)
        {
            if (!rule.Keys.Any(k => Matches(text, k.ToLowerInvariant()))) continue;
            program.Category = rule.Category;
            program.Image = rule.Image;
            program.Purpose = rule.Purpose;
            return;
        }
        program.Category = "Diğer Programlar";
        program.Image = "uygulama";
        program.Purpose = "Bu program bilinen bir gruba girmiyor. Ne işe yaradığını öğrenmek için \"İnternette Ara\" düğmesini kullanın.";
    }

    /// <summary>
    /// Kısa anahtarlar (5 harfe kadar) yalnızca sözcük BAŞINDA aranır; yoksa "git", "Digital" sözcüğünün
    /// içinde de bulunur ve program yanlış gruba düşerdi. Uzun anahtarlar her yerde aranır.
    /// </summary>
    private static bool Matches(string text, string key)
    {
        for (int i = text.IndexOf(key, StringComparison.Ordinal); i >= 0; i = text.IndexOf(key, i + 1, StringComparison.Ordinal))
        {
            if (key.Length > 5 || i == 0 || !char.IsLetterOrDigit(text[i - 1])) return true;
        }
        return false;
    }

    public static IReadOnlyList<(string Category, string Image)> CategoryOrder =>
        Rules.Select(r => (r.Category, r.Image)).Append(("Diğer Programlar", "uygulama")).ToList();

    /// <summary>Programın kendi kaldırıcısını başlatır ve bitmesini bekler.</summary>
    public async Task<int> UninstallAsync(InstalledProgram program, CancellationToken ct = default)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"" + program.UninstallCommand + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Kaldırıcı başlatılamadı.");
        await process.WaitForExitAsync(ct);
        return process.ExitCode;
    }

    /// <summary>Listeyi Excel'in açabileceği CSV olarak Masaüstü'ne yazar; dosya yolunu döndürür.</summary>
    public string ExportCsv(IEnumerable<InstalledProgram> programs)
    {
        static string Cell(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
        var sb = new StringBuilder();
        sb.AppendLine("Program;Sürüm;Yayıncı;Kategori;Kurulum Tarihi;Boyut;Mimari;Kapsam;Kurulum Klasörü");
        foreach (var p in programs)
            sb.AppendLine(string.Join(";", Cell(p.Name), Cell(p.Version), Cell(p.Publisher), Cell(p.Category),
                Cell(p.InstallDate?.ToString("dd.MM.yyyy") ?? ""), Cell(p.SizeBytes > 0 ? Format.Bytes(p.SizeBytes) : ""),
                Cell(p.Architecture), Cell(p.Scope), Cell(p.InstallLocation)));

        var file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            $"Kurulu-Programlar-{Environment.MachineName}-{DateTime.Now:yyyyMMdd-HHmm}.csv");
        File.WriteAllText(file, sb.ToString(), new UTF8Encoding(true));
        return file;
    }
}
