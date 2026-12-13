using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Ağ bağdaştırıcıları, ağ geçidi (modem), Wi-Fi, yerel ağdaki cihazlar, dinleyen portlar ve DNS
/// ile ilgili tüm okuma/değiştirme işlemleri.
/// </summary>
public sealed class NetworkInfoService
{
    // ================================================================== BAĞDAŞTIRICILAR

    public List<AdapterInfo> GetAdapters()
    {
        var list = new List<AdapterInfo>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            try
            {
                list.Add(Describe(ni));
            }
            catch
            {
                // okunamayan bağdaştırıcı atlanır
            }
        }

        return list.OrderByDescending(a => a.IsUp)
            .ThenBy(a => a.IsVirtual)
            .ThenByDescending(a => a.Gateway.Length > 0)
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static AdapterInfo Describe(NetworkInterface ni)
    {
        var props = ni.GetIPProperties();
        var text = (ni.Name + " " + ni.Description).ToLowerInvariant();
        bool isVirtual = new[] { "virtual", "vmware", "hyper-v", "vethernet", "tap-", "tap ", "vpn", "wireguard", "loopback", "docker", "wsl", "npcap", "tunnel" }
            .Any(text.Contains);
        bool isBluetooth = text.Contains("bluetooth");
        bool isWifi = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;

        string type = isBluetooth ? "Bluetooth ağı"
            : isVirtual ? "Sanal bağdaştırıcı"
            : isWifi ? "Wi-Fi (kablosuz)"
            : ni.NetworkInterfaceType switch
            {
                NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT
                    or NetworkInterfaceType.Ethernet3Megabit => "Ethernet (kablolu)",
                NetworkInterfaceType.Ppp => "PPP / çevirmeli",
                NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "Mobil geniş bant",
                _ => ni.NetworkInterfaceType.ToString()
            };

        var v4 = props.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
        var v6 = props.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6)
            .Select(a => a.Address.ToString()).ToList();
        var gateway = props.GatewayAddresses.Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));
        var dns = string.Join(", ", props.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork));
        var mac = string.Join(":", ni.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2")));
        bool up = ni.OperationalStatus == OperationalStatus.Up;
        long speed = up ? ni.Speed : 0;

        var details = new List<InfoPair>();
        void Add(string label, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) details.Add(new InfoPair(label, value));
        }

        Add("Donanım", ni.Description);
        Add("Bağlantı hızı (link)", up ? SpeedText(speed) : "");
        Add("MAC adresi", mac);
        Add("IPv4 adresi", v4?.Address.ToString());
        Add("Alt ağ maskesi", v4?.IPv4Mask?.ToString());
        Add("Ağ geçidi (modem)", gateway?.ToString());
        Add("DNS sunucuları", dns);

        try
        {
            var ipv4 = props.GetIPv4Properties();
            Add("IP ataması", ipv4.IsDhcpEnabled ? "Otomatik (DHCP)" : "Elle (statik)");
            Add("MTU", ipv4.Mtu.ToString());
        }
        catch
        {
            // IPv4 kapalı olabilir
        }

        Add("DHCP sunucusu", string.Join(", ", props.DhcpServerAddresses.Select(a => a.ToString())));
        Add("IPv6 adresleri", string.Join(", ", v6));

        try
        {
            var stats = ni.GetIPStatistics();
            Add("Açılıştan beri alınan", Format.Bytes(stats.BytesReceived));
            Add("Açılıştan beri gönderilen", Format.Bytes(stats.BytesSent));
        }
        catch
        {
            // istatistik yok
        }

        return new AdapterInfo
        {
            Id = ni.Id,
            Name = ni.Name,
            Description = ni.Description,
            TypeText = type,
            IsUp = up,
            IsVirtual = isVirtual || isBluetooth,
            SpeedBps = speed,
            SpeedText = SpeedText(speed),
            Mac = mac,
            IPv4 = v4?.Address.ToString() ?? "",
            Mask = v4?.IPv4Mask?.ToString() ?? "",
            Gateway = gateway?.ToString() ?? "",
            Dns = dns,
            Image = isBluetooth ? "bluetooth" : isWifi ? "wifi" : "ag",
            Details = details
        };
    }

    public static string SpeedText(long bps) => bps switch
    {
        <= 0 => "hız bilinmiyor",
        >= 1_000_000_000 => $"{bps / 1_000_000_000.0:0.##} Gbps",
        >= 1_000_000 => $"{bps / 1_000_000.0:0.#} Mbps",
        _ => $"{bps / 1000.0:0.#} Kbps"
    };

    /// <summary>İnternete çıkan asıl bağdaştırıcı (ağ geçidi olan, bağlı, mümkünse sanal olmayan).</summary>
    public AdapterInfo? GetPrimary() =>
        GetAdapters().Where(a => a.IsUp && a.Gateway.Length > 0).OrderBy(a => a.IsVirtual).FirstOrDefault();

    /// <summary>Bağdaştırıcının o ana dek aldığı / gönderdiği toplam bayt (canlı hız ölçümü için).</summary>
    public (long Received, long Sent)? ReadCounters(string adapterId)
    {
        try
        {
            var ni = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Id == adapterId);
            if (ni == null) return null;
            var stats = ni.GetIPStatistics();
            return (stats.BytesReceived, stats.BytesSent);
        }
        catch
        {
            return null;
        }
    }

    public async Task SetAdapterEnabledAsync(string name, bool enabled)
    {
        if (name.Contains('"')) throw new ArgumentException("Geçersiz bağdaştırıcı adı.");
        var (code, output) = await ProcessRunner.CaptureAsync("netsh.exe",
            $"interface set interface name=\"{name}\" admin={(enabled ? "enabled" : "disabled")}");
        if (code != 0) throw new InvalidOperationException("netsh başarısız oldu: " + output.Trim());
    }

    // ================================================================== PING / ARP

    public async Task<(int Sent, int Received, double AvgMs, double MinMs, double MaxMs)> PingAsync(string host, int count = 5,
        CancellationToken ct = default)
    {
        using var ping = new Ping();
        var times = new List<long>();
        for (int i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(host, 1500);
                if (reply.Status == IPStatus.Success) times.Add(reply.RoundtripTime);
            }
            catch
            {
                // yanıt yok
            }
        }

        return times.Count == 0
            ? (count, 0, 0, 0, 0)
            : (count, times.Count, times.Average(), times.Min(), times.Max());
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref int physicalAddrLen);

    /// <summary>Aynı ağdaki bir IPv4 adresinin MAC adresini ARP ile bulur.</summary>
    public static string GetMac(string ip)
    {
        try
        {
            if (!IPAddress.TryParse(ip, out var address) || address.AddressFamily != AddressFamily.InterNetwork) return "";
            var mac = new byte[6];
            int length = mac.Length;
            uint dest = BitConverter.ToUInt32(address.GetAddressBytes(), 0);
            return SendARP(dest, 0, mac, ref length) == 0 && length >= 6
                ? string.Join(":", mac.Take(6).Select(b => b.ToString("X2")))
                : "";
        }
        catch
        {
            return "";
        }
    }

    // ================================================================== AĞDAKİ CİHAZLAR

    /// <summary>
    /// Yerel ağı tarar: alt ağdaki tüm adreslere ping atar (ARP tablosunu doldurmak için),
    /// ardından ARP tablosundan IP/MAC eşleşmelerini okur. Ping'e yanıt vermeyen cihazlar da görünür.
    /// </summary>
    public async Task<List<NetDevice>> ScanLanAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var primary = GetPrimary() ?? throw new InvalidOperationException("Ağ geçidi olan etkin bir bağlantı bulunamadı.");
        if (!IPAddress.TryParse(primary.IPv4, out var ip) || !IPAddress.TryParse(primary.Mask, out var mask))
            throw new InvalidOperationException("Geçerli bir IPv4 adresi bulunamadı.");

        uint ipValue = ToUInt(ip), maskValue = ToUInt(mask);
        // Çok büyük ağlarda (ör. /16) yalnızca bilgisayarın bulunduğu /24 dilimi taranır.
        if (~maskValue > 1023) maskValue = 0xFFFFFF00;
        uint network = ipValue & maskValue, broadcast = network | ~maskValue;

        var targets = new List<IPAddress>();
        for (uint a = network + 1; a < broadcast; a++) targets.Add(FromUInt(a));

        progress?.Report($"{targets.Count} adres yoklanıyor...");
        var pings = new Dictionary<string, long>();
        using (var gate = new SemaphoreSlim(64))
        {
            var tasks = targets.Select(async target =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    using var ping = new Ping();
                    var reply = await ping.SendPingAsync(target, 700);
                    if (reply.Status == IPStatus.Success)
                        lock (pings) pings[target.ToString()] = reply.RoundtripTime;
                }
                catch
                {
                    // yanıt yok
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks);
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report("ARP tablosu okunuyor...");
        var (_, arp) = await ProcessRunner.CaptureAsync("arp.exe", "-a", ct);

        var macs = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(arp, @"^\s*(\d{1,3}(?:\.\d{1,3}){3})\s+((?:[0-9a-fA-F]{2}-){5}[0-9a-fA-F]{2})\s", RegexOptions.Multiline))
        {
            var address = m.Groups[1].Value;
            var mac = m.Groups[2].Value.ToUpperInvariant().Replace('-', ':');
            if (!IPAddress.TryParse(address, out var parsed)) continue;
            uint value = ToUInt(parsed);
            if (value <= network || value >= broadcast) continue;                 // alt ağ dışı / yayın adresi
            if (mac == "FF:FF:FF:FF:FF:FF" || mac.StartsWith("01:00:5E")) continue; // yayın / çoklu yayın
            macs[address] = mac;
        }

        var addresses = macs.Keys.Union(pings.Keys).Append(primary.IPv4).Distinct().ToList();
        progress?.Report($"{addresses.Count} cihaz bulundu; adları çözülüyor...");

        var devices = await Task.WhenAll(addresses.Select(async address =>
        {
            string host = "";
            try
            {
                var entry = await Dns.GetHostEntryAsync(address).WaitAsync(TimeSpan.FromSeconds(1.5), ct);
                if (!string.Equals(entry.HostName, address, StringComparison.OrdinalIgnoreCase)) host = entry.HostName;
            }
            catch
            {
                // ad çözülemedi
            }

            return new NetDevice
            {
                Ip = address,
                Mac = address == primary.IPv4 ? primary.Mac : macs.GetValueOrDefault(address, ""),
                HostName = host,
                Tag = address == primary.Gateway ? "Modem / ağ geçidi" : address == primary.IPv4 ? "Bu bilgisayar" : "",
                PingText = pings.TryGetValue(address, out var ms) ? $"{ms} ms" : address == primary.IPv4 ? "-" : "ping'e yanıt yok"
            };
        }));

        return devices.OrderBy(d => IPAddress.TryParse(d.Ip, out var a) ? ToUInt(a) : 0).ToList();
    }

    private static uint ToUInt(IPAddress address)
    {
        var b = address.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    private static IPAddress FromUInt(uint value) =>
        new(new[] { (byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value });

    // ================================================================== DİNLEYEN PORTLAR

    /// <summary>Dinleyen TCP ve UDP portlarını, sahibi olan süreçle birlikte listeler (netstat -ano).</summary>
    public async Task<List<PortInfo>> GetListeningPortsAsync(CancellationToken ct = default)
    {
        var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners()
            .Select(e => e.Port).ToHashSet();

        var (_, output) = await ProcessRunner.CaptureAsync("netstat.exe", "-ano", ct);
        var names = new Dictionary<int, string>();
        var result = new Dictionary<string, PortInfo>();

        foreach (var raw in output.Split('\n'))
        {
            var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length < 4) continue;
            bool tcp = parts[0].Equals("TCP", StringComparison.OrdinalIgnoreCase);
            bool udp = parts[0].Equals("UDP", StringComparison.OrdinalIgnoreCase);
            if (!tcp && !udp) continue;
            if (!int.TryParse(parts[^1], out var pid)) continue;

            var local = parts[1];
            var colon = local.LastIndexOf(':');
            if (colon <= 0 || !int.TryParse(local[(colon + 1)..], out var port)) continue;

            // "Dinliyor" durumu Windows diline göre değiştiği için metne değil uzak uca bakılır.
            if (tcp && !(listeners.Contains(port) && (parts[2].EndsWith(":0") || parts[2] == "*:*"))) continue;

            if (!names.TryGetValue(pid, out var name))
            {
                try
                {
                    using var process = Process.GetProcessById(pid);
                    name = process.ProcessName;
                }
                catch
                {
                    name = pid == 0 ? "Sistem Boşta" : pid == 4 ? "System" : "(bilinmiyor)";
                }
                names[pid] = name;
            }

            var key = $"{parts[0].ToUpperInvariant()}:{port}:{pid}";
            if (result.ContainsKey(key)) continue; // IPv4 ve IPv6 satırları tek satırda birleşir
            result[key] = new PortInfo
            {
                Protocol = parts[0].ToUpperInvariant(),
                Address = local[..colon],
                Port = port,
                Pid = pid,
                ProcessName = name
            };
        }

        return result.Values.OrderBy(p => p.Protocol).ThenBy(p => p.Port).ToList();
    }

    // ================================================================== DNS

    public IReadOnlyList<DnsPreset> CreateDnsPresets() => new List<DnsPreset>
    {
        new() { Name = "Cloudflare", Description = "Hızlı ve gizlilik odaklı", Primary = "1.1.1.1", Secondary = "1.0.0.1" },
        new() { Name = "Google", Description = "Yaygın ve kararlı", Primary = "8.8.8.8", Secondary = "8.8.4.4" },
        new() { Name = "Quad9", Description = "Zararlı siteleri engeller", Primary = "9.9.9.9", Secondary = "149.112.112.112" },
        new() { Name = "OpenDNS", Description = "Cisco; kimlik avı koruması", Primary = "208.67.222.222", Secondary = "208.67.220.220" },
        new() { Name = "AdGuard", Description = "Reklam ve izleyicileri engeller", Primary = "94.140.14.14", Secondary = "94.140.15.15" },
        new() { Name = "Cloudflare Aile", Description = "Zararlı ve yetişkin içeriği engeller", Primary = "1.1.1.3", Secondary = "1.0.0.3" }
    };

    /// <summary>Bir DNS sunucusunun yanıt süresini ölçer (3 sorgunun ortancası, ms). Yanıt yoksa null.</summary>
    public async Task<double?> MeasureDnsAsync(string server, CancellationToken ct = default)
    {
        var times = new List<double>();
        string[] names = { "www.google.com", "www.microsoft.com", "www.wikipedia.org" };
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var udp = new UdpClient(AddressFamily.InterNetwork);
                udp.Connect(IPAddress.Parse(server), 53);
                var query = BuildDnsQuery(name);
                var sw = Stopwatch.StartNew();
                await udp.SendAsync(query, query.Length);
                var reply = await udp.ReceiveAsync(ct).AsTask().WaitAsync(TimeSpan.FromSeconds(1.5), ct);
                sw.Stop();
                if (reply.Buffer.Length >= 12 && reply.Buffer[0] == query[0] && reply.Buffer[1] == query[1])
                    times.Add(sw.Elapsed.TotalMilliseconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // zaman aşımı
            }
        }

        if (times.Count == 0) return null;
        times.Sort();
        return times[times.Count / 2];
    }

    private static byte[] BuildDnsQuery(string name)
    {
        var bytes = new List<byte>();
        var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        bytes.AddRange(new byte[] { (byte)(id >> 8), (byte)id, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        foreach (var label in name.Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        bytes.AddRange(new byte[] { 0x00, 0x00, 0x01, 0x00, 0x01 }); // kök, A kaydı, IN sınıfı
        return bytes.ToArray();
    }

    /// <summary>Bağdaştırıcının DNS sunucularını değiştirir. primary boş ise otomatiğe (DHCP) döner.</summary>
    public async Task SetDnsAsync(string adapterName, string? primary, string? secondary, Action<string> log)
    {
        if (adapterName.Contains('"')) throw new ArgumentException("Geçersiz bağdaştırıcı adı.");

        async Task Run(string args)
        {
            log("> netsh " + args);
            var code = await ProcessRunner.RunAsync("netsh.exe", args, log);
            if (code != 0) throw new InvalidOperationException($"netsh hata koduyla bitti: {code}");
        }

        if (string.IsNullOrWhiteSpace(primary))
        {
            await Run($"interface ipv4 set dnsservers name=\"{adapterName}\" source=dhcp");
        }
        else
        {
            await Run($"interface ipv4 set dnsservers name=\"{adapterName}\" static {primary} primary validate=no");
            if (!string.IsNullOrWhiteSpace(secondary))
                await Run($"interface ipv4 add dnsservers name=\"{adapterName}\" {secondary} index=2 validate=no");
        }

        log("> ipconfig /flushdns");
        await ProcessRunner.RunAsync("ipconfig.exe", "/flushdns", log);
    }

    // ================================================================== WI-FI (netsh wlan)

    /// <summary>
    /// "Etiket : Değer" biçimindeki netsh çıktısını çiftlere ayırır. Etiketler Windows'un kendi
    /// dilinde gelir; bu yüzden ayrıca çevrilmez ve hiçbir etikete adıyla güvenilmez.
    /// </summary>
    public static List<InfoPair> ParsePairs(string output)
    {
        var list = new List<InfoPair>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var idx = line.IndexOf(" : ", StringComparison.Ordinal);
            if (idx <= 0) continue;
            var label = line[..idx].Trim();
            var value = line[(idx + 3)..].Trim();
            if (label.Length > 0 && value.Length > 0) list.Add(new InfoPair(label, value));
        }
        return list;
    }

    /// <summary>Şu anki Wi-Fi bağlantısı (SSID, sinyal, kanal, hız...). Wi-Fi yoksa boş liste.</summary>
    public async Task<List<InfoPair>> GetWifiStatusAsync(CancellationToken ct = default)
    {
        var (code, output) = await ProcessRunner.CaptureAsync("netsh.exe", "wlan show interfaces", ct);
        return code == 0 ? ParsePairs(output) : new List<InfoPair>();
    }

    /// <summary>Bilgisayarda kayıtlı Wi-Fi ağlarının adları.</summary>
    public async Task<List<string>> GetWifiProfilesAsync(CancellationToken ct = default)
    {
        var (code, output) = await ProcessRunner.CaptureAsync("netsh.exe", "wlan show profiles", ct);
        if (code != 0) return new List<string>();
        return ParsePairs(output).Select(p => p.Value).Distinct().ToList();
    }

    /// <summary>Kayıtlı bir ağın ayrıntıları; güvenlik anahtarı (parola) açık metin olarak dahildir.</summary>
    public async Task<string> GetWifiProfileDetailsAsync(string name, CancellationToken ct = default)
    {
        if (name.Contains('"')) return "Bu ağ adı desteklenmiyor.";
        var (_, output) = await ProcessRunner.CaptureAsync("netsh.exe", $"wlan show profile name=\"{name}\" key=clear", ct);
        var pairs = ParsePairs(output);
        return pairs.Count == 0
            ? output.Trim()
            : string.Join(Environment.NewLine, pairs.Select(p => $"{p.Label}: {p.Value}"));
    }

    /// <summary>Çevredeki kablosuz ağlar (ham netsh çıktısı; kanal ve sinyal bilgisiyle).</summary>
    public async Task<string> GetNearbyWifiAsync(CancellationToken ct = default)
    {
        var (_, output) = await ProcessRunner.CaptureAsync("netsh.exe", "wlan show networks mode=bssid", ct);
        return output.Trim();
    }
}
