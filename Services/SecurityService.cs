using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Ağ güvenliği: bu bilgisayarın dışarıya açık portlarını değerlendirir, Windows Güvenlik Duvarı'nda
/// port engeller, modemin (ağ geçidinin) açık servislerini tarar, VPN durumunu ve ağdaki
/// güvenlik duvarı cihazını (ör. Berqnet) inceler.
/// </summary>
public sealed class SecurityService
{
    private const string RulePrefix = "WinMasterPro Engel";

    // ================================================================== PORT BİLGİ BANKASI

    private sealed record PortFact(string Name, string Level, string Why, string HowToClose);

    private static readonly Dictionary<int, PortFact> Facts = new()
    {
        [21] = new("FTP dosya aktarımı", "Yüksek", "Parola ve dosyalar şifresiz gider; parola deneme saldırılarının sık hedefidir.", "FTP sunucusunu kullanmıyorsanız kaldırın; gerekiyorsa SFTP kullanın."),
        [22] = new("SSH uzak erişim", "Orta", "İnternete açık SSH portları sürekli parola denemesine maruz kalır.", "OpenSSH Sunucusu'nu kullanmıyorsanız Ayarlar > İsteğe bağlı özellikler'den kaldırın."),
        [23] = new("Telnet", "Yüksek", "Tümüyle şifresizdir; parolalar ağda açık okunur.", "Telnet sunucusunu kapatın; hiçbir koşulda internete açmayın."),
        [25] = new("SMTP e-posta sunucusu", "Orta", "Açık bırakılan posta sunucuları istenmeyen e-posta göndermek için kötüye kullanılır.", "Posta sunucusu çalıştırmıyorsanız ilgili servisi durdurun."),
        [53] = new("DNS sunucusu", "Orta", "İnternete açık DNS, yansıtma (amplification) saldırılarında kullanılabilir.", "DNS sunucusu rolüne ihtiyacınız yoksa servisi kapatın."),
        [80] = new("Web sunucusu (HTTP)", "Orta", "Bir web sunucusu ya da yönetim paneli çalışıyor; şifresizdir.", "IIS / web sunucusu yazılımını kullanmıyorsanız durdurun."),
        [135] = new("Windows RPC", "Yüksek", "Windows'un uzaktan yönetim altyapısıdır; geçmişte solucanların yayılma yolu olmuştur.", "Kapatılamaz; güvenlik duvarında yerel ağ dışına kapalı tutun ve modemde asla yönlendirmeyin."),
        [137] = new("NetBIOS ad hizmeti", "Yüksek", "Bilgisayar ve paylaşım adlarını ağa duyurur.", "Bağdaştırıcı ayarları > IPv4 > Gelişmiş > WINS > 'TCP/IP üzerinden NetBIOS'u devre dışı bırak'."),
        [138] = new("NetBIOS veri birimi", "Yüksek", "Eski Windows ağ paylaşımı altyapısıdır.", "NetBIOS'u bağdaştırıcı ayarlarından devre dışı bırakın."),
        [139] = new("NetBIOS oturum (dosya paylaşımı)", "Yüksek", "Eski dosya/yazıcı paylaşımı; internete açık olması ciddi risktir.", "Dosya ve yazıcı paylaşımını kullanmıyorsanız kapatın."),
        [443] = new("Web sunucusu (HTTPS)", "Düşük", "Şifreli bir web servisi çalışıyor.", "Hangi programın açtığını denetleyin; tanımıyorsanız kapatın."),
        [445] = new("SMB dosya paylaşımı", "Yüksek", "WannaCry gibi fidye yazılımları bu port üzerinden yayıldı. İnternete asla açılmamalıdır.", "Denetim Masası > Ağ ve Paylaşım Merkezi > Gelişmiş paylaşım ayarları > 'Dosya ve yazıcı paylaşımını kapat'."),
        [1433] = new("Microsoft SQL Server", "Yüksek", "Veritabanı sunucusu. İnternete açık SQL portları fidye yazılımı ve veri hırsızlığının başlıca hedefidir.", "SQL Server Configuration Manager'da TCP/IP'yi yalnızca gereken adreslerle sınırlayın; uzaktan erişim gerekiyorsa VPN üzerinden verin, modemde port açmayın."),
        [1434] = new("SQL Server Browser", "Yüksek", "SQL Server örneklerini ağa duyurur; saldırganın hedef bulmasını kolaylaştırır.", "SQL Server Browser servisini kullanmıyorsanız durdurup devre dışı bırakın."),
        [1723] = new("PPTP VPN", "Orta", "Eski ve kırılabilir bir VPN protokolüdür.", "PPTP yerine IKEv2, SSL VPN ya da WireGuard kullanın."),
        [1900] = new("SSDP / UPnP keşfi", "Orta", "Cihaz keşfi içindir; internete açık olursa yansıtma saldırılarında kullanılır.", "Ağ profilini 'Genel' yapın ya da 'SSDP Bulma' servisini durdurun."),
        [2869] = new("UPnP olay bildirimi", "Düşük", "Ağdaki cihazların durum bildirimleri içindir.", "Ağ keşfini kapatırsanız kapanır."),
        [3306] = new("MySQL / MariaDB", "Yüksek", "Veritabanı sunucusu; internete açık bırakılmamalıdır.", "Yapılandırmada bind-address=127.0.0.1 yapın ya da güvenlik duvarında engelleyin."),
        [3389] = new("Uzak Masaüstü (RDP)", "Yüksek", "İnternete açık RDP, fidye yazılımı saldırılarının en yaygın giriş kapısıdır.", "Ayarlar > Sistem > Uzak Masaüstü > Kapalı. Uzaktan erişim gerekiyorsa yalnızca VPN üzerinden kullanın."),
        [5000] = new("UPnP cihaz servisi", "Orta", "UPnP denetim noktası.", "Kullanmıyorsanız ilgili programı kapatın."),
        [5040] = new("Bağlı Cihazlar Platformu", "Düşük", "Windows'un cihazlar arası deneyim servisi.", "Normaldir; güvenlik duvarı yerel ağla sınırlar."),
        [5353] = new("mDNS (yerel ad çözümü)", "Düşük", "Yerel ağda yazıcı ve cihaz keşfi içindir.", "Normaldir; yalnızca yerel ağda çalışır."),
        [5355] = new("LLMNR (yerel ad çözümü)", "Orta", "Yerel ağda ad zehirleme saldırılarında kötüye kullanılabilir.", "gpedit > Bilgisayar > Yönetim Şablonları > Ağ > DNS İstemcisi > 'Çok noktaya yayın ad çözümlemesini kapat'."),
        [5357] = new("Web Hizmetleri Bulma (WSD)", "Düşük", "Ağdaki yazıcı ve cihazları bulmak içindir.", "Ağ profilini 'Genel' yaparsanız kapanır."),
        [5432] = new("PostgreSQL", "Yüksek", "Veritabanı sunucusu; internete açık bırakılmamalıdır.", "postgresql.conf içinde listen_addresses='localhost' yapın."),
        [5900] = new("VNC uzak masaüstü", "Yüksek", "Çoğu VNC kurulumu zayıf parolalı ve şifresizdir.", "VNC sunucusunu kapatın ya da yalnızca VPN üzerinden kullanın."),
        [5985] = new("Windows Uzaktan Yönetim (WinRM)", "Yüksek", "PowerShell ile uzaktan komut çalıştırma kapısıdır.", "Yönetici PowerShell: Disable-PSRemoting -Force"),
        [5986] = new("Windows Uzaktan Yönetim (HTTPS)", "Yüksek", "PowerShell ile uzaktan komut çalıştırma kapısıdır.", "Yönetici PowerShell: Disable-PSRemoting -Force"),
        [6379] = new("Redis", "Yüksek", "Varsayılan kurulumda parolasızdır.", "Yalnızca 127.0.0.1'e bağlayın."),
        [7680] = new("Teslim İyileştirme (güncelleme paylaşımı)", "Düşük", "Windows güncellemelerini diğer bilgisayarlarla paylaşır.", "İnce Ayarlar > Ağ & Güncelleme > 'Güncellemelerin diğer bilgisayarlara dağıtımını kapat'."),
        [8080] = new("Web sunucusu / yönetim paneli", "Orta", "Alternatif web portu; çoğunlukla bir yönetim arayüzüdür.", "Hangi programın açtığını denetleyin."),
        [8443] = new("Web yönetim paneli (HTTPS)", "Orta", "Alternatif şifreli web portu.", "Hangi programın açtığını denetleyin."),
        [27017] = new("MongoDB", "Yüksek", "Varsayılan kurulumda kimlik doğrulama kapalıdır.", "Yalnızca 127.0.0.1'e bağlayın ve kimlik doğrulamayı açın.")
    };

    private static PortFact FactFor(int port, string process)
    {
        if (Facts.TryGetValue(port, out var fact)) return fact;
        if (port >= 49152)
            return new PortFact("Dinamik port", "Düşük", $"'{process}' programının geçici olarak açtığı port.", "Programı tanımıyorsanız araştırın; tanıyorsanız işlem gerekmez.");
        return new PortFact("Tanımlanmamış servis", "Düşük", $"'{process}' programı bu portta bağlantı bekliyor.", "Programı tanımıyorsanız Başlangıç sekmesinden kaynağını bulun.");
    }

    private static string GeneralSteps(string howToClose, string protocol, int port) =>
        $"1) {howToClose}\n" +
        $"2) Kapatamıyorsanız aşağıdaki düğmeyle Windows Güvenlik Duvarı'nda {protocol} {port} portuna gelen bağlantıları engelleyin.\n" +
        "3) Modemde bu porta yönlendirme (port forwarding) ya da DMZ tanımlı olmadığını denetleyin.\n" +
        "4) Evde/iş yerinde değilseniz ağ profilini 'Genel' yapın: Ayarlar > Ağ ve İnternet > bağlantı > Ağ profili türü.";

    // ================================================================== BU BİLGİSAYAR

    /// <summary>Windows Güvenlik Duvarı profillerinin açık/kapalı durumu ve etkin ağın türü.</summary>
    public async Task<List<InfoPair>> GetFirewallStatusAsync()
    {
        var list = new List<InfoPair>();
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            const string basePath = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
            foreach (var (key, label) in new[]
                     {
                         ("StandardProfile", "Güvenlik duvarı - Özel ağ (ev / iş)"),
                         ("PublicProfile", "Güvenlik duvarı - Genel ağ"),
                         ("DomainProfile", "Güvenlik duvarı - Etki alanı")
                     })
            {
                using var profile = root.OpenSubKey(basePath + key, false);
                bool on = Convert.ToInt32(profile?.GetValue("EnableFirewall", 0) ?? 0) != 0;
                list.Add(new InfoPair(label, on ? "AÇIK" : "KAPALI  ←  açmanız önerilir (Windows Güvenliği > Güvenlik duvarı)"));
            }
        }
        catch
        {
            list.Add(new InfoPair("Güvenlik duvarı", "Durum okunamadı"));
        }

        try
        {
            var (_, output) = await ProcessRunner.CapturePowerShellAsync(
                "Get-NetConnectionProfile | ForEach-Object { $_.Name + '|' + [string]$_.NetworkCategory + '|' + $_.InterfaceAlias }");
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split('|');
                if (parts.Length < 3) continue;
                var category = parts[1] switch
                {
                    "Public" => "Genel (en kısıtlı; paylaşım kapalı)",
                    "Private" => "Özel (ağdaki cihazlar bu bilgisayarı görebilir)",
                    "DomainAuthenticated" => "Etki alanı",
                    _ => parts[1]
                };
                list.Add(new InfoPair($"Ağ türü - {parts[2]} ({parts[0]})", category));
            }
        }
        catch
        {
            // ağ türü okunamadı
        }

        return list;
    }

    /// <summary>Dinleyen portları risk düzeyine göre değerlendirir.</summary>
    public async Task<List<SecurityFinding>> AnalyzePortsAsync(IEnumerable<PortInfo> ports)
    {
        var findings = new List<SecurityFinding>();
        foreach (var port in ports)
        {
            bool local = port.Address is "127.0.0.1" or "[::1]";
            var fact = FactFor(port.Port, port.ProcessName);
            var level = local ? "Yerel" : fact.Level;

            findings.Add(new SecurityFinding
            {
                Title = $"{port.Protocol} {port.Port}  —  {fact.Name}",
                Subtitle = $"{port.ProcessName} (PID {port.Pid})  •  " +
                           (local ? "yalnızca bu bilgisayardan erişilir" : port.Address is "0.0.0.0" or "[::]" or "*" ? "tüm ağ bağlantılarından erişilebilir" : port.Address + " adresinden erişilebilir"),
                Level = level,
                Explanation = local
                    ? "Bu port yalnızca bilgisayarın kendi içinden (127.0.0.1) erişilebilir; ağdan ya da internetten ulaşılamaz. İşlem gerekmez."
                    : fact.Why + " (Dinleniyor olması, güvenlik duvarının izin verdiği anlamına gelmez; Windows Güvenlik Duvarı açıksa çoğu port zaten yalnızca yerel ağa açıktır.)",
                Steps = local ? "" : GeneralSteps(fact.HowToClose, port.Protocol, port.Port),
                Protocol = port.Protocol,
                Port = port.Port,
                CanBlock = !local,
                Image = level switch { "Yüksek" => "cokme", "Orta" => "guvenlik_duvari", "Yerel" => "gizlilik", _ => "port" }
            });
        }

        // Daha önce bu uygulamayla engellenmiş olanları işaretle.
        var active = await GetBlockRulesAsync();
        foreach (var f in findings) f.IsBlocked = active.Contains(RuleName(f.Protocol, f.Port));

        int Rank(string level) => level switch { "Yüksek" => 0, "Orta" => 1, "Düşük" => 2, _ => 3 };
        return findings.OrderBy(f => Rank(f.Level)).ThenBy(f => f.Port).ToList();
    }

    private static string RuleName(string protocol, int port) => $"{RulePrefix} {protocol} {port}";

    /// <summary>Bu uygulamanın oluşturduğu engelleme kurallarının adları.</summary>
    private static async Task<HashSet<string>> GetBlockRulesAsync()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var (_, output) = await ProcessRunner.CapturePowerShellAsync(
                $"Get-NetFirewallRule -DisplayName '{RulePrefix}*' -ErrorAction SilentlyContinue | ForEach-Object {{ $_.DisplayName }}");
            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                set.Add(line);
        }
        catch
        {
            // kural listesi okunamadı
        }
        return set;
    }

    /// <summary>Porta gelen bağlantıları engelleyen (ya da engeli kaldıran) güvenlik duvarı kuralı.</summary>
    public async Task SetBlockedAsync(SecurityFinding finding, bool block, Action<string> log)
    {
        var name = RuleName(finding.Protocol, finding.Port);
        var args = block
            ? $"advfirewall firewall add rule name=\"{name}\" dir=in action=block protocol={finding.Protocol} localport={finding.Port} profile=any"
            : $"advfirewall firewall delete rule name=\"{name}\"";

        log("> netsh " + args);
        var code = await ProcessRunner.RunAsync("netsh.exe", args, log);
        if (code != 0) throw new InvalidOperationException($"netsh hata koduyla bitti: {code}");
        finding.IsBlocked = block;
    }

    // ================================================================== MODEM / AĞ GEÇİDİ

    private static readonly (int Port, string Name, string Level, string Advice)[] GatewayPorts =
    {
        (21, "FTP", "Yüksek", "Modemde FTP sunucusunu (USB paylaşımı) kullanmıyorsanız kapatın."),
        (22, "SSH yönetimi", "Orta", "Modemin SSH yönetimini kullanmıyorsanız kapatın."),
        (23, "Telnet yönetimi", "Yüksek", "Telnet şifresizdir; modem arayüzünden kapatın. Botnet'lerin modemleri ele geçirmek için ilk denediği porttur."),
        (53, "DNS iletici", "Düşük", "Normaldir: modem, ağdaki cihazlara DNS hizmeti verir."),
        (80, "Web yönetim arayüzü (HTTP)", "Orta", "Normaldir; ancak 'Uzaktan yönetim / WAN'dan erişim' seçeneğinin KAPALI olduğunu ve yönetici parolasının varsayılan olmadığını denetleyin."),
        (139, "Dosya paylaşımı (NetBIOS)", "Orta", "Modemin USB disk paylaşımını kullanmıyorsanız kapatın."),
        (443, "Web yönetim arayüzü (HTTPS)", "Düşük", "Normaldir; uzaktan (WAN) yönetimin kapalı olduğunu denetleyin."),
        (445, "Dosya paylaşımı (SMB)", "Orta", "Modemin USB disk paylaşımını kullanmıyorsanız kapatın."),
        (515, "Yazıcı sunucusu (LPD)", "Düşük", "Modemin yazıcı paylaşımını kullanmıyorsanız kapatın."),
        (1723, "PPTP VPN sunucusu", "Orta", "PPTP eski ve zayıftır; kullanmıyorsanız kapatın."),
        (1900, "UPnP", "Orta", "UPnP, programların sormadan port açmasına izin verir; gerekmiyorsa modemde kapatın."),
        (5000, "UPnP servisi", "Orta", "UPnP açık. Programların kendiliğinden port açmasını istemiyorsanız modemde UPnP'yi kapatın."),
        (7547, "TR-069 (servis sağlayıcı uzaktan yönetimi)", "Orta", "Servis sağlayıcınızın modemi uzaktan yönettiği porttur. Geçmişte büyük saldırıların hedefi oldu; modem yazılımını güncel tutun."),
        (8080, "Alternatif web yönetimi", "Orta", "Uzaktan yönetim bu portta çalışıyor olabilir; gerekmiyorsa kapatın."),
        (8291, "MikroTik Winbox", "Yüksek", "Winbox yalnızca güvenilen adreslere açık olmalıdır."),
        (8443, "Alternatif web yönetimi (HTTPS)", "Düşük", "Uzaktan yönetim bu portta çalışıyor olabilir; gerekmiyorsa kapatın."),
        (9100, "Yazıcı sunucusu", "Düşük", "Modemin yazıcı paylaşımını kullanmıyorsanız kapatın."),
        (49152, "UPnP servisi", "Orta", "UPnP açık. Gerekmiyorsa modemde kapatın."),
        (52869, "UPnP servisi (Realtek)", "Yüksek", "Bu porttaki UPnP servisi geçmişte modem botnet'lerince istismar edildi; modem yazılımını güncelleyin ve UPnP'yi kapatın.")
    };

    /// <summary>Modemin yerel ağa açtığı servisleri tarar (TCP bağlantı denemesi; modemde hiçbir şeyi değiştirmez).</summary>
    public async Task<List<SecurityFinding>> ScanGatewayAsync(string gatewayIp, CancellationToken ct = default)
    {
        var results = await Task.WhenAll(GatewayPorts.Select(async entry =>
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(gatewayIp, entry.Port, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(900), ct);
                return (entry, Open: client.Connected);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return (entry, Open: false);
            }
        }));

        return results.Where(r => r.Open).Select(r => new SecurityFinding
        {
            Title = $"TCP {r.entry.Port}  —  {r.entry.Name}",
            Subtitle = $"Modem ({gatewayIp}) bu servisi yerel ağa açık tutuyor",
            Level = r.entry.Level,
            Explanation = "Bu tarama yerel ağdan yapıldı: portun modemin İÇ tarafında açık olduğunu gösterir, internetten erişilebildiğini göstermez.",
            Steps = r.entry.Advice,
            Protocol = "TCP",
            Port = r.entry.Port,
            CanBlock = false,
            Image = "modem"
        }).ToList();
    }

    /// <summary>Ağ geçidinin yönetim sayfasından cihazın ne olduğunu anlamaya çalışır (başlık ve sunucu bilgisi).</summary>
    public async Task<string> IdentifyGatewayAsync(string gatewayIp, CancellationToken ct = default)
    {
        foreach (var scheme in new[] { "https", "http" })
        {
            try
            {
                // Yerel ağdaki cihazlar kendinden imzalı sertifika kullanır; burada yalnızca sayfa başlığı okunur,
                // hiçbir parola ya da veri gönderilmez.
                using var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
                    AllowAutoRedirect = true
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
                using var response = await client.GetAsync($"{scheme}://{gatewayIp}/", ct);
                var html = await response.Content.ReadAsStringAsync(ct);
                var title = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                var server = response.Headers.Server.ToString();

                var text = (title.Success ? WebUtility.HtmlDecode(title.Groups[1].Value).Trim() : "") +
                           (server.Length > 0 ? $"  [{server}]" : "");
                if (html.Contains("berqnet", StringComparison.OrdinalIgnoreCase) && !text.Contains("berqnet", StringComparison.OrdinalIgnoreCase))
                    text = "Berqnet  " + text;
                if (text.Trim().Length > 0) return text.Trim();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // bu şema ile yanıt yok
            }
        }
        return "";
    }

    /// <summary>Port yönlendirmesine risk düzeyi ve engelleme adımlarını ekler.</summary>
    public void Assess(PortMapping mapping)
    {
        var fact = Facts.TryGetValue(mapping.InternalPort, out var inner) ? inner
            : Facts.TryGetValue(mapping.ExternalPort, out var outer) ? outer
            : new PortFact("Uygulama portu", "Orta", "Bir program bu portu internetten erişilebilir hâle getirmiş.", "");

        mapping.ServiceName = fact.Name;
        mapping.Level = fact.Level == "Düşük" ? "Orta" : fact.Level; // internete açık her port en az orta risktir
        mapping.Explanation =
            $"İnternetteki herkes, dış IP adresinizin {mapping.Protocol} {mapping.ExternalPort} portu üzerinden ağınızdaki " +
            $"{mapping.InternalClient} cihazının {mapping.InternalPort} portuna ulaşabilir. {fact.Why}";
        mapping.Steps =
            "1) Bu yönlendirmeyi siz ya da tanıdığınız bir program (oyun, torrent, kamera, uzak masaüstü) açmadıysa aşağıdaki düğmeyle kaldırın.\n" +
            "2) Kaldırılamıyorsa modem arayüzünde 'Port Yönlendirme / NAT / Sanal Sunucu' bölümünden silin.\n" +
            "3) Programların sormadan port açmasını istemiyorsanız modemde UPnP'yi kapatın.\n" +
            "4) Uzaktan erişim gerçekten gerekiyorsa portu açmak yerine VPN kullanın.";
    }

    // ================================================================== VPN / GÜVENLİK DUVARI CİHAZI

    private static readonly string[] VpnKeywords =
    {
        "vpn", "wireguard", "wintun", "tap-windows", "openvpn", "forticlient", "fortinet", "anyconnect", "cisco secure",
        "tailscale", "zerotier", "softether", "berqnet", "sase", "hamachi", "radmin", "sonicwall", "globalprotect",
        "pangp", "nordlynx", "proton", "ikev2", "l2tp", "pptp", "sstp", "checkpoint", "pulse secure", "ivanti", "sophos connect"
    };

    public static bool LooksLikeVpn(AdapterInfo adapter)
    {
        var text = (adapter.Name + " " + adapter.Description + " " + adapter.TypeText).ToLowerInvariant();
        return adapter.TypeText.StartsWith("PPP", StringComparison.Ordinal) || VpnKeywords.Any(text.Contains);
    }

    /// <summary>Kurulu VPN / güvenlik istemcisi yazılımları (Program Ekle/Kaldır kayıtlarından).</summary>
    private static List<string> FindVpnSoftware()
    {
        var found = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var roots = new[]
        {
            (RegistryHive.LocalMachine, RegistryView.Registry64),
            (RegistryHive.LocalMachine, RegistryView.Registry32),
            (RegistryHive.CurrentUser, RegistryView.Default)
        };

        foreach (var (hive, view) in roots)
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall", false);
                if (uninstall == null) continue;
                foreach (var sub in uninstall.GetSubKeyNames())
                {
                    using var key = uninstall.OpenSubKey(sub, false);
                    var name = key?.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    var lower = name.ToLowerInvariant();
                    if (!VpnKeywords.Any(lower.Contains)) continue;
                    var version = key?.GetValue("DisplayVersion")?.ToString();
                    found.Add(string.IsNullOrEmpty(version) ? name : $"{name} ({version})");
                }
            }
            catch
            {
                // bu kök okunamadı
            }
        }
        return found.ToList();
    }

    /// <summary>Windows'ta kayıtlı VPN bağlantıları (telefon defteri dosyalarından; dil bağımsız).</summary>
    private static List<VpnProfile> ReadWindowsVpnProfiles()
    {
        var profiles = new List<VpnProfile>();
        var files = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Network\Connections\Pbk\rasphone.pbk"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Network\Connections\Pbk\rasphone.pbk")
        };

        foreach (var file in files)
        {
            try
            {
                if (!File.Exists(file)) continue;
                string? name = null, server = null;

                void Flush()
                {
                    if (name != null && profiles.All(p => !p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                        profiles.Add(new VpnProfile { Name = name, Server = server ?? "" });
                }

                foreach (var raw in File.ReadAllLines(file))
                {
                    var line = raw.Trim();
                    if (line.StartsWith('[') && line.EndsWith(']'))
                    {
                        Flush();
                        name = line[1..^1];
                        server = null;
                    }
                    else if (server == null && line.StartsWith("PhoneNumber=", StringComparison.OrdinalIgnoreCase))
                    {
                        server = line["PhoneNumber=".Length..].Trim();
                    }
                }
                Flush();
            }
            catch
            {
                // dosya okunamadı
            }
        }
        return profiles;
    }

    /// <summary>İnternete giden trafiğin çıktığı yerel IP adresi (varsayılan yolun bağdaştırıcısını bulmak için).</summary>
    private static string DefaultRouteLocalIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("1.1.1.1", 53); // UDP: paket gönderilmez, yalnızca yol seçilir
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    public async Task<VpnOverview> GetVpnOverviewAsync(IReadOnlyList<AdapterInfo> adapters, string gatewayIp)
    {
        var summary = new List<InfoPair>();
        var software = await Task.Run(FindVpnSoftware);
        var profiles = await Task.Run(ReadWindowsVpnProfiles);

        var vpnAdapters = adapters.Where(a => a.IsUp && LooksLikeVpn(a)).ToList();
        foreach (var profile in profiles)
            profile.IsConnected = adapters.Any(a => a.IsUp && a.Name.Equals(profile.Name, StringComparison.OrdinalIgnoreCase));

        var routeIp = DefaultRouteLocalIp();
        var routeAdapter = adapters.FirstOrDefault(a => a.IPv4 == routeIp && routeIp.Length > 0);
        bool fullTunnel = routeAdapter != null && LooksLikeVpn(routeAdapter);

        string headline;
        if (vpnAdapters.Count == 0)
        {
            headline = "Etkin VPN bağlantısı yok";
            summary.Add(new InfoPair("VPN durumu", "Şu anda etkin bir VPN bağlantısı görünmüyor."));
        }
        else
        {
            headline = fullTunnel ? "VPN etkin: tüm internet trafiği VPN'den geçiyor" : "VPN etkin: yalnızca şirket ağı VPN'den geçiyor";
            summary.Add(new InfoPair("VPN durumu", "ETKİN  •  " + string.Join(", ", vpnAdapters.Select(a => a.Name))));
            foreach (var a in vpnAdapters)
                summary.Add(new InfoPair($"VPN bağdaştırıcısı: {a.Name}", $"{a.Description}  •  IP {a.IPv4}" + (a.Dns.Length > 0 ? $"  •  DNS {a.Dns}" : "")));
            summary.Add(new InfoPair("Tünel türü", fullTunnel
                ? "Tam tünel: internete çıkan trafik de VPN üzerinden gidiyor (dış IP adresiniz VPN'inki olur)."
                : "Bölünmüş tünel: yalnızca VPN'in tanımladığı ağlar (ör. şirket ağı) VPN'den gidiyor; internet kendi hattınızdan çıkıyor."));
        }

        if (routeAdapter != null)
            summary.Add(new InfoPair("İnternet şu bağdaştırıcıdan çıkıyor", $"{routeAdapter.Name}  ({routeAdapter.TypeText}, {routeIp})"));

        // DNS sızıntısı ipucu: tam tünelde fiziksel bağdaştırıcının DNS'i hâlâ kullanılabiliyorsa uyar.
        if (fullTunnel)
        {
            var physical = adapters.Where(a => a.IsUp && !LooksLikeVpn(a) && !a.IsVirtual && a.Dns.Length > 0).ToList();
            summary.Add(new InfoPair("DNS denetimi", physical.Count == 0
                ? "Yalnızca VPN'in DNS sunucuları tanımlı."
                : "Fiziksel bağlantıda da DNS tanımlı (" + string.Join("; ", physical.Select(a => $"{a.Name}: {a.Dns}")) +
                  "). VPN istemciniz 'DNS sızıntı koruması' sunuyorsa açın."));
        }

        summary.Add(new InfoPair("Kurulu VPN / güvenlik istemcileri", software.Count > 0 ? string.Join("\n", software) : "Bulunamadı"));
        summary.Add(new InfoPair("Windows'ta kayıtlı VPN bağlantıları", profiles.Count > 0 ? $"{profiles.Count} bağlantı (aşağıda)" : "Yok"));

        // Ağ geçidindeki cihaz
        if (gatewayIp.Length > 0)
        {
            var identity = await IdentifyGatewayAsync(gatewayIp);
            if (identity.Length > 0) summary.Add(new InfoPair("Ağ geçidindeki cihaz", $"{gatewayIp}  •  {identity}"));

            bool berqnet = identity.Contains("berqnet", StringComparison.OrdinalIgnoreCase) ||
                           software.Any(s => s.Contains("berqnet", StringComparison.OrdinalIgnoreCase)) ||
                           adapters.Any(a => (a.Name + a.Description).Contains("berqnet", StringComparison.OrdinalIgnoreCase));
            summary.Add(new InfoPair("Berqnet", berqnet
                ? "Bu ağda / bilgisayarda Berqnet izi bulundu. Port yönlendirme ve VPN kullanıcıları Berqnet yönetim arayüzünden yönetilir."
                : "Ağ geçidi sayfasında ya da kurulu programlarda Berqnet izi bulunamadı (cihaz modemin arkasında başka bir adreste olabilir)."));
        }

        return new VpnOverview { Summary = summary, Profiles = profiles, Headline = headline };
    }
}
