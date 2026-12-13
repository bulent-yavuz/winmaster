using System.Management;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Bluetooth donanımını ve cihazlarını listeler. Klasik cihazlar Windows Bluetooth API'sinden
/// (bağlı / eşleşmiş durumu ve son kullanım zamanıyla), Bluetooth LE cihazları ise aygıt
/// listesinden (WMI) okunur.
/// </summary>
public sealed class BluetoothService
{
    // ------------------------------------------------------------------ P/Invoke (BluetoothApis.dll)

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public int dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public int dwSize;
        public long Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLUETOOTH_FIND_RADIO_PARAMS
    {
        public int dwSize;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_RADIO_INFO
    {
        public int dwSize;
        public long Address;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)] public string szName;
        public uint ulClassofDevice;
        public ushort lmpSubversion;
        public ushort manufacturer;
    }

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(ref BLUETOOTH_DEVICE_SEARCH_PARAMS searchParams, ref BLUETOOTH_DEVICE_INFO deviceInfo);

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindNextDevice(IntPtr hFind, ref BLUETOOTH_DEVICE_INFO deviceInfo);

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstRadio(ref BLUETOOTH_FIND_RADIO_PARAMS findParams, out IntPtr hRadio);

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BluetoothFindRadioClose(IntPtr hFind);

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    private static extern uint BluetoothGetRadioInfo(IntPtr hRadio, ref BLUETOOTH_RADIO_INFO radioInfo);

    [DllImport("BluetoothApis.dll", SetLastError = true)]
    private static extern uint BluetoothRemoveDevice(ref long address);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    // ------------------------------------------------------------------ yardımcılar

    private static string FormatAddress(long address)
    {
        var bytes = BitConverter.GetBytes(address);
        return string.Join(":", bytes.Take(6).Reverse().Select(b => b.ToString("X2")));
    }

    private static string DeviceKind(uint classOfDevice) => ((classOfDevice >> 8) & 0x1F) switch
    {
        1 => "Bilgisayar",
        2 => "Telefon",
        3 => "Ağ erişim noktası",
        4 => "Ses / görüntü (kulaklık, hoparlör)",
        5 => "Çevre birimi (klavye, fare, oyun kolu)",
        6 => "Yazıcı / tarayıcı / kamera",
        7 => "Giyilebilir cihaz",
        8 => "Oyuncak",
        9 => "Sağlık cihazı",
        _ => "Bluetooth cihazı"
    };

    private static string TimeText(SYSTEMTIME t)
    {
        try
        {
            if (t.Year < 1990) return "";
            var utc = new DateTime(t.Year, t.Month, t.Day, t.Hour, t.Minute, t.Second, DateTimeKind.Utc);
            return utc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        }
        catch
        {
            return "";
        }
    }

    // ------------------------------------------------------------------ donanım

    /// <summary>Bluetooth alıcısının (radyo) ve servisinin durumu. Donanım yoksa ilk satır bunu söyler.</summary>
    public Task<List<InfoPair>> GetRadioInfoAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<InfoPair>();
            try
            {
                var findParams = new BLUETOOTH_FIND_RADIO_PARAMS { dwSize = Marshal.SizeOf<BLUETOOTH_FIND_RADIO_PARAMS>() };
                var find = BluetoothFindFirstRadio(ref findParams, out var radio);
                if (find == IntPtr.Zero)
                {
                    list.Add(new InfoPair("Bluetooth donanımı", "Bulunamadı ya da kapalı"));
                }
                else
                {
                    try
                    {
                        var info = new BLUETOOTH_RADIO_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_RADIO_INFO>() };
                        if (BluetoothGetRadioInfo(radio, ref info) == 0)
                        {
                            list.Add(new InfoPair("Bluetooth donanımı", "Var ve açık"));
                            list.Add(new InfoPair("Bilgisayarın Bluetooth adı", info.szName ?? ""));
                            list.Add(new InfoPair("Bluetooth adresi", FormatAddress(info.Address)));
                            list.Add(new InfoPair("LMP alt sürümü / üretici kodu", $"{info.lmpSubversion} / {info.manufacturer}"));
                        }
                        else
                        {
                            list.Add(new InfoPair("Bluetooth donanımı", "Var (ayrıntı okunamadı)"));
                        }
                    }
                    finally
                    {
                        if (radio != IntPtr.Zero) CloseHandle(radio);
                        BluetoothFindRadioClose(find);
                    }
                }
            }
            catch (Exception ex)
            {
                list.Add(new InfoPair("Bluetooth donanımı", "Okunamadı: " + ex.Message));
            }

            try
            {
                using var service = new ServiceController("bthserv");
                list.Add(new InfoPair("Bluetooth Destek Hizmeti", service.Status == ServiceControllerStatus.Running ? "Çalışıyor" : "Çalışmıyor (" + service.Status + ")"));
            }
            catch
            {
                // servis yok
            }

            return list;
        });
    }

    // ------------------------------------------------------------------ cihazlar

    public Task<List<BluetoothDeviceInfo>> GetDevicesAsync()
    {
        return Task.Run(() =>
        {
            var devices = new List<BluetoothDeviceInfo>();

            // --- Klasik Bluetooth: eşleşmiş ve bağlı cihazlar
            try
            {
                var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
                {
                    dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                    fReturnAuthenticated = true,
                    fReturnRemembered = true,
                    fReturnConnected = true,
                    fReturnUnknown = false,
                    fIssueInquiry = false, // yeni cihaz araması yapılmaz; liste anında gelir
                    cTimeoutMultiplier = 0,
                    hRadio = IntPtr.Zero
                };
                var info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };

                var find = BluetoothFindFirstDevice(ref search, ref info);
                if (find != IntPtr.Zero)
                {
                    try
                    {
                        do
                        {
                            devices.Add(new BluetoothDeviceInfo
                            {
                                Name = string.IsNullOrWhiteSpace(info.szName) ? "(adsız cihaz)" : info.szName,
                                Address = FormatAddress(info.Address),
                                RawAddress = info.Address,
                                Kind = DeviceKind(info.ulClassofDevice),
                                IsConnected = info.fConnected,
                                IsPaired = info.fAuthenticated || info.fRemembered,
                                LastUsedText = TimeText(info.stLastUsed)
                            });
                            info = new BLUETOOTH_DEVICE_INFO { dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>() };
                        } while (BluetoothFindNextDevice(find, ref info));
                    }
                    finally
                    {
                        BluetoothFindDeviceClose(find);
                    }
                }
            }
            catch
            {
                // Bluetooth API kullanılamıyor (donanım yok)
            }

            // --- Bluetooth LE: aygıt listesinde görünen cihazlar
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\cimv2",
                    @"SELECT Name, DeviceID, Status FROM Win32_PnPEntity WHERE DeviceID LIKE 'BTHLE\\DEV[_]%'");
                using var results = searcher.Get();
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        var id = item["DeviceID"]?.ToString() ?? "";
                        var name = item["Name"]?.ToString() ?? "";
                        // BTHLE\DEV_AABBCCDDEEFF\...
                        var hex = id.Length >= 22 ? id.Substring(10, 12) : "";
                        var address = hex.Length == 12 && hex.All(Uri.IsHexDigit)
                            ? string.Join(":", Enumerable.Range(0, 6).Select(i => hex.Substring(i * 2, 2).ToUpperInvariant()))
                            : "";
                        if (name.Length == 0) continue;
                        if (devices.Any(d => d.Address == address && address.Length > 0)) continue;

                        devices.Add(new BluetoothDeviceInfo
                        {
                            Name = name,
                            Address = address,
                            Kind = "Düşük enerjili cihaz",
                            IsLowEnergy = true,
                            IsPaired = true,
                            IsConnected = string.Equals(item["Status"]?.ToString(), "OK", StringComparison.OrdinalIgnoreCase)
                        });
                    }
                }
            }
            catch
            {
                // WMI kullanılamıyor
            }

            return devices.OrderByDescending(d => d.IsConnected)
                .ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        });
    }

    /// <summary>Klasik bir cihazın eşleşmesini kaldırır.</summary>
    public Task RemoveAsync(BluetoothDeviceInfo device)
    {
        return Task.Run(() =>
        {
            long address = device.RawAddress;
            uint code = BluetoothRemoveDevice(ref address);
            if (code != 0) throw new InvalidOperationException($"Eşleşme kaldırılamadı (kod {code}).");
        });
    }
}
