using System.Net;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>7) Ağ &amp; İnternet Merkezi: hız testi, canlı hız, bağdaştırıcılar, modem, Wi-Fi, Bluetooth ve ağ araçları.</summary>
public partial class NetworkViewModel : ObservableObject, IPageViewModel
{
    private readonly NetworkInfoService _network;
    private readonly SpeedTestService _speed;
    private readonly UpnpService _upnp;
    private readonly BluetoothService _bluetooth;
    private readonly SecurityService _security;
    private readonly LanDiscoveryService _lan;
    private CancellationTokenSource? _lanCts;
    private readonly DispatcherTimer _liveTimer;

    private CancellationTokenSource? _speedCts;
    private CancellationTokenSource? _toolCts;
    private bool _loaded;

    private string _liveAdapterId = "";
    private (long Received, long Sent)? _lastCounters;
    private DateTime _lastSample;
    private double _peakDown, _peakUp;

    public NetworkViewModel(NetworkInfoService network, SpeedTestService speed, UpnpService upnp, BluetoothService bluetooth,
        SecurityService security, LanDiscoveryService lan)
    {
        _security = security;
        _lan = lan;
        _network = network;
        _speed = speed;
        _upnp = upnp;
        _bluetooth = bluetooth;

        foreach (var preset in _network.CreateDnsPresets()) DnsPresets.Add(preset);

        _liveTimer = new DispatcherTimer(DispatcherPriority.Background, Application.Current.Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _liveTimer.Tick += (_, _) => SampleLive();

        Console.Append("Ağ araçlarının çıktısı burada canlı olarak görünür.");
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        RefreshAdapters();
        await RefreshWifiAsync();
        await RefreshBluetoothAsync();
    }

    // ================================================================== İNTERNET HIZ TESTİ

    public ObservableCollection<SpeedTestResult> History { get; } = new();
    public ObservableCollection<InfoPair> ConnectionInfo { get; } = new();

    [ObservableProperty] private bool _isSpeedExpanded;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsNotTesting))] private bool _isTesting;
    [ObservableProperty] private string _speedSubtitle = "İndirme, yükleme, gecikme ve jitter ölçümü";
    [ObservableProperty] private string _speedPhase = "Hazır";
    [ObservableProperty] private double _speedPercent;
    [ObservableProperty] private string _downloadText = "—";
    [ObservableProperty] private string _uploadText = "—";
    [ObservableProperty] private string _pingText = "—";
    [ObservableProperty] private string _jitterText = "—";
    [ObservableProperty] private string _liveMbpsText = "";

    public bool IsNotTesting => !IsTesting;

    [RelayCommand]
    private async Task RunSpeedTestAsync()
    {
        if (IsTesting) return;
        var cts = _speedCts = new CancellationTokenSource();
        IsTesting = true;
        IsSpeedExpanded = true;
        DownloadText = UploadText = PingText = JitterText = "…";
        SpeedPercent = 0;

        try
        {
            if (ConnectionInfo.Count == 0)
            {
                foreach (var pair in await _speed.GetConnectionInfoAsync(cts.Token)) ConnectionInfo.Add(pair);
            }

            var progress = new Progress<SpeedProgress>(p =>
            {
                SpeedPhase = p.Phase;
                SpeedPercent = p.Fraction * 100;
                LiveMbpsText = p.CurrentMbps > 0 ? $"{p.CurrentMbps:0.0} Mbps" : "";
            });

            var result = await Task.Run(() => _speed.RunAsync(progress, cts.Token));

            DownloadText = $"{result.DownloadMbps:0.0}";
            UploadText = $"{result.UploadMbps:0.0}";
            PingText = $"{result.PingMs:0}";
            JitterText = $"{result.JitterMs:0.0}";
            SpeedPhase = "Test tamamlandı";
            LiveMbpsText = "";
            SpeedSubtitle = $"Son sonuç: ↓ {result.DownloadMbps:0.0} Mbps  •  ↑ {result.UploadMbps:0.0} Mbps  •  ping {result.PingMs:0} ms";
            History.Insert(0, result);
            while (History.Count > 8) History.RemoveAt(History.Count - 1);
        }
        catch (OperationCanceledException)
        {
            SpeedPhase = "Test iptal edildi";
            DownloadText = UploadText = PingText = JitterText = "—";
        }
        catch (Exception ex)
        {
            SpeedPhase = "Test yapılamadı: " + ex.Message;
            DownloadText = UploadText = PingText = JitterText = "—";
        }
        finally
        {
            SpeedPercent = 0;
            LiveMbpsText = "";
            IsTesting = false;
            cts.Dispose();
            _speedCts = null;
        }
    }

    [RelayCommand]
    private void CancelSpeedTest() => _speedCts?.Cancel();

    // ================================================================== CANLI AĞ HIZI

    [ObservableProperty] private bool _isLiveExpanded;
    [ObservableProperty] private string _liveSubtitle = "Şu anda ağ üzerinden geçen veri (açınca ölçüm başlar)";
    [ObservableProperty] private string _liveDownText = "—";
    [ObservableProperty] private string _liveUpText = "—";
    [ObservableProperty] private string _livePeakText = "";
    [ObservableProperty] private string _liveAdapterText = "";

    partial void OnIsLiveExpandedChanged(bool value)
    {
        if (!value)
        {
            _liveTimer.Stop();
            return;
        }

        var primary = _network.GetPrimary();
        if (primary == null)
        {
            LiveAdapterText = "Etkin bir internet bağlantısı bulunamadı.";
            return;
        }

        _liveAdapterId = primary.Id;
        _lastCounters = null;
        _peakDown = _peakUp = 0;
        LiveAdapterText = $"{primary.Name}  •  {primary.TypeText}  •  bağlantı (link) hızı {primary.SpeedText}";
        _liveTimer.Start();
    }

    private void SampleLive()
    {
        var counters = _network.ReadCounters(_liveAdapterId);
        var now = DateTime.UtcNow;
        if (counters == null) return;

        if (_lastCounters != null)
        {
            double seconds = Math.Max(0.2, (now - _lastSample).TotalSeconds);
            double down = Math.Max(0, counters.Value.Received - _lastCounters.Value.Received) * 8 / seconds / 1_000_000;
            double up = Math.Max(0, counters.Value.Sent - _lastCounters.Value.Sent) * 8 / seconds / 1_000_000;
            _peakDown = Math.Max(_peakDown, down);
            _peakUp = Math.Max(_peakUp, up);

            LiveDownText = $"{down:0.00}";
            LiveUpText = $"{up:0.00}";
            LivePeakText = $"En yüksek: ↓ {_peakDown:0.0} Mbps  •  ↑ {_peakUp:0.0} Mbps";
            LiveSubtitle = $"Şu an: ↓ {down:0.0} Mbps  •  ↑ {up:0.0} Mbps";
        }

        _lastCounters = counters;
        _lastSample = now;
    }

    // ================================================================== BAĞDAŞTIRICILAR

    public ObservableCollection<AdapterInfo> Adapters { get; } = new();
    [ObservableProperty] private string _adaptersSubtitle = "Ethernet, Wi-Fi ve sanal bağdaştırıcılar";

    [RelayCommand]
    private void RefreshAdapters()
    {
        try
        {
            var list = _network.GetAdapters();
            Adapters.Clear();
            foreach (var a in list) Adapters.Add(a);
            AdaptersSubtitle = $"{list.Count} bağdaştırıcı  •  {list.Count(a => a.IsUp)} bağlı";
            CurrentDnsText = _network.GetPrimary() is { } p ? $"{p.Name}: {(p.Dns.Length > 0 ? p.Dns : "DNS yok")}" : "Etkin bağlantı yok";
        }
        catch (Exception ex)
        {
            AdaptersSubtitle = "Okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ToggleAdapterAsync(AdapterInfo? adapter)
    {
        if (adapter == null) return;
        bool enable = !adapter.IsUp;
        if (!enable && !Dialogs.ConfirmWarning(
                $"'{adapter.Name}' bağdaştırıcısı devre dışı bırakılacak.\n\nİnternete bu bağdaştırıcıyla bağlıysanız bağlantınız kesilir. Devam edilsin mi?"))
            return;

        try
        {
            await _network.SetAdapterEnabledAsync(adapter.Name, enable);
            await Task.Delay(2500);
            RefreshAdapters();
            Status = $"{adapter.Name}: {(enable ? "etkinleştirme" : "devre dışı bırakma")} komutu gönderildi.";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private void OpenNetworkConnections() => TryStart("ncpa.cpl");

    // ================================================================== MODEM / YÖNLENDİRİCİ

    public ObservableCollection<InfoPair> ModemInfo { get; } = new();
    [ObservableProperty] private string _modemSubtitle = "Marka, model, dış IP, hat hızı ve bağlantı süresi";
    [ObservableProperty] private bool _isModemBusy;
    [ObservableProperty] private bool _isModemExpanded;
    private string _modemUrl = "";

    [RelayCommand]
    private async Task ReadModemAsync()
    {
        if (IsModemBusy) return;
        IsModemBusy = true;
        IsModemExpanded = true;
        ModemInfo.Clear();
        ModemSubtitle = "Modem bilgileri okunuyor...";

        try
        {
            var primary = _network.GetPrimary();
            if (primary == null)
            {
                ModemSubtitle = "Ağ geçidi olan etkin bir bağlantı bulunamadı.";
                return;
            }

            _modemUrl = "http://" + primary.Gateway;
            ModemInfo.Add(new InfoPair("Modem (ağ geçidi) adresi", primary.Gateway));
            ModemInfo.Add(new InfoPair("Bu bilgisayarın modeme bağlantısı", $"{primary.Name}  •  {primary.TypeText}  •  {primary.SpeedText}"));

            var mac = await Task.Run(() => NetworkInfoService.GetMac(primary.Gateway));
            if (mac.Length > 0) ModemInfo.Add(new InfoPair("Modemin MAC adresi", mac));

            var ping = await _network.PingAsync(primary.Gateway, 5);
            ModemInfo.Add(new InfoPair("Modeme gecikme (5 ping)",
                ping.Received == 0
                    ? "Yanıt yok"
                    : $"ortalama {ping.AvgMs:0.#} ms  (en az {ping.MinMs:0} / en çok {ping.MaxMs:0})  •  kayıp {ping.Sent - ping.Received}/{ping.Sent}"));

            // UPnP: marka/model ve WAN bilgileri
            string? location = null;
            try
            {
                location = await _upnp.DiscoverAsync(primary.IPv4, primary.Gateway);
            }
            catch
            {
                // çoklu yayın engellenmiş olabilir
            }

            if (location == null)
            {
                ModemInfo.Add(new InfoPair("UPnP",
                    "Modem UPnP ile yanıt vermedi. Marka, model ve hat hızı için modem arayüzünde UPnP'yi açın ya da arayüze giriş yapın."));
            }
            else
            {
                try
                {
                    foreach (var pair in await _upnp.ReadDeviceAsync(location))
                    {
                        if (pair.Label == "Yönetim arayüzü" && Uri.TryCreate(pair.Value, UriKind.Absolute, out _)) _modemUrl = pair.Value;
                        ModemInfo.Add(pair);
                    }
                }
                catch (Exception ex)
                {
                    ModemInfo.Add(new InfoPair("UPnP", "Cihaz bulundu ama bilgileri okunamadı: " + ex.Message));
                }
            }

            foreach (var pair in await _speed.GetConnectionInfoAsync())
            {
                if (ModemInfo.All(p => p.Label != pair.Label)) ModemInfo.Add(pair);
            }

            var model = ModemInfo.FirstOrDefault(p => p.Label == "Model")?.Value;
            var maker = ModemInfo.FirstOrDefault(p => p.Label == "Üretici")?.Value;
            ModemSubtitle = !string.IsNullOrEmpty(model)
                ? $"{maker} {model}  •  {primary.Gateway}".Trim()
                : $"{primary.Gateway}  •  {ModemInfo.Count} bilgi okundu";
        }
        catch (Exception ex)
        {
            ModemSubtitle = "Okunamadı: " + ex.Message;
        }
        finally
        {
            IsModemBusy = false;
        }
    }

    [RelayCommand]
    private void OpenModemPage()
    {
        if (_modemUrl.Length == 0)
        {
            var primary = _network.GetPrimary();
            if (primary == null)
            {
                Status = "Ağ geçidi bulunamadı.";
                return;
            }
            _modemUrl = "http://" + primary.Gateway;
        }
        TryStart(_modemUrl);
    }

    // ================================================================== WI-FI

    public ObservableCollection<InfoPair> WifiStatus { get; } = new();
    public ObservableCollection<WifiProfile> WifiProfiles { get; } = new();
    [ObservableProperty] private string _wifiSubtitle = "Bağlantı durumu, sinyal ve kayıtlı ağlar";
    [ObservableProperty] private string _nearbyText = "";

    [RelayCommand]
    private async Task RefreshWifiAsync()
    {
        try
        {
            var status = await _network.GetWifiStatusAsync();
            WifiStatus.Clear();
            foreach (var p in status) WifiStatus.Add(p);

            var profiles = await _network.GetWifiProfilesAsync();
            WifiProfiles.Clear();
            foreach (var name in profiles) WifiProfiles.Add(new WifiProfile { Name = name });

            WifiSubtitle = status.Count == 0
                ? "Wi-Fi bağdaştırıcısı yok ya da kablosuz hizmeti kapalı"
                : $"{status.Count} durum bilgisi  •  {profiles.Count} kayıtlı ağ";
        }
        catch (Exception ex)
        {
            WifiSubtitle = "Okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ShowWifiDetailsAsync(WifiProfile? profile)
    {
        if (profile == null) return;
        try
        {
            profile.Details = await _network.GetWifiProfileDetailsAsync(profile.Name);
        }
        catch (Exception ex)
        {
            profile.Details = "Okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ScanNearbyAsync()
    {
        NearbyText = "Çevredeki ağlar taranıyor...";
        try
        {
            NearbyText = await _network.GetNearbyWifiAsync();
            if (NearbyText.Length == 0) NearbyText = "Ağ bulunamadı.";
        }
        catch (Exception ex)
        {
            NearbyText = "Taranamadı: " + ex.Message;
        }
    }

    // ================================================================== BLUETOOTH

    public ObservableCollection<InfoPair> BluetoothInfo { get; } = new();
    public ObservableCollection<BluetoothDeviceInfo> BluetoothDevices { get; } = new();
    [ObservableProperty] private string _bluetoothSubtitle = "Bluetooth donanımı ve eşleşmiş cihazlar";

    [RelayCommand]
    private async Task RefreshBluetoothAsync()
    {
        try
        {
            var info = await _bluetooth.GetRadioInfoAsync();
            BluetoothInfo.Clear();
            foreach (var p in info) BluetoothInfo.Add(p);

            var devices = await _bluetooth.GetDevicesAsync();
            BluetoothDevices.Clear();
            foreach (var d in devices) BluetoothDevices.Add(d);

            var radio = info.FirstOrDefault()?.Value ?? "";
            BluetoothSubtitle = $"Donanım: {radio}  •  {devices.Count} cihaz  •  {devices.Count(d => d.IsConnected)} bağlı";
        }
        catch (Exception ex)
        {
            BluetoothSubtitle = "Okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task RemoveBluetoothAsync(BluetoothDeviceInfo? device)
    {
        if (device == null) return;
        if (!device.CanRemove)
        {
            Status = "Bluetooth LE cihazlarının eşleşmesi Windows Ayarlar > Bluetooth ekranından kaldırılır.";
            return;
        }

        if (!Dialogs.ConfirmWarning($"'{device.Name}' cihazının eşleşmesi kaldırılacak.\n\nYeniden kullanmak için cihazı baştan eşleştirmeniz gerekir. Devam edilsin mi?"))
            return;

        try
        {
            await _bluetooth.RemoveAsync(device);
            Status = "Eşleşme kaldırıldı: " + device.Name;
            await RefreshBluetoothAsync();
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private void OpenBluetoothSettings() => TryStart("ms-settings:bluetooth");

    [RelayCommand]
    private void OpenBluetoothFileTransfer() => TryStart("fsquirt.exe");

    // ================================================================== AĞDAKİ CİHAZLAR

    public ObservableCollection<NetDevice> Devices { get; } = new();
    [ObservableProperty] private string _devicesSubtitle = "Modeminize bağlı bilgisayar, telefon ve diğer cihazlar";
    [ObservableProperty] private bool _isScanningLan;
    [ObservableProperty] private bool _isDevicesExpanded;

    [RelayCommand]
    private async Task ScanLanAsync()
    {
        if (IsScanningLan) return;
        IsScanningLan = true;
        IsDevicesExpanded = true;
        var cts = _lanCts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(m => DevicesSubtitle = m);
            var list = await Task.Run(() => _network.ScanLanAsync(progress, cts.Token));
            list = list.OrderBy(d => IPAddress.TryParse(d.Ip, out var a) ? a.GetAddressBytes()[3] : 0).ToList();

            // Önce çıplak listeyi göster, sonra her cihazın ne olduğunu öğren.
            Devices.Clear();
            foreach (var d in list) Devices.Add(d);

            var primary = _network.GetPrimary();
            if (primary != null)
            {
                await Task.Run(() => _lan.EnrichAsync(list, primary, progress, cts.Token));
                Devices.Clear();
                foreach (var d in list) Devices.Add(d);
            }

            int known = list.Count(d => d.TypeText != "Tanımlanamadı");
            DevicesSubtitle = $"{list.Count} cihaz bulundu  •  {known} tanesi tanındı" +
                              (known < list.Count ? $"  •  {list.Count - known} tanesi kendini tanıtmıyor" : "");
        }
        catch (OperationCanceledException)
        {
            DevicesSubtitle = "Tarama iptal edildi";
        }
        catch (Exception ex)
        {
            DevicesSubtitle = "Taranamadı: " + ex.Message;
        }
        finally
        {
            IsScanningLan = false;
            _lanCts = null;
            cts.Dispose();
        }
    }

    [RelayCommand]
    private void CancelLanScan()
    {
        if (_lanCts == null) return;
        DevicesSubtitle = "İptal ediliyor...";
        try { _lanCts.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Ağdaki bir Windows bilgisayarın kurulum tarihi, sahibi, oturum açan kullanıcısı gibi ayrıntılarını okur.</summary>
    [RelayCommand]
    private async Task ReadComputerDetailsAsync(NetDevice? device)
    {
        if (device == null) return;
        device.RemoteDetails = "Bilgisayara bağlanılıyor (en çok 10-20 saniye sürer)...";
        device.RemoteDetails = await _lan.ReadRemoteComputerAsync(device.Ip);
    }

    [RelayCommand]
    private void OpenDeviceWeb(NetDevice? device)
    {
        if (device == null) return;
        var url = device.OpenPorts.Contains(80) ? $"http://{device.Ip}"
            : device.OpenPorts.Contains(443) ? $"https://{device.Ip}"
            : device.OpenPorts.Contains(8080) ? $"http://{device.Ip}:8080"
            : $"http://{device.Ip}:5000";
        TryStart(url);
    }

    [RelayCommand]
    private void OpenDeviceShares(NetDevice? device)
    {
        if (device != null) TryStart($@"\\{device.Ip}");
    }

    [RelayCommand]
    private void CopyDeviceInfo(NetDevice? device)
    {
        if (device == null) return;
        var text = string.Join(Environment.NewLine, device.Details.Select(p => $"{p.Label}: {p.Value}"));
        if (device.RemoteDetails.Length > 0) text += Environment.NewLine + device.RemoteDetails;
        Dialogs.CopyToClipboard(text);
    }

    // ================================================================== DNS

    public ObservableCollection<DnsPreset> DnsPresets { get; } = new();
    [ObservableProperty] private string _currentDnsText = "";
    [ObservableProperty] private bool _isDnsBusy;

    [RelayCommand]
    private async Task MeasureDnsAsync()
    {
        if (IsDnsBusy) return;
        IsDnsBusy = true;
        try
        {
            foreach (var preset in DnsPresets) preset.LatencyText = "ölçülüyor...";
            await Task.WhenAll(DnsPresets.Select(async preset =>
            {
                var ms = await _network.MeasureDnsAsync(preset.Primary);
                preset.LatencyText = ms.HasValue ? $"{ms.Value:0} ms" : "yanıt yok";
            }));
            Status = "DNS yanıt süreleri ölçüldü. Düşük olan daha hızlıdır.";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
        finally
        {
            IsDnsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyDnsAsync(DnsPreset? preset)
    {
        if (preset == null) return;
        var primary = _network.GetPrimary();
        if (primary == null)
        {
            Status = "Etkin bir bağlantı bulunamadı.";
            return;
        }

        if (!Dialogs.Confirm($"'{primary.Name}' bağlantısının DNS sunucuları değiştirilecek:\n\n{preset.Name}: {preset.Servers}\n\n" +
                             "İstediğiniz zaman 'Otomatiğe Dön' ile geri alabilirsiniz. Devam edilsin mi?"))
            return;

        await RunDnsChangeAsync(primary.Name, preset.Primary, preset.Secondary, $"DNS {preset.Name} olarak ayarlandı.");
    }

    [RelayCommand]
    private async Task ResetDnsAsync()
    {
        var primary = _network.GetPrimary();
        if (primary == null)
        {
            Status = "Etkin bir bağlantı bulunamadı.";
            return;
        }
        await RunDnsChangeAsync(primary.Name, null, null, "DNS otomatiğe (modemden alınan) döndürüldü.");
    }

    private async Task RunDnsChangeAsync(string adapter, string? primaryDns, string? secondaryDns, string done)
    {
        IsTerminalOpen = true;
        try
        {
            await Task.Run(() => _network.SetDnsAsync(adapter, primaryDns, secondaryDns, Console.Append));
            await Task.Delay(800);
            RefreshAdapters();
            Status = done;
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Console.Append("✖ " + ex.Message);
        }
    }

    // ================================================================== GÜVENLİK: BU BİLGİSAYAR

    public ObservableCollection<InfoPair> FirewallInfo { get; } = new();
    public ObservableCollection<SecurityFinding> PcFindings { get; } = new();
    [ObservableProperty] private string _pcSecuritySubtitle = "Bağlantı bekleyen programlar, risk düzeyleri ve engelleme";
    [ObservableProperty] private bool _isPcSecurityBusy;
    [ObservableProperty] private bool _isPcSecurityExpanded;

    [RelayCommand]
    private async Task ScanPcSecurityAsync()
    {
        if (IsPcSecurityBusy) return;
        IsPcSecurityBusy = true;
        IsPcSecurityExpanded = true;
        PcSecuritySubtitle = "Açık portlar ve güvenlik duvarı inceleniyor...";
        try
        {
            var firewall = await _security.GetFirewallStatusAsync();
            FirewallInfo.Clear();
            foreach (var p in firewall) FirewallInfo.Add(p);

            var ports = await _network.GetListeningPortsAsync();
            var findings = await _security.AnalyzePortsAsync(ports);
            PcFindings.Clear();
            foreach (var f in findings) PcFindings.Add(f);

            int high = findings.Count(f => f.Level == "Yüksek" && !f.IsBlocked);
            int medium = findings.Count(f => f.Level == "Orta" && !f.IsBlocked);
            bool firewallOff = firewall.Any(p => p.Value.StartsWith("KAPALI", StringComparison.Ordinal));
            PcSecuritySubtitle = $"{findings.Count} açık port  •  {high} yüksek, {medium} orta riskli" +
                                 (firewallOff ? "  •  GÜVENLİK DUVARI KAPALI" : "  •  güvenlik duvarı açık");
        }
        catch (Exception ex)
        {
            PcSecuritySubtitle = "İncelenemedi: " + ex.Message;
        }
        finally
        {
            IsPcSecurityBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleBlockAsync(SecurityFinding? finding)
    {
        if (finding == null || !finding.CanBlock) return;
        bool block = !finding.IsBlocked;

        if (block && !Dialogs.ConfirmWarning(
                $"Windows Güvenlik Duvarı'na şu kural eklenecek:\n\n{finding.Protocol} {finding.Port} portuna GELEN tüm bağlantıları engelle\n\n" +
                "Bu portu kullanan program ağdaki diğer cihazlardan erişilemez olur (ör. dosya paylaşımı, uzak masaüstü, veritabanı). " +
                "İstediğiniz zaman 'Engeli Kaldır' ile geri alabilirsiniz. Devam edilsin mi?"))
            return;

        IsTerminalOpen = true;
        try
        {
            await _security.SetBlockedAsync(finding, block, Console.Append);
            Status = $"{finding.Protocol} {finding.Port}: {(block ? "engellendi" : "engel kaldırıldı")}.";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Console.Append("✖ " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenFirewallSettings() => TryStart("wf.msc");

    // ================================================================== GÜVENLİK: MODEM / İNTERNETE AÇIK PORTLAR

    public ObservableCollection<InfoPair> ExposureInfo { get; } = new();
    public ObservableCollection<PortMapping> Mappings { get; } = new();
    public ObservableCollection<SecurityFinding> GatewayFindings { get; } = new();
    [ObservableProperty] private string _exposureSubtitle = "Modemde açılmış port yönlendirmeleri ve modemin açık servisleri";
    [ObservableProperty] private bool _isExposureBusy;
    [ObservableProperty] private bool _isExposureExpanded;
    private string _upnpLocation = "";

    [RelayCommand]
    private async Task ScanExposureAsync()
    {
        if (IsExposureBusy) return;
        IsExposureBusy = true;
        IsExposureExpanded = true;
        ExposureSubtitle = "Modem inceleniyor...";
        ExposureInfo.Clear();
        Mappings.Clear();
        GatewayFindings.Clear();

        try
        {
            var primary = _network.GetPrimary();
            if (primary == null)
            {
                ExposureSubtitle = "Ağ geçidi olan etkin bir bağlantı bulunamadı.";
                return;
            }

            _modemUrl = "http://" + primary.Gateway;
            ExposureInfo.Add(new InfoPair("Modem / ağ geçidi", primary.Gateway));

            foreach (var pair in await _speed.GetConnectionInfoAsync())
            {
                if (pair.Label.StartsWith("Genel", StringComparison.Ordinal)) ExposureInfo.Add(pair);
            }

            // 1) UPnP port yönlendirmeleri
            string? location = null;
            try
            {
                location = await _upnp.DiscoverAsync(primary.IPv4, primary.Gateway);
            }
            catch
            {
                // çoklu yayın engellenmiş olabilir
            }

            _upnpLocation = location ?? "";
            if (location == null)
            {
                ExposureInfo.Add(new InfoPair("UPnP", "KAPALI ya da yanıt vermiyor. Bu iyi: programlar modemde kendiliğinden port açamaz. " +
                                                       "Elle girilmiş yönlendirmeler yalnızca modem arayüzünde görünür."));
            }
            else
            {
                ExposureInfo.Add(new InfoPair("UPnP", "AÇIK: ağdaki herhangi bir program, size sormadan modemde internete port açabilir."));
                try
                {
                    var mappings = await _upnp.GetPortMappingsAsync(location);
                    foreach (var m in mappings)
                    {
                        _security.Assess(m);
                        Mappings.Add(m);
                    }
                    ExposureInfo.Add(new InfoPair("UPnP ile açılmış yönlendirme", mappings.Count == 0 ? "Yok" : $"{mappings.Count} adet (aşağıda)"));
                }
                catch (Exception ex)
                {
                    ExposureInfo.Add(new InfoPair("Port yönlendirmeleri", "Okunamadı: " + ex.Message));
                }
            }

            // 2) Modemin yerel ağa açık servisleri
            var open = await _security.ScanGatewayAsync(primary.Gateway);
            foreach (var f in open) GatewayFindings.Add(f);

            int risky = Mappings.Count(m => m.Level == "Yüksek") + open.Count(f => f.Level == "Yüksek");
            ExposureSubtitle = $"{Mappings.Count} port yönlendirmesi  •  modemde {open.Count} açık servis" +
                               (risky > 0 ? $"  •  {risky} YÜKSEK riskli" : "");
        }
        catch (Exception ex)
        {
            ExposureSubtitle = "İncelenemedi: " + ex.Message;
        }
        finally
        {
            IsExposureBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveMappingAsync(PortMapping? mapping)
    {
        if (mapping == null || _upnpLocation.Length == 0) return;
        if (!Dialogs.ConfirmWarning(
                $"Modemdeki şu port yönlendirmesi kaldırılacak:\n\n{mapping.Title}\n{mapping.Subtitle}\n\n" +
                "Bu portu kullanan program (oyun, kamera, uzaktan erişim) internetten erişilemez olur; program çalışıyorsa yönlendirmeyi yeniden açabilir. Devam edilsin mi?"))
            return;

        try
        {
            await _upnp.DeletePortMappingAsync(_upnpLocation, mapping);
            Mappings.Remove(mapping);
            Status = "Port yönlendirmesi kaldırıldı: " + mapping.Title;
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private void OpenExternalScan() => TryStart("https://www.grc.com/shieldsup");

    // ================================================================== VPN / GÜVENLİK DUVARI CİHAZI

    public ObservableCollection<InfoPair> VpnInfo { get; } = new();
    public ObservableCollection<VpnProfile> VpnProfiles { get; } = new();
    [ObservableProperty] private string _vpnSubtitle = "VPN durumu, tünel türü, kayıtlı bağlantılar ve ağdaki güvenlik duvarı cihazı";
    [ObservableProperty] private bool _isVpnBusy;
    [ObservableProperty] private bool _isVpnExpanded;

    [RelayCommand]
    private async Task RefreshVpnAsync()
    {
        if (IsVpnBusy) return;
        IsVpnBusy = true;
        IsVpnExpanded = true;
        VpnSubtitle = "VPN durumu inceleniyor...";
        try
        {
            var adapters = _network.GetAdapters();
            var gateway = adapters.Where(a => a.IsUp && a.Gateway.Length > 0 && !SecurityService.LooksLikeVpn(a))
                .OrderBy(a => a.IsVirtual).Select(a => a.Gateway).FirstOrDefault() ?? "";

            var overview = await _security.GetVpnOverviewAsync(adapters, gateway);
            VpnInfo.Clear();
            foreach (var p in overview.Summary) VpnInfo.Add(p);

            foreach (var pair in await _speed.GetConnectionInfoAsync())
            {
                if (pair.Label.StartsWith("Genel", StringComparison.Ordinal) || pair.Label.StartsWith("İnternet", StringComparison.Ordinal))
                    VpnInfo.Add(new InfoPair("Şu an internette görünen: " + pair.Label, pair.Value));
            }

            VpnProfiles.Clear();
            foreach (var p in overview.Profiles) VpnProfiles.Add(p);
            VpnSubtitle = overview.Headline;
        }
        catch (Exception ex)
        {
            VpnSubtitle = "İncelenemedi: " + ex.Message;
        }
        finally
        {
            IsVpnBusy = false;
        }
    }

    [RelayCommand]
    private async Task ToggleVpnAsync(VpnProfile? profile)
    {
        if (profile == null) return;
        if (profile.Name.Contains('"'))
        {
            Status = "Bu bağlantı adı desteklenmiyor.";
            return;
        }

        // Kayıtlı kullanıcı adı/parola yoksa rasdial bağlanamaz; o durumda Windows VPN ayarlarından bağlanılır.
        if (profile.IsConnected)
            await RunToolAsync("VPN bağlantısını kes: " + profile.Name, "rasdial.exe", $"\"{profile.Name}\" /DISCONNECT");
        else
            await RunToolAsync("VPN'e bağlan: " + profile.Name, "rasdial.exe", $"\"{profile.Name}\"");

        await Task.Delay(1500);
        RefreshAdapters();
        await RefreshVpnAsync();
    }

    [RelayCommand]
    private void OpenVpnSettings() => TryStart("ms-settings:network-vpn");

    // ================================================================== BAĞLANTI ARAÇLARI + TERMİNAL

    public ConsoleLog Console { get; } = new();

    [ObservableProperty] private string _hostText = "google.com";
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private bool _isToolRunning;
    [ObservableProperty] private string _toolTitle = "Ping, izleme ve DNS komutlarının canlı çıktısı";
    [ObservableProperty] private string _status = "";

    private string? ValidHost()
    {
        var host = (HostText ?? "").Trim();
        // Komut satırına eklenecek tek değer: yalnızca alan adı / IP karakterlerine izin verilir.
        if (host.Length == 0 || host.Length > 253 || !host.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or ':' or '_'))
        {
            Status = "Geçerli bir alan adı ya da IP adresi yazın (ör. google.com).";
            return null;
        }
        return host;
    }

    private async Task RunToolAsync(string title, string file, string arguments)
    {
        if (IsToolRunning) return;
        var cts = _toolCts = new CancellationTokenSource();
        IsToolRunning = true;
        IsTerminalOpen = true;
        ToolTitle = "Çalışıyor: " + title;
        Console.Append($"══════ {title} ══════");
        Console.Append($"> {file} {arguments}");
        try
        {
            var code = await Task.Run(() => ProcessRunner.RunAsync(file, arguments, Console.Append, cts.Token));
            ToolTitle = "Tamamlandı: " + title;
            if (code != 0) Console.Append($"  (çıkış kodu {code})");
        }
        catch (OperationCanceledException)
        {
            Console.Append("■ İptal edildi.");
            ToolTitle = "İptal edildi: " + title;
        }
        catch (Exception ex)
        {
            Console.Append("✖ HATA: " + ex.Message);
            ToolTitle = "Hata: " + title;
        }
        finally
        {
            Console.Append("");
            IsToolRunning = false;
            cts.Dispose();
            _toolCts = null;
        }
    }

    [RelayCommand]
    private async Task PingHostAsync()
    {
        if (ValidHost() is { } host) await RunToolAsync("Ping " + host, "ping.exe", "-n 6 " + host);
    }

    [RelayCommand]
    private async Task TraceHostAsync()
    {
        if (ValidHost() is { } host) await RunToolAsync("Yol izleme " + host, "tracert.exe", "-d -h 20 -w 1500 " + host);
    }

    [RelayCommand]
    private async Task LookupHostAsync()
    {
        if (ValidHost() is { } host) await RunToolAsync("DNS sorgusu " + host, "nslookup.exe", host);
    }

    [RelayCommand]
    private Task IpConfigAsync() => RunToolAsync("IP yapılandırması", "ipconfig.exe", "/all");

    [RelayCommand]
    private Task FlushDnsAsync() => RunToolAsync("DNS önbelleğini temizle", "ipconfig.exe", "/flushdns");

    [RelayCommand]
    private async Task RenewIpAsync()
    {
        if (!Dialogs.Confirm("IP adresi bırakılıp yeniden alınacak; bağlantı birkaç saniye kesilir. Devam edilsin mi?")) return;
        await RunToolAsync("IP adresini bırak", "ipconfig.exe", "/release");
        await RunToolAsync("IP adresini yenile", "ipconfig.exe", "/renew");
        RefreshAdapters();
    }

    [RelayCommand]
    private void CancelTool() => _toolCts?.Cancel();

    [RelayCommand]
    private void ClearConsole() => Console.Clear();

    private void TryStart(string target)
    {
        try
        {
            ProcessRunner.ShellStart(target);
        }
        catch (Exception ex)
        {
            Status = "Açılamadı: " + ex.Message;
        }
    }
}
