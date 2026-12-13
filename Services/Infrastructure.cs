using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>Uygulamanın kullandığı klasörler.</summary>
public static class AppPaths
{
    public static string DataDir => Path.Combine(AppContext.BaseDirectory, "Data");

    public static string RootDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinMasterPro");

    public static string BackupDir => EnsureDir(Path.Combine(RootDir, "Backups"));
    public static string StartupBackupDir => EnsureDir(Path.Combine(RootDir, "Backups", "Baslangic"));

    private static string EnsureDir(string dir)
    {
        Directory.CreateDirectory(dir);
        return dir;
    }
}

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = bytes;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1)
        {
            v /= 1024;
            i++;
        }
        return i == 0 ? $"{bytes} B" : $"{v:0.##} {units[i]}";
    }
}

public static class AdminHelper
{
    public static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

/// <summary>Data klasöründeki JSON kataloglarını okur.</summary>
public static class DataService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static TweakCatalog LoadTweaks()
    {
        var file = Path.Combine(AppPaths.DataDir, "tweaks.json");
        return JsonSerializer.Deserialize<TweakCatalog>(File.ReadAllText(file, Encoding.UTF8), Options) ?? new TweakCatalog();
    }

    public static HiddenToolCatalog LoadTools()
    {
        var file = Path.Combine(AppPaths.DataDir, "hidden_tools.json");
        return JsonSerializer.Deserialize<HiddenToolCatalog>(File.ReadAllText(file, Encoding.UTF8), Options) ?? new HiddenToolCatalog();
    }
}

/// <summary>Komut satırı araçlarını çalıştırıp çıktısını satır satır (canlı) aktarır.</summary>
public static class ProcessRunner
{
    /// <summary>Konsol araçlarının (DISM, netsh ...) kullandığı OEM kod sayfası (Türkçe Windows'ta 857).</summary>
    public static Encoding OemEncoding
    {
        get
        {
            try
            {
                return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            }
            catch
            {
                return Encoding.UTF8;
            }
        }
    }

    public static async Task<int> RunAsync(string file, string arguments, Action<string> onLine,
        CancellationToken ct = default, Encoding? encoding = null)
    {
        var psi = new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = encoding ?? OemEncoding,
            StandardErrorEncoding = encoding ?? OemEncoding
        };

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };

        void Emit(string? data)
        {
            if (data == null) return;
            var line = data.Replace("\0", string.Empty).TrimEnd();
            if (line.Trim().Length == 0) return;
            onLine(line);
        }

        process.OutputDataReceived += (_, e) => Emit(e.Data);
        process.ErrorDataReceived += (_, e) => Emit(e.Data);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // süreç zaten kapanmış olabilir
            }
        });

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    /// <summary>PowerShell betiğini UTF-8 çıktı ile çalıştırır (tırnak sorunlarına karşı EncodedCommand kullanır).</summary>
    public static Task<int> RunPowerShellAsync(string script, Action<string> onLine, CancellationToken ct = default)
    {
        var full = "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $ProgressPreference='SilentlyContinue'; " + script;
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(full));
        return RunAsync("powershell.exe",
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded,
            onLine, ct, Encoding.UTF8);
    }

    public static async Task<(int ExitCode, string Output)> CaptureAsync(string file, string arguments,
        CancellationToken ct = default, Encoding? encoding = null)
    {
        var sb = new StringBuilder();
        var code = await RunAsync(file, arguments, l =>
        {
            lock (sb) sb.AppendLine(l);
        }, ct, encoding).ConfigureAwait(false);
        return (code, sb.ToString());
    }

    public static async Task<(int ExitCode, string Output)> CapturePowerShellAsync(string script, CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        var code = await RunPowerShellAsync(script, l =>
        {
            lock (sb) sb.AppendLine(l);
        }, ct).ConfigureAwait(false);
        return (code, sb.ToString());
    }

    /// <summary>Bir dosyayı/komutu kabuk üzerinden (pencereli) başlatır.</summary>
    public static void ShellStart(string file, string arguments = "")
    {
        Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true });
    }

    /// <summary>Dosya Gezgini'ni verilen dosya seçili olarak açar.</summary>
    public static void RevealInExplorer(string path)
    {
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        else if (Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        else
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
            else
                throw new FileNotFoundException("Dosya ya da klasör bulunamadı.", path);
        }
    }

    /// <summary>explorer.exe süreci görünene dek (en çok timeoutMs) bekler.</summary>
    public static bool WaitForExplorer(int timeoutMs)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until)
        {
            var running = Process.GetProcessesByName("explorer");
            bool any = running.Length > 0;
            foreach (var p in running) p.Dispose();
            if (any) return true;
            Thread.Sleep(250);
        }
        return false;
    }

    public static void RestartExplorer()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            try
            {
                p.Kill();
                p.WaitForExit(5000);
            }
            catch
            {
                // yoksay
            }
            finally
            {
                p.Dispose();
            }
        }

        // Windows (winlogon) kabuğu çoğu zaman kendisi yeniden başlatır; 4 sn içinde başlamadıysa biz başlatırız.
        if (!WaitForExplorer(4000))
            Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
    }
}

/// <summary>Masaüstü kısayolu (.lnk) oluşturma ve çözme (WScript.Shell COM).</summary>
public static class ShortcutService
{
    public static string CreateDesktopShortcut(string name, string target, string arguments, string description)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var safe = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
        var lnk = Path.Combine(desktop, safe + ".lnk");

        var type = Type.GetTypeFromProgID("WScript.Shell")
                   ?? throw new InvalidOperationException("WScript.Shell bileşeni bulunamadı.");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(lnk);
            shortcut.TargetPath = target;
            shortcut.Arguments = arguments;
            shortcut.Description = description.Length > 250 ? description[..250] : description;
            shortcut.WindowStyle = 1;
            shortcut.Save();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }

        return lnk;
    }

    /// <summary>.lnk dosyasının hedefini ve argümanlarını döndürür.</summary>
    public static (string Target, string Arguments) Resolve(string lnkPath)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return ("", "");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic shortcut = shell.CreateShortcut(lnkPath);
            string target = shortcut.TargetPath ?? "";
            string args = shortcut.Arguments ?? "";
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            return (target, args);
        }
        catch
        {
            return ("", "");
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
