using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using YingQiao.Session;

namespace YingQiao.Desktop;

public partial class MainWindow : Window
{
    private sealed record Adapter(IPAddress Ip)
    {
        public override string ToString() => Ip.Equals(IPAddress.Loopback) ? "127.0.0.1  ·  仅本机演示" : Ip.ToString();
    }

    private readonly DispatcherTimer _countdown=new() { Interval=TimeSpan.FromSeconds(1) };
    private readonly Stopwatch _offerAge=new();
    private string? _offer;
    private CancellationTokenSource? _active;
    private HostSession? _host;
    private ViewerSession? _viewer;
    private TaskCompletionSource<Access>? _decision;
    private bool _exit, _help, _registered;
    private string? _stopReason;
    private Rect _savedBounds;
    private WindowState _savedState;
    private const int HotkeyId=18278;
    private nint _handle;

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint hwnd,int id);

    public MainWindow()
    {
        InitializeComponent();
        _renewal.Tick+=ValidateLogin;
        Loaded+=(_,_)=>Account.Focus();
        RefreshNetworks();
        CanvasArea.SizeChanged+=(_,_)=>DrawPointer();
        _countdown.Tick+=(_,_)=>UpdateOfferTime();
        SourceInitialized+=(_,_)=>{
            _handle=new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(_handle)?.AddHook(WatchKey);
            SystemEvents.SessionSwitch+=SessionChanged;
            SystemEvents.PowerModeChanged+=PowerChanged;
            SystemEvents.DisplaySettingsChanged+=DisplayChanged;
        };
        Closed+=(_,_)=>{
            _renewal.Stop();
            SystemEvents.SessionSwitch-=SessionChanged;
            SystemEvents.PowerModeChanged-=PowerChanged;
            SystemEvents.DisplaySettingsChanged-=DisplayChanged;
        };
    }

    private nint WatchKey(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        if (message==0x0312 && (int)w==HotkeyId) { Stop(); handled=true; }
        return 0;
    }

    private void SessionChanged(object sender,SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.InvokeAsync(()=>Stop("桌面会话已切换，连接已结束。"));
    }

    private void PowerChanged(object sender,PowerModeChangedEventArgs e)
    {
        if (e.Mode==PowerModes.Suspend) Dispatcher.InvokeAsync(()=>Stop("电脑即将休眠，连接已结束。"));
    }

    private void DisplayChanged(object? sender,EventArgs e) =>
        Dispatcher.InvokeAsync(()=>{ if (_host!=null) Stop("显示设置已更改，请重新创建邀请。"); });

    private void RefreshNetworks()
    {
        var before=(Addresses.SelectedItem as Adapter)?.Ip;
        try { Addresses.ItemsSource=Invitation.LocalAddresses().Select(ip=>new Adapter(ip)).ToList(); }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        { Addresses.ItemsSource=new[]{new Adapter(IPAddress.Loopback)}; }
        Addresses.SelectedItem=Addresses.Items.OfType<Adapter>().FirstOrDefault(a=>a.Ip.Equals(before));
        if (Addresses.SelectedIndex<0) Addresses.SelectedIndex=0;
    }

    private void UpdateOfferTime()
    {
        int left=Math.Max(0,300-(int)_offerAge.Elapsed.TotalSeconds);
        OfferHint.Text=$"等待连接 · 剩余 {left/60:00}:{left%60:00}";
    }

    private void Stop(string? reason=null)
    {
        if (_active==null) return;
        _stopReason=reason ?? "已结束本次会话。";
        _host?.RevokeControl();
        _active.Cancel();
    }

    private void StopClick(object sender,RoutedEventArgs e) => Stop();

    private void ClosingApp(object? sender,CancelEventArgs e)
    {
        if (_active==null) return;
        e.Cancel=true;
        _exit=true;
        Stop();
    }

    private void OnStateChanged(object? sender,EventArgs e)
    {
        if (Hosting.IsVisible && WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
    }

    private async Task RunSessionAsync(Func<CancellationToken,Task> run)
    {
        if (_active!=null || _login==null) return;
        _active=new CancellationTokenSource();
        _stopReason=null;
        Modes.IsEnabled=SettingsButton.IsEnabled=Join.IsEnabled=Paste.IsEnabled=RequestInput.IsEnabled=InviteText.IsEnabled=Addresses.IsEnabled=false;
        try { await _login.Check(_active.Token); await run(_active.Token); }
        catch (Exception ex)
        {
            _stopReason ??= ex switch {
                TimeoutException or UnauthorizedAccessException or InvalidDataException or FormatException=>ex.Message,
                WebSocketException=>"网关连接已结束，请确认服务可用并创建新邀请。",
                AuthenticationException=>"未能验证连接。请通过可信渠道重新获取完整邀请。",
                SocketException=>"连接失败。请检查局域网地址、邀请是否有效及防火墙设置。",
                EndOfStreamException=>"对方已断开连接。",
                IOException when ex.InnerException is SocketException=>"网络连接已中断。",
                IOException=>ex.Message,
                OperationCanceledException=>"连接已取消或超时，请稍后重试。",
                DllNotFoundException or BadImageFormatException or EntryPointNotFoundException=>"原生组件无法加载，请完整解压 Windows x64 版本。",
                _=>$"会话意外结束（{ex.GetType().Name}）。请重新建立连接。"
            };
        }
        finally
        {
            _countdown.Stop();
            _offer=null;
            _host=null;
            _viewer=null;
            _decision=null;
            _active.Dispose();
            _active=null;
            if (_registered) { UnregisterHotKey(_handle,HotkeyId); _registered=false; }
            if (Hosting.Visibility==Visibility.Visible) RestoreWindow();
            if (CanvasArea.IsMouseCaptured) CanvasArea.ReleaseMouseCapture();
            Screen.Source=null;
            _cursor=default;
            DrawPointer();
            WaitingFrame.Visibility=Visibility.Visible;
            Stats.Text="";
            RouteLabel.Text="";
            Prompt.Visibility=Hosting.Visibility=Viewing.Visibility=CancelOffer.Visibility=Visibility.Collapsed;
            Home.Visibility=Visibility.Visible;
            Home.IsEnabled=true;
            _help=false;
            Join.IsEnabled=Paste.IsEnabled=RequestInput.IsEnabled=InviteText.IsEnabled=Addresses.IsEnabled=Create.IsEnabled=true;
            RequestInput.IsChecked=false;
            Modes.IsEnabled=SettingsButton.IsEnabled=true;
            OfferHint.Text="邀请 5 分钟内有效，仅可使用一次。";
            SwitchMode(_online);
            Message.Text=_stopReason ?? "本次会话已结束。";
            Title="映桥 · 远程协助";
            if (_login==null) { Home.Visibility=Visibility.Collapsed;Home.IsEnabled=false; }
            RefreshNetworks();
            if (_exit) _=Dispatcher.InvokeAsync(Close);
        }
    }

    private async void CreateClick(object sender,RoutedEventArgs e)
    {
        if (_offer!=null)
        {
            try
            {
                Clipboard.SetText(_offer);
                Message.Text="邀请已复制。请通过可信渠道发给对方，收到请求后再核对验证码。";
            }
            catch (COMException) { Message.Text="剪贴板被占用，请稍后重新复制。"; }
            return;
        }
        var login=_login;
        if(login==null)return;
        await RunSessionAsync(async ct=>{
            Create.IsEnabled=false;
            CancelOffer.Visibility=Visibility.Visible;
            if (_online) StateLabel.Text="正在申请设备码";
            using var online=_online ? await PublicOffer.CreateAsync(_server,login.Token,!_relayOnly,ct) : null;
            using var lan=_online ? null : new Offer(((Adapter)Addresses.SelectedItem).Ip);
            _offer=online?.Invite.Export() ?? lan!.Invite.Export();
            if (online!=null)
            {
                var id=online.Invite.DeviceId;
                PublicCaption.Text="本次设备码";
                PublicNumber.Text=$"{id[..3]}  {id[3..6]}  {id[6..]}";
                PublicSub.Text="临时口令   "+online.Invite.Password;
            }
            _offerAge.Restart();
            Create.IsEnabled=true;
            Create.Content="复制邀请";
            StateLabel.Text="等待对方加入";
            Message.Text="点击“复制邀请”并安全地发给对方。现在还没有共享任何画面。";
            UpdateOfferTime();
            _countdown.Start();
            using var host=await (online?.AcceptAsync(ct) ?? lan!.AcceptAsync(ct));
            _host=host;
            _offer=null;
            PublicSub.Text="邀请已使用";
            Create.IsEnabled=false;
            _countdown.Stop();
            _decision=new(TaskCreationOptions.RunContinuationsAsynchronously);
            _help=false;
            ShowPrompt("收到协助请求",$"{host.RemoteAddress}，对方申请{(host.CanGrantControl?"查看主屏幕并操作键鼠":"查看主屏幕")}。请通过语音等独立渠道核对验证码。",
                host.Code,"只有双方数字相同且你信任对方时才允许。请先关闭敏感窗口和通知，60 秒内未确认将自动拒绝。","拒绝",true,host.CanGrantControl);
            Activate();
            Access result;
            try { result=await _decision.Task.WaitAsync(TimeSpan.FromSeconds(60),ct); }
            catch (TimeoutException) { result=Access.Deny; }
            _decision=null;
            if(online!=null) await login.Report(online.ActivityId,result,ct);
            await host.AnswerAsync(result,ct);
            ct.ThrowIfCancellationRequested();
            if (host.Permission==Access.Deny) { _stopReason="本次请求已拒绝或超时，未共享画面。"; return; }
            CompactWindow(host);
            host.RouteChanged+=route=>Dispatcher.Invoke(()=>UpdateHostDetail(host));
            await Task.Run(()=>host.RunAsync(()=>new WindowsDesktop(),ct),ct);
        });
    }

    private void PasteClick(object sender,RoutedEventArgs e)
    {
        try
        {
            var text=Clipboard.GetText().Trim();
            if (text.Length>256 || !(text.StartsWith("YQ1|",StringComparison.Ordinal) || text.StartsWith("YQ2|",StringComparison.Ordinal)))
            { Message.Text="剪贴板里没有完整邀请，请复制对方发来的 YQ1 或 YQ2 邀请。"; return; }
            SwitchMode(text.StartsWith("YQ2|",StringComparison.Ordinal));
            InviteText.Text=text;
        }
        catch (COMException) { Message.Text="无法访问剪贴板，请手动粘贴。"; }
    }

    private async void JoinClick(object sender,RoutedEventArgs e)
    {
        var login=_login;
        if(login==null)return;
        Invitation? invite=null;
        PublicInvite? online=null;
        string text=InviteText.Text.Trim();
        try
        {
            if (text.StartsWith("YQ2|",StringComparison.Ordinal) || (_online && !text.StartsWith("YQ1|",StringComparison.Ordinal)))
                online=PublicInvite.Parse(text,_server);
            else invite=Invitation.Parse(text);
            if(online!=null && online.Gateway!=login.Server) throw new FormatException("该邀请来自其他网关，请核实邀请来源。");
            SwitchMode(online!=null);
        }
        catch (FormatException ex) { Message.Text=ex.Message; InviteText.Focus(); return; }
        string target=online==null ? invite!.Address.Address.ToString() : $"{online.Gateway.Authority} · 设备码 {online.DeviceId}";
        bool control=RequestInput.IsChecked==true;
        InviteText.Clear();
        await RunSessionAsync(async ct=>{
            ShowPrompt("正在建立连接",target,null,"正在验证对方的临时证书。","取消");
            void ShowCode(string code)=>Dispatcher.Invoke(()=>ShowPrompt("等待对方确认",$"{target}。请通过语音等独立渠道与共享方核对验证码。",
                    code,"对方可以拒绝请求，或仅允许查看屏幕。请等待对方确认。","取消"));
            using var viewer=online==null
                ? await ViewerSession.ConnectAsync(invite!,control,ShowCode,ct)
                : await ViewerSession.ConnectPublicAsync(online,control,!_relayOnly,ShowCode,ct,login);
            _viewer=viewer;
            ct.ThrowIfCancellationRequested();
            _previousMove=0;
            Prompt.Visibility=Home.Visibility=Visibility.Collapsed;
            Viewing.Visibility=Visibility.Visible;
            Title=$"映桥 · {target}";
            RouteLabel.Text=viewer.Transport;
            viewer.RouteChanged+=route=>Dispatcher.Invoke(()=>RouteLabel.Text=route);
            ViewerLabel.Text=viewer.Permission==Access.Control ? "可控制 · 点击画面后使用键鼠，按 F12 退出输入" : "仅查看 · 对方的主屏幕";
            int frames=0;
            long last=Stopwatch.GetTimestamp();
            await viewer.RunAsync(async bytes=>{
                var image=Jpeg.Decode(bytes);
                frames++;
                await Dispatcher.InvokeAsync(()=>{
                    if (ct.IsCancellationRequested) return;
                    WaitingFrame.Visibility=Visibility.Collapsed;
                    Screen.Source=image;
                    double seconds=Stopwatch.GetElapsedTime(last).TotalSeconds;
                    if (Stats.Text.Length==0 || seconds>=1)
                    {
                        Stats.Text=$"{image.PixelWidth} × {image.PixelHeight}"+(seconds>=1?$"   {frames/seconds:0.#} FPS":"");
                        last=Stopwatch.GetTimestamp(); frames=0;
                    }
                },DispatcherPriority.Render,ct);
            },()=>Dispatcher.Invoke(()=>{
                DropInput();
                ViewerLabel.Text="仅查看 · 对方已收回键鼠控制";
            }),ct,cursor=>Dispatcher.Invoke(()=>{ _cursor=cursor; DrawPointer(); }));
        });
    }

    private void ShowPrompt(string title,string detail,string? code,string note,string dismiss,bool view=false,bool control=false)
    {
        Home.IsEnabled=false;
        PromptTitle.Text=title;
        PromptDetail.Text=detail;
        CodeBlock.Visibility=code==null?Visibility.Collapsed:Visibility.Visible;
        Code.Text=code==null?"":$"{code[..3]} {code[3..]}";
        PromptNote.Text=note;
        Dismiss.Content=dismiss;
        View.Visibility=view?Visibility.Visible:Visibility.Collapsed;
        Control.Visibility=control?Visibility.Visible:Visibility.Collapsed;
        Prompt.Visibility=Visibility.Visible;
        Dismiss.Focus();
    }

    private void HelpClick(object sender,RoutedEventArgs e)
    {
        _help=true;
        if (_online)
        {
            ShowPrompt("如何通过公网协助",
                "1   两台电脑都需要登录。请联系管理员获取账号。\n\n2   共享方创建邀请并私下发送给协助方。协助方粘贴完整邀请，按需申请键鼠控制。\n\n3   双方核对验证码，分享屏幕前先关闭敏感窗口。共享方可随时停止。",null,
                "公网会话通过加密中继传输。后台记录双方账号、配对时长和初次授权结果。","知道了");
            return;
        }
        ShowPrompt("如何发起远程协助",
            "1   双方在同一局域网内打开映桥。共享方选中本机的局域网地址，创建并复制邀请，通过可信渠道发给协助方。\n\n2   协助方粘贴邀请，需要操作时勾选申请键鼠控制，然后发起连接。\n\n3   双方核对验证码。共享方确认后，协助方才能看到主屏幕。共享方可以随时收回控制或停止共享。",null,
            "本机演示请选择 127.0.0.1，并再打开一个映桥窗口。演示只允许查看，可能出现画面递归。","知道了");
    }

    private void DismissClick(object sender,RoutedEventArgs e)
    {
        if (_help) { _help=false; Prompt.Visibility=Visibility.Collapsed; Home.IsEnabled=true; }
        else if (_decision!=null) _decision.TrySetResult(Access.Deny);
        else Stop();
    }

    private void ViewClick(object sender,RoutedEventArgs e) => _decision?.TrySetResult(Access.View);
    private void ControlClick(object sender,RoutedEventArgs e) => _decision?.TrySetResult(Access.Control);

    private void CompactWindow(HostSession host)
    {
        _savedState=WindowState;
        _savedBounds=RestoreBounds;
        WindowState=WindowState.Normal;
        Prompt.Visibility=Home.Visibility=Visibility.Collapsed;
        Hosting.Visibility=Visibility.Visible;
        ResizeMode=ResizeMode.NoResize;
        MinHeight=MinWidth=0;
        Width=560; Height=118;
        Left=SystemParameters.WorkArea.Left+(SystemParameters.WorkArea.Width-Width)/2;
        Top=SystemParameters.WorkArea.Top+8;
        Topmost=true;
        _registered=RegisterHotKey(_handle,HotkeyId,0x4006,0x7B);
        UpdateHostDetail(host);
        SetHostLabel(host.Permission);
    }

    private void UpdateHostDetail(HostSession host)
    {
        HostDetail.Text=$"{host.RemoteAddress}  ·  {host.Transport}  ·  "+(_registered?"Ctrl + Shift + F12 停止":"点击右侧停止");
    }

    private void SetHostLabel(Access permission)
    {
        bool allow=permission==Access.Control;
        Title=SharingLabel.Text=allow?"正在共享主屏幕 · 可操作键鼠":"正在共享主屏幕 · 仅查看";
        Revoke.Visibility=allow?Visibility.Visible:Visibility.Collapsed;
    }

    private void RestoreWindow()
    {
        Topmost=false;
        ResizeMode=ResizeMode.CanResize;
        MinWidth=870; MinHeight=660;
        if (!_savedBounds.IsEmpty)
        {
            Left=_savedBounds.Left; Top=_savedBounds.Top;
            Width=_savedBounds.Width; Height=_savedBounds.Height;
        }
        WindowState=_savedState==WindowState.Maximized?WindowState.Maximized:WindowState.Normal;
    }

    private void RevokeClick(object sender,RoutedEventArgs e)
    {
        _host?.RevokeControl();
        SetHostLabel(Access.View);
    }
}
