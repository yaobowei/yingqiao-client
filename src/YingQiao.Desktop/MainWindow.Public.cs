using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using YingQiao.Session;

namespace YingQiao.Desktop;

public partial class MainWindow
{
    private bool _online, _relayOnly=true, _validating;
    private GatewayLogin? _login;
    private readonly string _server="https://yq.wuxiany.com";
    internal MainWindow(Uri testServer):this()
    {
        if (!testServer.IsLoopback) throw new ArgumentOutOfRangeException(nameof(testServer));
        _server=testServer.GetLeftPart(UriPartial.Authority);
    }
    private readonly DispatcherTimer _renewal=new(){Interval=TimeSpan.FromSeconds(45)};

    private async void SignIn(object sender,RoutedEventArgs e)
    {
        if (!SignInButton.IsEnabled || _login!=null) return;
        if (string.IsNullOrWhiteSpace(Account.Text) || LoginPassword.Password.Length==0)
        { LoginHint.Text="请输入账号和密码。";return; }
        SignInButton.IsEnabled=false;
        LoginHint.Text="正在验证账号…";
        try
        {
            _login=await GatewayLogin.LoginAsync(_server,Account.Text.Trim(),LoginPassword.Password,default);
            LoginPanel.Visibility=Visibility.Collapsed;
            Home.Visibility=Visibility.Visible;
            Home.IsEnabled=true;
            _renewal.Start();
            SettingsButton.Content=_login.Name+"  ·  退出登录";
            SwitchMode(true);
        }
        catch(UnauthorizedAccessException ex) {LoginHint.Text=ex.Message;}
        catch(Exception) {LoginHint.Text="无法连接登录服务，请检查网络后重试。";}
        finally { LoginPassword.Clear();SignInButton.IsEnabled=true; }
    }

    private async void SignOut(object sender,RoutedEventArgs e)
    {
        if (_active!=null) return;
        var login=_login;
        LockScreen("已退出登录。");
        if(login!=null) try {await login.Logout(default);} catch(Exception) { }
    }

    private void LockScreen(string reason)
    {
        _renewal.Stop();
        _login=null;
        Stop(reason);
        InviteText.Clear();
        RequestInput.IsChecked=false;
        Home.Visibility=Visibility.Collapsed;
        Home.IsEnabled=false;
        Prompt.Visibility=Visibility.Collapsed;
        LoginPanel.Visibility=Visibility.Visible;
        LoginHint.Text=reason;
        LoginPassword.Focus();
    }

    private async void ValidateLogin(object? sender,EventArgs e)
    {
        var current=_login;
        if(_validating || current==null) return;
        _validating=true;
        try {await current.Check(default);}
        catch(Exception)
        {
            if (_login==current) LockScreen("登录已失效或无法验证，请重新登录。");
        }
        finally { _validating=false; }
    }

    private void SelectPublic(object sender,RoutedEventArgs e)=>SwitchMode(true);
    private void SelectLan(object sender,RoutedEventArgs e)=>SwitchMode(false);

    private void SwitchMode(bool online)
    {
        _online=online;
        var active=online ? PublicMode : LanMode;
        var inactive=online ? LanMode : PublicMode;
        active.Background=(Brush)FindResource("Accent");
        active.Foreground=Brushes.White;
        inactive.Background=Brushes.Transparent;
        inactive.Foreground=(Brush)FindResource("Muted");
        PageTitle.Text=online ? "公网远程协助" : "远程协助";
        LocalFields.Visibility=online ? Visibility.Collapsed : Visibility.Visible;
        PublicFields.Visibility=online ? Visibility.Visible : Visibility.Collapsed;
        InvitePlaceholder.Text=online ? "粘贴 YQ2 邀请，或输入设备码与临时口令" : "粘贴以 YQ1 开头的邀请";
        Message.Text=online
            ? (_relayOnly?"仅使用端到端加密中继。每次连接都需要共享方确认。":"确认后优先尝试 P2P 直连，失败时使用加密中继。仅接收可信来源的邀请。")
            : "连接使用 TLS 加密。请在同一局域网内使用，共享期间可随时断开。";
        PublicCaption.Text="共享网关";

        PublicNumber.Text=new Uri(_server).Authority;
        PublicSub.Text="登录后建立加密中继 · 每次协助都需要确认";
        Create.Content="创建邀请";
        StateLabel.Text=online ? "公网模式" : "本机就绪";
    }
}
