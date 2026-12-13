using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using WinMasterPro.Services;
using WinMasterPro.ViewModels;

namespace WinMasterPro;

public partial class App : Application
{
    private const string NoElevateSwitch = "--yukseltme-denendi";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // OEM kod sayfalarını (ör. 857 Türkçe) konsol çıktısı için kullanılabilir yap.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) => LogError(args.ExceptionObject as Exception);

        // Manifest zaten yönetici yetkisi ister; bu denetim manifestin devre dışı kaldığı
        // durumlar (ör. farklı bir başlatıcıyla çalıştırma) için ikinci güvencedir.
        bool alreadyRetried = e.Args.Contains(NoElevateSwitch, StringComparer.OrdinalIgnoreCase);
        if (!AdminHelper.IsAdministrator() && !alreadyRetried && TryRelaunchElevated())
        {
            Shutdown();
            return;
        }

        var window = new MainWindow { DataContext = new MainViewModel() };
        MainWindow = window;
        window.Show();
    }

    private static bool TryRelaunchElevated()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            // Anahtar, yükseltme sonuç vermezse sonsuz yeniden başlatma döngüsünü önler.
            Process.Start(new ProcessStartInfo(exe, NoElevateSwitch) { UseShellExecute = true, Verb = "runas" });
            return true;
        }
        catch
        {
            // Kullanıcı UAC istemini reddetti: kısıtlı kipte devam edilir.
            MessageBox.Show(
                "WinMaster Pro yönetici yetkisi olmadan başlatıldı.\n\n" +
                "HKLM ayarları, servisler, onarım araçları ve geri yükleme noktası çalışmayacaktır.",
                "WinMaster Pro", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    /// <summary>Beklenmeyen hataları %ProgramData%\WinMasterPro\hata.log dosyasına yazar.</summary>
    private static void LogError(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            System.IO.Directory.CreateDirectory(AppPaths.RootDir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(AppPaths.RootDir, "hata.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}{Environment.NewLine}{Environment.NewLine}", Encoding.UTF8);
        }
        catch
        {
            // günlük yazılamadıysa yapacak bir şey yok
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError(e.Exception);
        MessageBox.Show("Beklenmeyen bir hata oluştu:\n\n" + e.Exception.Message, "WinMaster Pro",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
