using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Modem / yönlendirici bilgilerini UPnP (Internet Gateway Device) üzerinden okur:
/// marka, model, seri no, dış IP, bağlantı süresi ve hattın en yüksek indirme/yükleme hızı.
/// Parola gerektirmez; modemde UPnP açık olmalıdır. Sinyal/gürültü gibi markaya özel
/// değerler bu yolla okunamaz (modemin kendi arayüzüne giriş gerekir).
/// </summary>
public sealed class UpnpService
{
    private static readonly string[] SearchTargets =
    {
        "urn:schemas-upnp-org:device:InternetGatewayDevice:1",
        "urn:schemas-upnp-org:device:InternetGatewayDevice:2",
        "upnp:rootdevice"
    };

    /// <summary>Ağda SSDP ile ağ geçidi cihazını arar; cihaz tanım dosyasının adresini döndürür.</summary>
    public async Task<string?> DiscoverAsync(string? localIp, string? gatewayIp, CancellationToken ct = default)
    {
        var found = new List<(string Location, string Remote, string St)>();
        var bind = IPAddress.TryParse(localIp, out var parsed) ? parsed : IPAddress.Any;

        using var udp = new UdpClient(new IPEndPoint(bind, 0));
        var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);

        foreach (var st in SearchTargets)
        {
            var request = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n");
            await udp.SendAsync(request, request.Length, target);
            await udp.SendAsync(request, request.Length, target);
        }

        var until = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < until)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var remaining = until - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                var result = await udp.ReceiveAsync(ct).AsTask().WaitAsync(remaining, ct);
                var text = Encoding.ASCII.GetString(result.Buffer);
                var location = Header(text, "LOCATION");
                if (location.Length > 0) found.Add((location, result.RemoteEndPoint.Address.ToString(), Header(text, "ST")));
            }
            catch (TimeoutException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }
        }

        // Öncelik: ağ geçidinin kendisinden gelen IGD yanıtı > herhangi bir IGD > ağ geçidinden gelen kök cihaz.
        return found.Where(f => f.Remote == gatewayIp && f.St.Contains("InternetGatewayDevice")).Select(f => f.Location).FirstOrDefault()
               ?? found.Where(f => f.St.Contains("InternetGatewayDevice")).Select(f => f.Location).FirstOrDefault()
               ?? found.Where(f => f.Remote == gatewayIp).Select(f => f.Location).FirstOrDefault();
    }

    /// <summary>
    /// Ağdaki tüm UPnP cihazlarını (TV, yazıcı, NAS, modem, medya oynatıcı...) bulur ve kendilerini nasıl
    /// tanıttıklarını okur. Sonuç: IP adresi → (ad, üretici, model).
    /// </summary>
    public async Task<Dictionary<string, (string Name, string Maker, string Model)>> DiscoverDevicesAsync(string? localIp,
        CancellationToken ct = default)
    {
        var locations = new Dictionary<string, string>();
        var bind = IPAddress.TryParse(localIp, out var parsed) ? parsed : IPAddress.Any;

        try
        {
            using var udp = new UdpClient(new IPEndPoint(bind, 0));
            var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            foreach (var st in new[] { "upnp:rootdevice", "ssdp:all" })
            {
                var request = Encoding.ASCII.GetBytes(
                    "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: " + st + "\r\n\r\n");
                await udp.SendAsync(request, request.Length, target);
            }

            var until = DateTime.UtcNow.AddSeconds(3.5);
            while (DateTime.UtcNow < until)
            {
                ct.ThrowIfCancellationRequested();
                var remaining = until - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero) break;
                try
                {
                    var result = await udp.ReceiveAsync(ct).AsTask().WaitAsync(remaining, ct);
                    var location = Header(Encoding.ASCII.GetString(result.Buffer), "LOCATION");
                    var ip = result.RemoteEndPoint.Address.ToString();
                    if (location.Length > 0 && !locations.ContainsKey(ip)) locations[ip] = location;
                }
                catch (TimeoutException)
                {
                    break;
                }
                catch (SocketException)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // çoklu yayın gönderilemedi
        }

        var found = new Dictionary<string, (string, string, string)>();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        await Task.WhenAll(locations.Select(async pair =>
        {
            try
            {
                var doc = XDocument.Parse(await client.GetStringAsync(pair.Value, ct));
                var device = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
                string Get(string name) => device?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
                var info = (Get("friendlyName"), Get("manufacturer"), (Get("modelName") + " " + Get("modelNumber")).Trim());
                lock (found) found[pair.Key] = info;
            }
            catch
            {
                // tanım dosyası okunamadı
            }
        }));
        return found;
    }

    private static string Header(string response, string name)
    {
        foreach (var line in response.Split('\n'))
        {
            var idx = line.IndexOf(':');
            if (idx > 0 && line[..idx].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                return line[(idx + 1)..].Trim();
        }
        return "";
    }

    /// <summary>Cihaz tanım dosyasını ve WAN servislerini okuyup ad/değer çiftleri döndürür.</summary>
    public async Task<List<InfoPair>> ReadDeviceAsync(string location, CancellationToken ct = default)
    {
        var list = new List<InfoPair>();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };

        var xml = await client.GetStringAsync(location, ct);
        var doc = XDocument.Parse(xml);
        var root = doc.Root ?? throw new InvalidOperationException("Cihaz tanımı okunamadı.");

        var device = root.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
        string Dev(string name) => device?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

        void Add(string label, string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && list.All(p => p.Label != label)) list.Add(new InfoPair(label, value));
        }

        Add("Cihaz adı", Dev("friendlyName"));
        Add("Üretici", Dev("manufacturer"));
        Add("Model", (Dev("modelName") + " " + Dev("modelNumber")).Trim());
        Add("Model açıklaması", Dev("modelDescription"));
        Add("Seri numarası", Dev("serialNumber"));

        var urlBase = root.Elements().FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value.Trim();
        var baseUri = new Uri(string.IsNullOrEmpty(urlBase) ? location : urlBase);

        var services = root.Descendants().Where(e => e.Name.LocalName == "service")
            .Select(s => (
                Type: s.Elements().FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value.Trim() ?? "",
                Control: s.Elements().FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value.Trim() ?? ""))
            .Where(s => s.Type.Length > 0 && s.Control.Length > 0)
            .ToList();

        async Task<Dictionary<string, string>> Call(string typeContains, string action)
        {
            foreach (var service in services.Where(s => s.Type.Contains(typeContains, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    var result = await SoapAsync(client, new Uri(baseUri, service.Control), service.Type, action, ct);
                    if (result.Count > 0) return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // bu servis bu eylemi desteklemiyor olabilir
                }
            }
            return new Dictionary<string, string>();
        }

        // --- Hat özellikleri
        var link = await Call("WANCommonInterfaceConfig", "GetCommonLinkProperties");
        Add("WAN erişim türü", link.GetValueOrDefault("NewWANAccessType", ""));
        Add("Fiziksel hat durumu", link.GetValueOrDefault("NewPhysicalLinkStatus", ""));
        Add("Hattın en yüksek indirme hızı", BitRate(link.GetValueOrDefault("NewLayer1DownstreamMaxBitRate", "")));
        Add("Hattın en yüksek yükleme hızı", BitRate(link.GetValueOrDefault("NewLayer1UpstreamMaxBitRate", "")));

        var received = await Call("WANCommonInterfaceConfig", "GetTotalBytesReceived");
        var sent = await Call("WANCommonInterfaceConfig", "GetTotalBytesSent");
        Add("Modemden geçen toplam indirme", ByteCount(received.GetValueOrDefault("NewTotalBytesReceived", "")));
        Add("Modemden geçen toplam yükleme", ByteCount(sent.GetValueOrDefault("NewTotalBytesSent", "")));

        // --- İnternet bağlantısı (PPPoE ya da IP)
        foreach (var kind in new[] { "WANPPPConnection", "WANIPConnection" })
        {
            var ip = await Call(kind, "GetExternalIPAddress");
            var status = await Call(kind, "GetStatusInfo");
            if (ip.Count == 0 && status.Count == 0) continue;

            Add("Bağlantı türü", kind == "WANPPPConnection" ? "PPPoE (kullanıcı adı/parola ile)" : "IP (DHCP/statik)");
            Add("Modemin dış IP adresi", ip.GetValueOrDefault("NewExternalIPAddress", ""));
            Add("Bağlantı durumu", status.GetValueOrDefault("NewConnectionStatus", ""));
            if (long.TryParse(status.GetValueOrDefault("NewUptime", ""), out var uptime) && uptime > 0)
            {
                var t = TimeSpan.FromSeconds(uptime);
                Add("Kesintisiz bağlantı süresi", $"{(int)t.TotalDays} gün {t.Hours} saat {t.Minutes} dk");
            }
            break;
        }

        Add("Yönetim arayüzü", Dev("presentationURL"));
        Add("UPnP tanım adresi", location);
        return list;
    }

    // ================================================================== PORT YÖNLENDİRMELERİ

    /// <summary>Modemin WAN bağlantı servisini (PPPoE ya da IP) bulur.</summary>
    private static async Task<(Uri Control, string Type)?> FindWanServiceAsync(HttpClient client, string location, CancellationToken ct)
    {
        var doc = XDocument.Parse(await client.GetStringAsync(location, ct));
        var root = doc.Root;
        if (root == null) return null;

        var urlBase = root.Elements().FirstOrDefault(e => e.Name.LocalName == "URLBase")?.Value.Trim();
        var baseUri = new Uri(string.IsNullOrEmpty(urlBase) ? location : urlBase);

        foreach (var kind in new[] { "WANIPConnection", "WANPPPConnection" })
        {
            foreach (var service in root.Descendants().Where(e => e.Name.LocalName == "service"))
            {
                var type = service.Elements().FirstOrDefault(e => e.Name.LocalName == "serviceType")?.Value.Trim() ?? "";
                var control = service.Elements().FirstOrDefault(e => e.Name.LocalName == "controlURL")?.Value.Trim() ?? "";
                if (type.Contains(kind, StringComparison.OrdinalIgnoreCase) && control.Length > 0)
                    return (new Uri(baseUri, control), type);
            }
        }
        return null;
    }

    /// <summary>
    /// Modemde UPnP ile açılmış port yönlendirmelerini listeler: internetten gelen hangi port,
    /// ağdaki hangi cihaza gidiyor. (Modem arayüzünden elle girilmiş yönlendirmeler çoğu modemde bu listede görünmez.)
    /// </summary>
    public async Task<List<PortMapping>> GetPortMappingsAsync(string location, CancellationToken ct = default)
    {
        var list = new List<PortMapping>();
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        var wan = await FindWanServiceAsync(client, location, ct);
        if (wan == null) return list;

        for (int index = 0; index < 250; index++)
        {
            ct.ThrowIfCancellationRequested();
            Dictionary<string, string> entry;
            try
            {
                entry = await SoapAsync(client, wan.Value.Control, wan.Value.Type, "GetGenericPortMappingEntry", ct,
                    ("NewPortMappingIndex", index.ToString()));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                break;
            }

            if (entry.Count == 0) break; // dizin sonu: modem hata döndürür

            int.TryParse(entry.GetValueOrDefault("NewExternalPort", "0"), out var external);
            int.TryParse(entry.GetValueOrDefault("NewInternalPort", "0"), out var inner);
            list.Add(new PortMapping
            {
                RemoteHost = entry.GetValueOrDefault("NewRemoteHost", ""),
                ExternalPort = external,
                Protocol = entry.GetValueOrDefault("NewProtocol", "TCP").ToUpperInvariant(),
                InternalClient = entry.GetValueOrDefault("NewInternalClient", ""),
                InternalPort = inner,
                Description = entry.GetValueOrDefault("NewPortMappingDescription", ""),
                Enabled = entry.GetValueOrDefault("NewEnabled", "1") != "0"
            });
        }

        return list;
    }

    /// <summary>UPnP ile açılmış bir port yönlendirmesini modemden siler.</summary>
    public async Task DeletePortMappingAsync(string location, PortMapping mapping, CancellationToken ct = default)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        var wan = await FindWanServiceAsync(client, location, ct)
                  ?? throw new InvalidOperationException("Modemin WAN servisi bulunamadı.");

        var body = await SoapRawAsync(client, wan.Control, wan.Type, "DeletePortMapping", ct,
            ("NewRemoteHost", mapping.RemoteHost),
            ("NewExternalPort", mapping.ExternalPort.ToString()),
            ("NewProtocol", mapping.Protocol));
        if (!body) throw new InvalidOperationException("Modem silme isteğini reddetti (bu yönlendirme elle girilmiş olabilir).");
    }

    private static async Task<bool> SoapRawAsync(HttpClient client, Uri control, string serviceType, string action,
        CancellationToken ct, params (string Name, string Value)[] arguments)
    {
        var args = string.Concat(arguments.Select(a => $"<{a.Name}>{System.Security.SecurityElement.Escape(a.Value)}</{a.Name}>"));
        var body =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:{action} xmlns:u=\"{serviceType}\">{args}</u:{action}></s:Body></s:Envelope>";
        using var request = new HttpRequestMessage(HttpMethod.Post, control);
        request.Content = new StringContent(body, Encoding.UTF8, "text/xml");
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{serviceType}#{action}\"");
        using var response = await client.SendAsync(request, ct);
        return response.IsSuccessStatusCode;
    }

    private static string BitRate(string raw) =>
        long.TryParse(raw, out var bps) && bps > 0 ? $"{bps / 1_000_000.0:0.##} Mbps" : "";

    private static string ByteCount(string raw) =>
        long.TryParse(raw, out var bytes) && bytes > 0 ? Format.Bytes(bytes) + " (32 bit sayaç; taşabilir)" : "";

    private static async Task<Dictionary<string, string>> SoapAsync(HttpClient client, Uri control, string serviceType,
        string action, CancellationToken ct, params (string Name, string Value)[] arguments)
    {
        var args = string.Concat(arguments.Select(a => $"<{a.Name}>{System.Security.SecurityElement.Escape(a.Value)}</{a.Name}>"));
        var body =
            "<?xml version=\"1.0\"?>" +
            "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
            $"<s:Body><u:{action} xmlns:u=\"{serviceType}\">{args}</u:{action}></s:Body></s:Envelope>";

        using var request = new HttpRequestMessage(HttpMethod.Post, control);
        request.Content = new StringContent(body, Encoding.UTF8, "text/xml");
        request.Headers.TryAddWithoutValidation("SOAPAction", $"\"{serviceType}#{action}\"");

        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) return new Dictionary<string, string>();

        var doc = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reply = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == action + "Response");
        if (reply == null) return result;
        foreach (var e in reply.Elements()) result[e.Name.LocalName] = e.Value.Trim();
        return result;
    }
}
