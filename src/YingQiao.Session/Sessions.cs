using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Threading.Channels;

namespace YingQiao.Session;

public interface IDesktop : IDisposable
{
    // Null represents no changed pixels. Never return more than one frame per poll.
    byte[]? Capture();
    CursorState Cursor => default;
    void Apply(ControlInput input);
    void Release();
}

public abstract class LiveSession : IDisposable
{
    private readonly IDisposable _client;
    private readonly SslStream _stream;
    private int _started;
    private protected readonly Wire Wire;
    private protected volatile Access Grant;
    public Access Permission => Grant;

    public string Transport => _client is PublicTunnel t ? t.Route : "局域网";
    public event Action<string>? RouteChanged;

    private protected LiveSession(IDisposable client, SslStream stream)
        => (_client, _stream, Wire) = (client, stream, new Wire(stream));

    private protected async Task SelectRouteAsync(bool host,CancellationToken ct)
    {
        if (_client is not PublicTunnel tunnel) return;
        await tunnel.SelectAsync(_stream,host,ct).ConfigureAwait(false);
        RouteChanged?.Invoke(tunnel.Route);
    }

    private protected async Task DuplexAsync(Func<CancellationToken,Task> receive,
        Func<CancellationToken,Task> send, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _started,1)!=0 || Grant==Access.Deny)
            throw new InvalidOperationException("会话未获授权或已结束。");
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var close = lifetime.Token.Register(_client.Dispose);
        var read=Task.Run(()=>receive(lifetime.Token));
        var write=Task.Run(()=>send(lifetime.Token));
        var end=await Task.WhenAny(read,write).ConfigureAwait(false);
        lifetime.Cancel();
        try { await Task.WhenAll(read,write).ConfigureAwait(false); }
        catch { /* Propagate the original failure, not the other loop's shutdown. */ }
        ct.ThrowIfCancellationRequested();
        await end.ConfigureAwait(false);
    }

    public void Dispose()
    {
        _client.Dispose();
        _stream.Dispose();
        GC.SuppressFinalize(this);
    }
}

public sealed class HostSession : LiveSession
{
    private readonly object _gate = new();
    private IDesktop? _device;
    private int _answered;
    private readonly long _arrival=Stopwatch.GetTimestamp();
    private bool _notifyView;
    public string RemoteAddress { get; }
    public string Code { get; }
    public bool CanGrantControl { get; }

    internal HostSession(TcpClient client, SslStream stream, IPAddress address, string code, bool control)
        : base(client,stream) => (RemoteAddress,Code,CanGrantControl)=(address.ToString(),code,control);

    internal HostSession(PublicTunnel tunnel,SslStream stream,string label,string code,bool control)
        : base(tunnel,stream) => (RemoteAddress,Code,CanGrantControl)=(label,code,control);

    public async Task AnswerAsync(Access decision, CancellationToken ct)
    {
        if (decision is not (Access.View or Access.Deny) && !(decision==Access.Control && CanGrantControl))
            throw new InvalidOperationException("未申请控制或正在连接本机。");
        if (Interlocked.Exchange(ref _answered,1)!=0)
            throw new InvalidOperationException("已经处理过此请求。");
        if (Stopwatch.GetElapsedTime(_arrival) >= TimeSpan.FromSeconds(60)) decision=Access.Deny;
        await Wire.WriteAsync(Kind.Decision,[(byte)decision],ct).ConfigureAwait(false);
        Grant=decision;
    }

    // Revocation and input injection share the same lock. No queued keys can land after return.
    public void RevokeControl()
    {
        lock (_gate)
        {
            if (Grant!=Access.Control) return;
            Grant=Access.View;
            _notifyView=true;
            _device?.Release();
        }
    }

    public async Task RunAsync(Func<IDesktop> createDevice, CancellationToken ct)
    {
        if (Grant==Access.Deny) throw new InvalidOperationException("共享前需要本机授权。");
        await SelectRouteAsync(true,ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        using var device=createDevice();
        lock (_gate) _device=device;
        using var stop=ct.Register(RevokeControl);
        try { await DuplexAsync(ReceiveAsync, t=>SendFramesAsync(device,t),ct).ConfigureAwait(false); }
        finally
        {
            lock (_gate)
            {
                _device=null;
                Grant=Access.Deny;
                device.Release();
            }
        }
    }

    private async Task ReceiveAsync(CancellationToken ct)
    {
        while (true)
        {
            var (kind,payload)=await Wire.ReadAsync(ct,Kind.Input,Kind.Release,Kind.Ping).ConfigureAwait(false);
            if (kind==Kind.Ping) continue;
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                if (Grant!=Access.Control) continue;
                if (kind==Kind.Release) _device!.Release();
                else _device!.Apply(ControlInput.Unpack(payload));
            }
        }
    }

    private async Task SendFramesAsync(IDesktop device,CancellationToken ct)
    {
        long last=Stopwatch.GetTimestamp();
        bool first=true;
        CursorState previous=default;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            long begin=Stopwatch.GetTimestamp();
            bool revoke;
            lock (_gate) { revoke=_notifyView; _notifyView=false; }
            if (revoke) await Wire.WriteAsync(Kind.ViewOnly,[],ct).ConfigureAwait(false);
            byte[]? jpeg=device.Capture();
            if (jpeg!=null)
            {
                await Wire.WriteAsync(Kind.Jpeg,jpeg,ct).ConfigureAwait(false);
                first=false;
                last=Stopwatch.GetTimestamp();
            }
            else if (Stopwatch.GetElapsedTime(last).TotalSeconds>=2)
            {
                if (first) throw new TimeoutException("没有取得首帧，请检查显示器状态。");
                await Wire.WriteAsync(Kind.Ping,[],ct).ConfigureAwait(false);
                last=Stopwatch.GetTimestamp();
            }
            var cursor=device.Cursor;
            if (!first && cursor!=previous)
            {
                await Wire.WriteAsync(Kind.Cursor,cursor.Pack(),ct).ConfigureAwait(false);
                previous=cursor;
            }
            int delay=100-(int)Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            if (delay>0) await Task.Delay(delay,ct).ConfigureAwait(false);
        }
    }
}

public sealed partial class ViewerSession : LiveSession
{
    private readonly Channel<ControlInput?> _events = Channel.CreateBounded<ControlInput?>(
        new BoundedChannelOptions(128){SingleReader=true,FullMode=BoundedChannelFullMode.Wait});

    internal ViewerSession(IDisposable client,SslStream stream,Access permission) : base(client,stream)
        => Grant=permission;

    public bool Post(ControlInput input)
    {
        if (Grant!=Access.Control || !input.Valid) return false;
        if (_events.Writer.TryWrite(input)) return true;
        if (input.Action!=InputAction.Move) _events.Writer.TryComplete(new IOException("输入积压，已停止会话。"));
        return false;
    }

    public void Release()
    {
        if (Grant==Access.Control && !_events.Writer.TryWrite(null))
            _events.Writer.TryComplete(new IOException("输入积压，已停止会话。"));
    }

    public async Task RunAsync(Func<byte[],Task> draw, Action viewOnly, CancellationToken ct, Action<CursorState>? pointer=null)
    {
        async Task ReceiveAsync(CancellationToken token)
        {
            while (true)
            {
                var (type,payload)=await Wire.ReadAsync(token,Kind.Jpeg,Kind.ViewOnly,Kind.Ping,Kind.Cursor).ConfigureAwait(false);
                if (type==Kind.Jpeg) await draw(payload).ConfigureAwait(false);
                if (type==Kind.Cursor) pointer?.Invoke(CursorState.Unpack(payload));
                if (type==Kind.ViewOnly)
                {
                    Grant=Access.View;
                    viewOnly();
                }
            }
        }
        try
        {
            await SelectRouteAsync(false,ct).ConfigureAwait(false);
            await DuplexAsync(ReceiveAsync,SendAsync,ct).ConfigureAwait(false);
        }
        finally { Grant=Access.Deny; _events.Writer.TryComplete(); }
    }

    private async Task SendAsync(CancellationToken ct)
    {
        while (true)
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            ControlInput? input;
            try { input=await _events.Reader.ReadAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                await Wire.WriteAsync(Kind.Ping,[],ct).ConfigureAwait(false);
                continue;
            }
            if (Grant!=Access.Control) continue;
            if (input is ControlInput e) await Wire.WriteAsync(Kind.Input,e.Pack(),ct).ConfigureAwait(false);
            else await Wire.WriteAsync(Kind.Release,[],ct).ConfigureAwait(false);
        }
    }
}
