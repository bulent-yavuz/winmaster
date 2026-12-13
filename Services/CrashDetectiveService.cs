using System.Diagnostics.Eventing.Reader;
using System.IO;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Olay Görüntüleyicisi'nin Uygulama günlüğünden çöken (Application Error, olay 1000) ve
/// donan (Application Hang, olay 1002) programları okur, hata kodunu ve hatalı modülü
/// Türkçe olarak yorumlar.
/// </summary>
public sealed class CrashDetectiveService
{
    private const string Query =
        "*[System[Provider[@Name='Application Error' or @Name='Application Hang'] and (EventID=1000 or EventID=1002)]]";

    public Task<List<CrashRecord>> GetRecentAsync(int max = 150, int days = 30, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var list = new List<CrashRecord>();
            var limit = DateTime.Now.AddDays(-days);

            var query = new EventLogQuery("Application", PathType.LogName, Query) { ReverseDirection = true };
            using var reader = new EventLogReader(query);

            for (var record = reader.ReadEvent(); record != null; record = reader.ReadEvent())
            {
                using (record)
                {
                    ct.ThrowIfCancellationRequested();
                    var time = record.TimeCreated ?? DateTime.MinValue;
                    if (time < limit) break;

                    var crash = Parse(record, time);
                    if (crash != null) list.Add(crash);
                    if (list.Count >= max) break;
                }
            }

            return list;
        }, ct);
    }

    public static List<CrashSummary> Summarize(IEnumerable<CrashRecord> records) =>
        records.GroupBy(r => r.AppName, StringComparer.OrdinalIgnoreCase)
            .Select(g => new CrashSummary { AppName = g.Key, Count = g.Count(), Last = g.Max(r => r.Time) })
            .OrderByDescending(s => s.Count)
            .ThenByDescending(s => s.Last)
            .ToList();

    private static CrashRecord? Parse(EventRecord record, DateTime time)
    {
        string P(int index)
        {
            try
            {
                return index < record.Properties.Count ? record.Properties[index].Value?.ToString()?.Trim() ?? "" : "";
            }
            catch
            {
                return "";
            }
        }

        string raw;
        try
        {
            raw = record.FormatDescription() ?? "";
        }
        catch
        {
            raw = "";
        }

        var crash = new CrashRecord { Time = time, EventId = record.Id, RawMessage = raw };

        if (record.Id == 1000)
        {
            // 0 uygulama, 1 sürüm, 3 modül, 6 istisna kodu, 10 uygulama yolu, 11 modül yolu
            crash.AppName = P(0);
            crash.AppVersion = P(1);
            crash.ModuleName = P(3);
            crash.ExceptionCode = NormalizeCode(P(6));
            crash.AppPath = P(10);
            crash.ModulePath = P(11);
        }
        else
        {
            // 0 uygulama, 1 sürüm, 5 uygulama yolu
            crash.AppName = P(0);
            crash.AppVersion = P(1);
            crash.AppPath = P(5);
            if (!LooksLikePath(crash.AppPath)) crash.AppPath = "";
        }

        if (crash.AppName.Length == 0) return null;
        Diagnose(crash);
        return crash;
    }

    private static bool LooksLikePath(string s) => s.Length > 3 && (s.Contains(":\\") || s.StartsWith("\\\\"));

    private static string NormalizeCode(string code)
    {
        code = code.Trim().ToLowerInvariant();
        if (code.StartsWith("0x")) code = code[2..];
        return code.TrimStart('0').PadLeft(8, '0');
    }

    // ------------------------------------------------------------------ Türkçe analiz

    private static void Diagnose(CrashRecord c)
    {
        if (c.IsHang)
        {
            c.Diagnosis = "Program yanıt vermeyi bıraktı (dondu) ve Windows tarafından kapatıldı.";
            c.Suggestion =
                "Tek seferlikse önemli değildir. Tekrarlıyorsa: programı güncelleyin, o sırada diskin ya da belleğin dolup dolmadığına " +
                "bakın (Kaynak İzleyicisi), ağ sürücüsü / harici disk gibi yanıt vermeyen bir kaynağa erişip erişmediğini kontrol edin " +
                "ve programın eklentilerini devre dışı bırakarak deneyin.";
            return;
        }

        var (codeText, codeAdvice) = ExplainCode(c.ExceptionCode);
        var (moduleText, moduleAdvice) = ExplainModule(c.ModuleName, c.AppName);

        c.Diagnosis = $"{codeText} Hatalı modül: {(c.ModuleName.Length > 0 ? c.ModuleName : "bilinmiyor")}. {moduleText}".Trim();
        c.Suggestion = (moduleAdvice + " " + codeAdvice).Trim();
    }

    private static (string Text, string Advice) ExplainCode(string code) => code switch
    {
        "c0000005" => ("Erişim ihlali (0xC0000005): program kendisine ait olmayan bir bellek adresine erişmeye çalıştı.",
            "Programı ve ilgili sürücüleri güncelleyin; sorun birçok farklı programda görülüyorsa Windows Bellek Tanılama ile RAM'i test edin."),
        "c0000409" => ("Yığın arabelleği taşması / hızlı sonlandırma (0xC0000409): program kendi içinde tutarsızlık saptayıp kendini kapattı.",
            "Çoğunlukla programın hatasıdır; güncelleyin ya da onarım kurulumu yapın. Ekran kartı sürücüsünü de güncelleyin."),
        "c0000374" => ("Yığın bozulması (0xC0000374): programın bellek alanı bozuldu.",
            "Programı yeniden kurun, eklentilerini kapatın. Farklı programlarda da görülüyorsa RAM testi ve 'sfc /scannow' çalıştırın."),
        "c00000fd" => ("Yığın taşması (0xC00000FD): program sonsuz döngüye/özyinelemeye girdi.",
            "Programın hatasıdır; güncelleme ya da üreticiye bildirim gerekir."),
        "c000001d" => ("Geçersiz komut (0xC000001D): işlemcinin desteklemediği bir komut çalıştırıldı.",
            "Program işlemcinizin desteklemediği bir komut kümesi (ör. AVX2) gerektiriyor olabilir ya da dosyaları bozulmuş olabilir; yeniden kurun."),
        "c0000135" => ("Gerekli DLL bulunamadı (0xC0000135).",
            "Eksik bileşeni kurun: çoğunlukla Visual C++ Redistributable ya da .NET çalışma zamanı eksiktir."),
        "c0000142" => ("DLL başlatılamadı (0xC0000142).",
            "Programı yeniden kurun, Visual C++ paketlerini onarın ve 'sfc /scannow' çalıştırın."),
        "c0000006" => ("Sayfa okuma hatası (0xC0000006): dosya diskten okunamadı.",
            "Disk ya da ağ sürücüsü sorunu olabilir. Diskin SMART durumunu kontrol edin ve 'chkdsk' çalıştırın."),
        "c0000094" => ("Sıfıra bölme hatası (0xC0000094).", "Programın hatasıdır; güncelleyin."),
        "c0000417" => ("Geçersiz C çalışma zamanı parametresi (0xC0000417).", "Programı ve Visual C++ Redistributable paketlerini güncelleyin."),
        "e0434352" => (".NET istisnası (0xE0434352): program işlenmemiş bir .NET hatası verdi.",
            "Olay Görüntüleyicisi'nde aynı dakikadaki '.NET Runtime' (olay 1026) kaydı hatanın ayrıntısını içerir. Programı ve .NET çalışma zamanını güncelleyin."),
        "e06d7363" => ("İşlenmemiş C++ istisnası (0xE06D7363).",
            "Programın hatasıdır; güncelleyin, ayar/önbellek klasörünü sıfırlamayı deneyin."),
        "80000003" => ("Kesme noktası istisnası (0x80000003): program bilinçli olarak kendini durdurdu.",
            "Çoğunlukla programın iç doğrulaması başarısız olmuştur; güncelleyin ya da yeniden kurun."),
        "40000015" => ("Ölümcül uygulama çıkışı (0x40000015).", "Programı yeniden kurun."),
        "c06d007e" => ("Modül bulunamadı (0xC06D007E): gecikmeli yüklenen bir DLL eksik.",
            "Programı yeniden kurun; eksik bağımlılıkları (Visual C++, DirectX) yükleyin."),
        "" => ("Hata kodu okunamadı.", ""),
        _ => ($"Hata kodu 0x{code.ToUpperInvariant()}.", "Programı güncelleyin; sorun sürerse yeniden kurun.")
    };

    private static (string Text, string Advice) ExplainModule(string module, string app)
    {
        var m = module.ToLowerInvariant();
        if (m.Length == 0) return ("", "");

        if (m.StartsWith("nv") && (m.Contains("ogl") || m.Contains("wgf") || m.Contains("d3d") || m.Contains("gpu") || m.Contains("api")) ||
            m.StartsWith("ati") || m.StartsWith("amd") || m.StartsWith("ig") && (m.Contains("d3d") || m.Contains("xe") || m.Contains("gl")))
            return ("Bu dosya ekran kartı sürücüsüne aittir.",
                "Ekran kartı sürücüsünü üreticinin sitesinden temiz kurulumla güncelleyin; sorun yeni sürücüyle başladıysa bir önceki sürüme dönün.");

        if (m is "d3d11.dll" or "d3d12.dll" or "d3d9.dll" or "dxgi.dll" or "d3d12core.dll" or "dxgkrnl.sys")
            return ("Sorun DirectX / grafik katmanında.",
                "Ekran kartı sürücüsünü güncelleyin, oyun içi katmanları (overlay) kapatın ve oyun dosyalarını doğrulayın.");

        if (m.StartsWith("ucrtbase") || m.StartsWith("msvcp") || m.StartsWith("msvcr") || m.StartsWith("vcruntime"))
            return ("Bu dosya Visual C++ çalışma zamanına aittir; çoğunlukla asıl hata programın kendisindedir.",
                "Visual C++ Redistributable (x86 ve x64) paketlerini onarın/güncelleyin ve programı yeniden kurun.");

        if (m is "clr.dll" or "coreclr.dll" or "mscorwks.dll" or "clrjit.dll" or "mscoreei.dll")
            return ("Bu dosya .NET çalışma zamanına aittir.",
                ".NET çalışma zamanını güncelleyin; .NET Framework için 'DISM /RestoreHealth' ve 'sfc /scannow' çalıştırın.");

        if (m is "ntdll.dll" or "kernelbase.dll" or "kernel32.dll")
            return ("Bu bir Windows çekirdek dosyasıdır; hata genellikle programdan kaynaklanır, Windows dosyası yalnızca hatanın yakalandığı yerdir.",
                "Önce programı güncelleyin/yeniden kurun. Pek çok farklı program aynı modülde çöküyorsa Onarım Merkezi'nden SFC ve DISM çalıştırın.");

        if (m is "combase.dll" or "ole32.dll" or "rpcrt4.dll" or "shell32.dll" or "windows.storage.dll" or "user32.dll" or "gdi32full.dll" or "win32u.dll")
            return ("Bu bir Windows sistem bileşenidir.",
                "Kabuk eklentileri (sağ tık menüsü ekleyen programlar) sık nedendir; son kurduğunuz programları kaldırıp deneyin, ardından SFC çalıştırın.");

        if (m.Contains("chrome") || m.Contains("msedge") || m.Contains("xul") || m.Contains("libcef") || m.Contains("cef"))
            return ("Sorun gömülü tarayıcı (Chromium/CEF) bileşeninde.",
                "Programı güncelleyin, donanım hızlandırmayı kapatmayı ve eklentileri devre dışı bırakmayı deneyin.");

        if (Path.GetFileNameWithoutExtension(module).Equals(Path.GetFileNameWithoutExtension(app), StringComparison.OrdinalIgnoreCase))
            return ("Hata doğrudan programın kendi dosyasında oluştu.",
                "Programı güncelleyin ya da yeniden kurun; ayar dosyalarını sıfırlamak çoğu zaman sorunu çözer.");

        return ("Bu modül programa ya da bir eklentisine ait görünüyor.",
            "Modülün ait olduğu programı/eklentiyi güncelleyin ya da kaldırın.");
    }
}
