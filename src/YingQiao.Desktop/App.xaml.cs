using System.Runtime.InteropServices;
using System.Windows;
using YingQiao.Session;

namespace YingQiao.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool check=e.Args is ["--check"];
        try
        {
            if (!new ControlInput(InputAction.Move).Valid) throw new InvalidOperationException();
            var window=new MainWindow();
            if (!check) { window.Show(); return; }
            nint capture=NativeLibrary.Load("WindowsCapture.dll",typeof(App).Assembly,null);
            try
            {
                foreach (var symbol in new[]{"yq_open","yq_next","yq_cursor","yq_close"})
                    _=NativeLibrary.GetExport(capture,symbol);
            }
            finally { NativeLibrary.Free(capture); }
            nint rtc=NativeLibrary.Load("datachannel.dll",typeof(App).Assembly,null);
            NativeLibrary.Free(rtc);
            Shutdown(0);
        }
        catch (Exception ex)
        {
            if (!check) MessageBox.Show($"映桥启动失败（{ex.GetType().Name}），请重新解压完整应用。","映桥");
            Shutdown(1);
        }
    }
}
