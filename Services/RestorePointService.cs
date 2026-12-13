using System.Management;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>Sistem Geri Yükleme noktalarını WMI (root\default:SystemRestore) üzerinden yönetir.</summary>
public sealed class RestorePointService
{
    private const string SrKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
    private const string FrequencyValue = "SystemRestorePointCreationFrequency";

    private static string SystemDrive => (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + "\\";

    /// <summary>Sistem sürücüsünde koruma açık mı? (Kayıt defterindeki RPSessionInterval değerinden okunur.)</summary>
    public bool IsProtectionEnabled()
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(SrKey, false);
            return Convert.ToInt32(key?.GetValue("RPSessionInterval", 0) ?? 0) != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Sistem sürücüsünde Sistem Koruması'nı açar.</summary>
    public Task EnableProtectionAsync()
    {
        return Task.Run(() =>
        {
            using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"),
                new ManagementPath("SystemRestore"), new ObjectGetOptions());
            using var parameters = cls.GetMethodParameters("Enable");
            parameters["Drive"] = SystemDrive;
            using var result = cls.InvokeMethod("Enable", parameters, null);
            var code = Convert.ToUInt32(result?["ReturnValue"] ?? 0u);
            if (code != 0)
                throw new InvalidOperationException($"Sistem Koruması açılamadı (kod {code}). " +
                                                    "Grup ilkesiyle kapatılmış olabilir; 'SystemPropertiesProtection' penceresinden deneyin.");
        });
    }

    /// <summary>
    /// Yeni bir geri yükleme noktası oluşturur. Windows normalde 24 saatte yalnızca bir nokta
    /// oluşturulmasına izin verir; bu sınır işlem süresince geçici olarak kaldırılır.
    /// </summary>
    public Task CreateAsync(string description)
    {
        return Task.Run(() =>
        {
            if (string.IsNullOrWhiteSpace(description)) description = "WinMaster Pro";
            if (description.Length > 250) description = description[..250];

            object? previous = null;
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            try
            {
                using (var key = root.CreateSubKey(SrKey, true))
                {
                    previous = key.GetValue(FrequencyValue);
                    key.SetValue(FrequencyValue, 0, RegistryValueKind.DWord);
                }

                using var cls = new ManagementClass(new ManagementScope(@"\\.\root\default"),
                    new ManagementPath("SystemRestore"), new ObjectGetOptions());
                using var parameters = cls.GetMethodParameters("CreateRestorePoint");
                parameters["Description"] = description;
                parameters["RestorePointType"] = 12; // MODIFY_SETTINGS
                parameters["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
                using var result = cls.InvokeMethod("CreateRestorePoint", parameters, null);
                var code = Convert.ToUInt32(result?["ReturnValue"] ?? 0u);

                if (code != 0)
                {
                    var hint = code switch
                    {
                        1058 => "Sistem Koruması kapalı. Önce 'Sistem Korumasını Aç' düğmesini kullanın.",
                        112 => "Diskte geri yükleme noktası için yeterli alan yok.",
                        5 => "Erişim reddedildi; uygulamayı yönetici olarak çalıştırın.",
                        _ => "Sistem Koruması'nın sistem sürücüsünde açık olduğunu doğrulayın."
                    };
                    throw new InvalidOperationException($"Geri yükleme noktası oluşturulamadı (kod {code}). {hint}");
                }
            }
            finally
            {
                try
                {
                    using var key = root.OpenSubKey(SrKey, true);
                    if (key != null)
                    {
                        if (previous == null) key.DeleteValue(FrequencyValue, false);
                        else key.SetValue(FrequencyValue, previous, RegistryValueKind.DWord);
                    }
                }
                catch
                {
                    // sıklık değeri geri yazılamadıysa kritik değil
                }
            }
        });
    }

    /// <summary>Var olan geri yükleme noktalarını (yeniden eskiye) listeler.</summary>
    public Task<List<RestorePointInfo>> ListAsync()
    {
        return Task.Run(() =>
        {
            var list = new List<RestorePointInfo>();
            try
            {
                using var searcher = new ManagementObjectSearcher(@"root\default", "SELECT * FROM SystemRestore");
                using var results = searcher.Get();
                foreach (ManagementBaseObject item in results)
                {
                    using (item)
                    {
                        DateTime created = DateTime.MinValue;
                        try
                        {
                            var raw = item["CreationTime"]?.ToString();
                            if (!string.IsNullOrEmpty(raw)) created = ManagementDateTimeConverter.ToDateTime(raw);
                        }
                        catch
                        {
                            // tarih çözümlenemedi
                        }

                        list.Add(new RestorePointInfo
                        {
                            SequenceNumber = Convert.ToUInt32(item["SequenceNumber"] ?? 0u),
                            Description = item["Description"]?.ToString() ?? "",
                            CreatedAt = created
                        });
                    }
                }
            }
            catch
            {
                // Sistem Koruması kapalıysa sorgu hata verebilir: boş liste döner
            }

            return list.OrderByDescending(p => p.SequenceNumber).ToList();
        });
    }
}
