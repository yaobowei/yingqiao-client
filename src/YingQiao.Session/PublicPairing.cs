using System.Buffers.Binary;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace YingQiao.Session;

public sealed class PublicOffer : IDisposable
{
    private readonly X509Certificate2 _cert;
    private ClientWebSocket? _ws;
    private readonly bool _direct;
    private readonly CancellationTokenSource _expiry=new(TimeSpan.FromMinutes(5));
    public PublicInvite Invite { get; }
    public Guid ActivityId {get; private init;}

    private PublicOffer(PublicInvite invite,ClientWebSocket ws,X509Certificate2 cert,bool direct)
        => (Invite,_ws,_cert,_direct)=(invite,ws,cert,direct);

    public static async Task<PublicOffer> CreateAsync(string server,string key,bool direct,CancellationToken ct)
    {
        var uri=PublicInvite.Server(server);
        key=key.Trim();
        if (key.Length!=64 || !key.All(char.IsAsciiHexDigit)) throw new FormatException("请先登录。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        var cert=Offer.NewCertificate();
        ClientWebSocket? ws=null;
        try
        {
            Guid audit=Guid.NewGuid();
            ws=await PublicInvite.OpenAsync(uri,key,limit.Token,activity:audit).ConfigureAwait(false);
            byte[] secret=RandomNumberGenerator.GetBytes(16);
            byte[] hello=[..SHA256.HashData(secret),..PublicInvite.Pin(secret,cert)];
            await ws.SendAsync(hello,WebSocketMessageType.Binary,true,limit.Token).ConfigureAwait(false);
            var id=Encoding.ASCII.GetString(await PublicInvite.MessageAsync(ws,9,limit.Token).ConfigureAwait(false));
            if (!id.All(char.IsAsciiDigit)) throw new InvalidDataException("网关未返回有效设备码。");
            return new PublicOffer(new PublicInvite(uri,id,secret),ws,cert,direct){ ActivityId=audit };
        }
        catch { ws?.Dispose(); cert.Dispose(); throw; }
    }

    public async Task<HostSession> AcceptAsync(CancellationToken ct)
    {
        var ws=Interlocked.Exchange(ref _ws,null) ?? throw new InvalidOperationException("邀请已使用。");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct,_expiry.Token);
        var tunnel=new PublicTunnel(ws,Invite.Gateway,_direct);
        var ssl=new SslStream(tunnel,false);
        try
        {
            var result=await PublicInvite.MessageAsync(ws,1,limit.Token).ConfigureAwait(false);
            if (result[0]!=1) throw new InvalidDataException("网关配对失败。");
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate=_cert,EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                AllowRenegotiation=false,AllowTlsResume=false
            },limit.Token).ConfigureAwait(false);
            var (_,data)=await new Wire(ssl).ReadAsync(limit.Token,Kind.Join).ConfigureAwait(false);
            uint code=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(17));
            if (!CryptographicOperations.FixedTimeEquals(data.AsSpan(0,16),Invite.Secret) || data[16]>1 || code>999999)
                throw new AuthenticationException("邀请验证失败。");
            var machine=new byte[32];
            await ssl.ReadExactlyAsync(machine,limit.Token).ConfigureAwait(false);
            bool local=CryptographicOperations.FixedTimeEquals(machine,PublicInvite.Machine(Invite.Secret));
            return new HostSession(tunnel,ssl,"设备码 "+Invite.DeviceId,code.ToString("D6"),data[16]==1 && !local);
        }
        catch (Exception ex)
        {
            tunnel.Dispose();
            ssl.Dispose();
            if (!ct.IsCancellationRequested && (_expiry.IsCancellationRequested || ex is OperationCanceledException))
                throw new TimeoutException("公网邀请已过期或连接超时，请重新创建。");
            throw;
        }
    }

    public void Dispose()
    {
        _expiry.Cancel();
        _expiry.Dispose();
        _ws?.Dispose();
        _cert.Dispose();
    }
}

public sealed partial class ViewerSession
{
    public static async Task<ViewerSession> ConnectPublicAsync(PublicInvite invite,bool requestControl,bool direct,
        Action<string> waiting,CancellationToken ct,GatewayLogin? login=null)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(18));
        if (login!=null && login.Server!=invite.Gateway) throw new FormatException("邀请和登录网关不一致。");
        var ws=await PublicInvite.OpenAsync(invite.Gateway,login?.Token,deadline.Token,guest:true).ConfigureAwait(false);
        var tunnel=new PublicTunnel(ws,invite.Gateway,direct);
        SslStream? ssl=null;
        try
        {
            byte[] join=[..Encoding.ASCII.GetBytes(invite.DeviceId),..SHA256.HashData(invite.Secret)];
            await ws.SendAsync(join,WebSocketMessageType.Binary,true,deadline.Token).ConfigureAwait(false);
            byte[] pin=await PublicInvite.MessageAsync(ws,32,deadline.Token).ConfigureAwait(false);
            ssl=new SslStream(tunnel,false,(_,cert,_,_)=>cert!=null &&
                CryptographicOperations.FixedTimeEquals(pin,PublicInvite.Pin(invite.Secret,cert)));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost="YingQiao",EnabledSslProtocols=SslProtocols.Tls12|SslProtocols.Tls13,
                AllowRenegotiation=false,AllowTlsResume=false
            },deadline.Token).ConfigureAwait(false);
            int code=RandomNumberGenerator.GetInt32(1_000_000);
            byte[] payload=new byte[21];
            invite.Secret.CopyTo(payload,0);
            payload[16]=(byte)(requestControl?1:0);
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(17),code);
            var wire=new Wire(ssl);
            await wire.WriteAsync(Kind.Join,payload,deadline.Token).ConfigureAwait(false);
            await ssl.WriteAsync(PublicInvite.Machine(invite.Secret),deadline.Token).ConfigureAwait(false);
            waiting(code.ToString("D6"));
            var (_,message)=await wire.ReadAsync(ct,Kind.Decision,seconds:65).ConfigureAwait(false);
            var grant=(Access)message[0];
            if (grant==Access.Deny) throw new UnauthorizedAccessException("对方拒绝了请求，或确认超时。");
            if (grant!=Access.View && !(requestControl && grant==Access.Control))
                throw new InvalidDataException("收到无效授权。");
            return new ViewerSession(tunnel,ssl,grant);
        }
        catch
        {
            tunnel.Dispose();
            ssl?.Dispose();
            throw;
        }
    }
}
