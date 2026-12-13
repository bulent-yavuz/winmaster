using System.Management;
using System.Net;
using System.Net.Sockets;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Ağda bulunan IP adreslerinin NE olduğunu anlamaya çalışır: bilgisayar adı (NetBIOS), açık portlardan
/// cihaz türü (bilgisayar, yazıcı, kamera, NAS, TV, telefon...), UPnP ile marka/model, web arayüzü başlığı.
/// Windows bilgisayarlarda yetki varsa kurulum tarihi, kayıtlı sahibi ve oturum açan kullanıcı da okunur.
/// </summary>
public sealed class LanDiscoveryService
{
    private static readonly (int Port, string Name)[] ProbePorts =
    {
        (21, "FTP"), (22, "SSH"), (23, "Telnet"), (53, "DNS"), (80, "Web"), (135, "Windows RPC"), (139, "NetBIOS"),
        (443, "Web (HTTPS)"), (445, "Dosya paylaşımı"), (515, "Yazıcı (LPD)"), (554, "Kamera akışı (RTSP)"), (631, "Yazıcı (IPP)"),
        (1433, "SQL Server"), (3389, "Uzak Masaüstü"), (5000, "Yönetim / UPnP"), (5001, "Yönetim (HTTPS)"),
        (8008, "Chromecast"), (8009, "Chromecast"), (8080, "Web (alternatif)"), (9100, "Yazıcı (RAW)"), (62078, "Apple cihaz eşitleme")
    };

    private readonly UpnpService _upnp;
    private readonly SecurityService _security;

    public LanDiscoveryService(UpnpService upnp, SecurityService security)
    {
        _upnp = upnp;
        _security = security;
    }

    /// <summary>Taramada bulunan cihazları tanımlar (ad, tür, marka/model, açık servisler).</summary>
    public async Task EnrichAsync(IReadOnlyList<NetDevice> devices, AdapterInfo primary, IProgress<string>? progress, CancellationToken ct)
    {
        progress?.Report("Cihazlar kendilerini tanıtıyor mu diye soruluyor (UPnP)...");
        var upnp = await _upnp.DiscoverDevicesAsync(primary.IPv4, ct);

        int done = 0;
        using var gate = new SemaphoreSlim(16);
        await Task.WhenAll(devices.Select(async device =>
        {
            await gate.WaitAsync(ct);
            try
            {
                bool self = device.Ip == primary.IPv4;

                // 1) Açık portlar
                var probes = await Task.WhenAll(ProbePorts.Select(p => IsOpenAsync(device.Ip, p.Port, ct)));
                device.OpenPorts = ProbePorts.Where((_, i) => probes[i]).Select(p => p.Port).ToList();

                // 2) NetBIOS adı (Windows bilgisayarlar, NAS'lar, bazı yazıcılar)
                if (self)
                {
                    device.NetBiosName = Environment.MachineName;
                }
                else
                {
                    var (name, group, mac) = await QueryNetBiosAsync(device.Ip, ct);
                    device.NetBiosName = name;
                    device.Workgroup = group;
                    if (device.Mac.Length == 0 && mac.Length > 0) device.Mac = mac;
                }

                // 3) UPnP ile marka / model
                if (upnp.TryGetValue(device.Ip, out var info))
                {
                    device.Maker = info.Maker;
                    device.Model = info.Model.Length > 0 ? info.Model : info.Name;
                    if (device.HostName.Length == 0 && device.NetBiosName.Length == 0) device.HostName = info.Name;
                }

                // 4) Web arayüzünün başlığı (yazıcı ve kameralar çoğunlukla modelini burada yazar)
                if (!self && device.HasWeb && device.Model.Length == 0)
                {
                    try
                    {
                        var title = await _security.IdentifyGatewayAsync(device.Ip, ct);
                        device.WebTitle = title.Length > 70 ? title[..70] + "…" : title;
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // başlık okunamadı
                    }
                }

                Classify(device, primary);
                BuildDetails(device, self);
            }
            finally
            {
                gate.Release();
                progress?.Report($"Cihazlar tanımlanıyor: {Interlocked.Increment(ref done)} / {devices.Count}");
            }
        }));
    }

    private static async Task<bool> IsOpenAsync(string ip, int port, CancellationToken ct)
    {
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(ip, port, ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(650), ct);
            return client.Connected;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ NetBIOS düğüm durumu sorgusu (UDP 137)

    private static async Task<(string Name, string Group, string Mac)> QueryNetBiosAsync(string ip, CancellationToken ct)
    {
        try
        {
            var packet = new List<byte> { 0x57, 0x4D, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x20, (byte)'C', (byte)'K' };
            for (int i = 0; i < 30; i++) packet.Add((byte)'A');           // "*" adının kodlanmış hâli
            packet.AddRange(new byte[] { 0x00, 0x00, 0x21, 0x00, 0x01 }); // NBSTAT, IN

            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Connect(IPAddress.Parse(ip), 137);
            await udp.SendAsync(packet.ToArray(), packet.Count);
            var reply = (await udp.ReceiveAsync(ct).AsTask().WaitAsync(TimeSpan.FromMilliseconds(900), ct)).Buffer;

            const int namesOffset = 56;
            if (reply.Length <= namesOffset) return ("", "", "");
            int count = reply[namesOffset];
            string name = "", group = "";

            for (int i = 0; i < count; i++)
            {
                int offset = namesOffset + 1 + i * 18;
                if (offset + 18 > reply.Length) break;
                var text = System.Text.Encoding.ASCII.GetString(reply, offset, 15).Trim();
                byte suffix = reply[offset + 15];
                bool isGroup = (reply[offset + 16] & 0x80) != 0;
                if (suffix != 0x00 || text.Length == 0) continue;
                if (isGroup && group.Length == 0) group = text;
                else if (!isGroup && name.Length == 0) name = text;
            }

            int macOffset = namesOffset + 1 + count * 18;
            var mac = macOffset + 6 <= reply.Length
                ? string.Join(":", reply.Skip(macOffset).Take(6).Select(b => b.ToString("X2")))
                : "";
            if (mac == "00:00:00:00:00:00") mac = "";
            return (name, group, mac);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return ("", "", ""); // NetBIOS kapalı ya da yanıt yok
        }
    }

    // ------------------------------------------------------------------ tür tahmini

    /// <summary>MAC adresinin "yerel olarak atanmış" biti: telefon ve tabletlerin gizlilik için ürettiği rastgele adresler.</summary>
    private static bool IsRandomMac(string mac) =>
        mac.Length >= 2 && "26AE".Contains(char.ToUpperInvariant(mac[1]));

    private static void Classify(NetDevice d, AdapterInfo primary)
    {
        bool Has(params int[] ports) => ports.Any(d.OpenPorts.Contains);
        var hint = (d.Maker + " " + d.Model + " " + d.WebTitle + " " + d.HostName + " " + d.NetBiosName).ToLowerInvariant();

        (string Type, string Image) result;
        if (d.Ip == primary.Gateway) result = ("Modem / yönlendirici", "modem");
        else if (d.Ip == primary.IPv4) result = ("Bu bilgisayar", "bilgisayar");
        else if (Has(9100, 515, 631) || hint.Contains("printer") || hint.Contains("yazıcı") || hint.Contains("laserjet") || hint.Contains("pixma")) result = ("Yazıcı", "yazici");
        else if (Has(554) || hint.Contains("camera") || hint.Contains("ipcam") || hint.Contains("nvr") || hint.Contains("dvr")) result = ("IP kamera / kayıt cihazı", "kamera");
        else if (Has(62078)) result = ("iPhone / iPad", "cihazlar");
        else if (Has(8008, 8009) || hint.Contains(" tv") || hint.Contains("bravia") || hint.Contains("chromecast") || hint.Contains("webos")) result = ("Akıllı TV / medya oynatıcı", "ekran");
        else if (hint.Contains("synology") || hint.Contains("diskstation") || hint.Contains("qnap") || hint.Contains("nas") && Has(445, 5000) ||
                 Has(5000, 5001) && Has(445, 22) && !Has(135, 3389)) result = ("NAS (ağ depolama)", "disk");
        else if (Has(135, 3389) || Has(445) && d.NetBiosName.Length > 0) result = ("Windows bilgisayar", "bilgisayar");
        else if (Has(445, 139)) result = ("Dosya paylaşan aygıt (bilgisayar ya da NAS)", "disk");
        else if (hint.Contains("router") || hint.Contains("access point") || hint.Contains("gateway") || hint.Contains("repeater") || hint.Contains("mesh")) result = ("Ağ cihazı (erişim noktası / yönlendirici)", "modem");
        else if (Has(22)) result = ("Linux / ağ cihazı (SSH açık)", "terminal");
        else if (d.Model.Length > 0 || d.Maker.Length > 0) result = ("Ağ cihazı", "cihazlar");
        else if (IsRandomMac(d.Mac)) result = ("Telefon / tablet (rastgele MAC)", "cihazlar");
        else if (Has(80, 443, 8080)) result = ("Web arayüzlü ağ cihazı", "modem");
        else result = ("Tanımlanamadı", "cihazlar");

        d.TypeText = result.Type;
        d.Image = result.Image;
    }

    private static void BuildDetails(NetDevice d, bool self)
    {
        var list = new List<InfoPair>();
        void Add(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) list.Add(new InfoPair(label, value));
        }

        Add("Tür (tahmin)", d.TypeText);
        Add("IP adresi", d.Ip);
        Add("MAC adresi", d.Mac + (IsRandomMac(d.Mac) ? "  (rastgele / özel adres)" : ""));
        Add("Bilgisayar adı (NetBIOS)", d.NetBiosName);
        Add("Çalışma grubu / etki alanı", d.Workgroup);
        Add("DNS adı", d.HostName);
        Add("Üretici", d.Maker);
        Add("Model", d.Model);
        Add("Web arayüzü başlığı", d.WebTitle);
        Add("Gecikme", d.PingText);
        Add("Açık servisler", d.OpenPorts.Count == 0
            ? "Denenen portların hiçbiri açık değil (telefon, tablet ve akıllı ev cihazlarında olağandır)"
            : string.Join(", ", d.OpenPorts.Select(p => $"{ProbePorts.First(x => x.Port == p).Name} ({p})")));

        if (self)
        {
            foreach (var pair in ReadLocalComputer()) list.Add(pair);
        }
        else if (d.TypeText == "Tanımlanamadı")
        {
            Add("Nasıl anlarım?", "Cihazları tek tek Wi-Fi'dan çıkarıp taramayı yenileyin; listeden kaybolan odur. Modem arayüzündeki 'bağlı cihazlar' listesi de cihaz adlarını gösterir.");
        }

        d.Details = list;
    }

    // ------------------------------------------------------------------ bilgisayar ayrıntıları

    private static string FormatInstall(DateTime date) =>
        $"{date:dd.MM.yyyy HH:mm}  (Windows'un büyük sürüm güncellemeleri bu tarihi yeniler)";

    private static List<InfoPair> ReadLocalComputer()
    {
        var list = new List<InfoPair>();
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false);
            if (key == null) return list;

            var owner = key.GetValue("RegisteredOwner")?.ToString() ?? "";
            var org = key.GetValue("RegisteredOrganization")?.ToString() ?? "";
            if (owner.Length > 0) list.Add(new InfoPair("Kayıtlı sahibi", owner + (org.Length > 0 ? $"  ({org})" : "")));
            if (key.GetValue("InstallDate") is int seconds && seconds > 0)
                list.Add(new InfoPair("Windows kurulum tarihi", FormatInstall(DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime)));
            list.Add(new InfoPair("Oturum açan kullanıcı", Environment.UserDomainName + "\\" + Environment.UserName));
        }
        catch
        {
            // okunamadı
        }
        return list;
    }

    /// <summary>
    /// Ağdaki bir Windows bilgisayarın ayrıntılarını WMI ile okur: işletim sistemi, kurulum tarihi, kayıtlı
    /// sahibi, oturum açan kullanıcı, marka/model, seri no. Yalnızca sizin kullanıcınızın o bilgisayarda
    /// yönetici yetkisi varsa ve güvenlik duvarı uzaktan yönetime izin veriyorsa çalışır.
    /// </summary>
    public Task<string> ReadRemoteComputerAsync(string ip)
    {
        return Task.Run(() =>
        {
            try
            {
                var options = new ConnectionOptions
                {
                    Timeout = TimeSpan.FromSeconds(8),
                    Impersonation = ImpersonationLevel.Impersonate,
                    Authentication = AuthenticationLevel.PacketPrivacy
                };
                var scope = new ManagementScope($@"\\{ip}\root\cimv2", options);
                scope.Connect();

                var lines = new List<string>();
                void Query(string wql, params (string Property, string Label)[] fields)
                {
                    using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(wql));
                    foreach (ManagementBaseObject item in searcher.Get())
                    {
                        using (item)
                        {
                            foreach (var (property, label) in fields)
                            {
                                var raw = item[property]?.ToString();
                                if (string.IsNullOrWhiteSpace(raw)) continue;
                                if (property is "InstallDate" or "LastBootUpTime")
                                {
                                    var date = ManagementDateTimeConverter.ToDateTime(raw);
                                    raw = property == "InstallDate" ? FormatInstall(date) : date.ToString("dd.MM.yyyy HH:mm");
                                }
                                lines.Add($"{label}: {raw.Trim()}");
                            }
                        }
                        break;
                    }
                }

                Query("SELECT Name, UserName, Manufacturer, Model, Domain FROM Win32_ComputerSystem",
                    ("Name", "Bilgisayar adı"), ("UserName", "Oturum açan kullanıcı"), ("Manufacturer", "Üretici"), ("Model", "Model"), ("Domain", "Çalışma grubu / etki alanı"));
                Query("SELECT Caption, Version, InstallDate, RegisteredUser, Organization, LastBootUpTime FROM Win32_OperatingSystem",
                    ("Caption", "İşletim sistemi"), ("Version", "Sürüm"), ("InstallDate", "Windows kurulum tarihi"),
                    ("RegisteredUser", "Kayıtlı sahibi (kuran)"), ("Organization", "Kuruluş"), ("LastBootUpTime", "Son açılış"));
                Query("SELECT SerialNumber FROM Win32_BIOS", ("SerialNumber", "Seri numarası"));

                return lines.Count > 0 ? string.Join(Environment.NewLine, lines) : "Bilgisayar yanıt verdi ama bilgi döndürmedi.";
            }
            catch (UnauthorizedAccessException)
            {
                return "ERİŞİM REDDEDİLDİ: Kullanıcınızın o bilgisayarda yönetici yetkisi yok. Bu bilgiler yalnızca aynı kullanıcı adı ve parolanın " +
                       "o bilgisayarda da yönetici olduğu ya da iki bilgisayarın aynı etki alanında olduğu durumlarda uzaktan okunabilir.";
            }
            catch (Exception ex)
            {
                return "UZAKTAN OKUNAMADI: " + ex.Message.Trim() +
                       "\nÇoğunlukla o bilgisayarın güvenlik duvarı uzaktan yönetime (WMI) izin vermediği içindir. Bu bilgileri görmek için " +
                       "WinMaster Pro'yu o bilgisayarda çalıştırıp Genel Bakış sekmesine bakabilirsiniz.";
            }
        });
    }
}
