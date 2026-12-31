using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace YingQiao.Session;

public sealed class Offer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly X509Certificate2 _cert;
    private readonly CancellationTokenSource _expiry = new(TimeSpan.FromMinutes(5));
    private int _claimed;
    public Invitation Invite { get; }

    internal static X509Certificate2 NewCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=YingQiao", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        using var signed = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow.AddMinutes(10));
        // SChannel uses the temporary Windows key container for the lifetime of this certificate.
        var pfx = signed.Export(X509ContentType.Pfx);
        try { return X509CertificateLoader.LoadPkcs12(pfx, null); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    public Offer(IPAddress address)
    {
        if (!Invitation.IsLan(address)) throw new ArgumentException("只能选择私网 IPv4 或本机地址。");
        _cert=NewCertificate();
        _listener = new TcpListener(address, 0) { ExclusiveAddressUse = true };
        try
        {
            _listener.Start(1);
            Invite = new Invitation((IPEndPoint)_listener.LocalEndpoint,
                _cert.GetCertHash(HashAlgorithmName.SHA256), RandomNumberGenerator.GetBytes(16));
        }
        catch { _listener.Stop(); _cert.Dispose(); throw; }
    }

    public async Task<HostSession> AcceptAsync(CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _claimed,1)!=0) throw new InvalidOperationException("邀请已使用。");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct,_expiry.Token);
        TcpClient? client=null;
        SslStream? ssl=null;
        try
        {
            client = await _listener.AcceptTcpClientAsync(limit.Token).ConfigureAwait(false);
            _listener.Stop();
            var ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            if (!Invitation.IsLan(ip)) throw new AuthenticationException("来源地址不在允许范围内。");
            client.NoDelay=true;
            limit.CancelAfter(TimeSpan.FromSeconds(10));
            ssl=new SslStream(client.GetStream(),false);
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
                ServerCertificate=_cert, EnabledSslProtocols=SslProtocols.Tls12 | SslProtocols.Tls13,
                AllowRenegotiation=false, AllowTlsResume=false
            },limit.Token).ConfigureAwait(false);
            var (_,data) = await new Wire(ssl).ReadAsync(limit.Token,Kind.Join).ConfigureAwait(false);
            uint code=BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(17));
            if (!CryptographicOperations.FixedTimeEquals(data.AsSpan(0,16), Invite.Secret) ||
                data[16]>1 || code>999999)
                throw new AuthenticationException("邀请验证失败，请重新创建邀请。");
            bool local = Invitation.LocalAddresses().Contains(ip);
            return new HostSession(client,ssl,ip,code.ToString("D6"),data[16]==1 && !local);
        }
        catch (Exception ex)
        {
            client?.Dispose();
            ssl?.Dispose();
            if (ex is OperationCanceledException && !ct.IsCancellationRequested)
                throw new TimeoutException("邀请已过期或连接超时，请重新创建。");
            throw;
        }
        finally { _listener.Stop(); }
    }

    public void Dispose()
    {
        _listener.Stop();
        _cert.Dispose();
        _expiry.Dispose();
    }
}

public sealed partial class ViewerSession
{
    public static async Task<ViewerSession> ConnectAsync(Invitation invite, bool requestControl,
        Action<string> waiting, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay=true };
        SslStream? ssl=null;
        try
        {
            await client.ConnectAsync(invite.Address,limit.Token).ConfigureAwait(false);
            ssl = new SslStream(client.GetStream(),false,(_,cert,_,_) =>
                invite.VerifyPin(cert?.GetCertHash(HashAlgorithmName.SHA256)));
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
                TargetHost="YingQiao", EnabledSslProtocols=SslProtocols.Tls12 | SslProtocols.Tls13,
                AllowRenegotiation=false, AllowTlsResume=false
            },limit.Token).ConfigureAwait(false);
            var wire=new Wire(ssl);
            var join=new byte[21];
            invite.Secret.CopyTo(join,0);
            join[16]=(byte)(requestControl ? 1 : 0);
            int code=RandomNumberGenerator.GetInt32(1_000_000);
            BinaryPrimitives.WriteInt32BigEndian(join.AsSpan(17),code);
            await wire.WriteAsync(Kind.Join,join,limit.Token).ConfigureAwait(false);
            waiting(code.ToString("D6"));
            var (_,data) = await wire.ReadAsync(ct,Kind.Decision,seconds:65).ConfigureAwait(false);
            var access = (Access)data[0];
            if (access==Access.Deny) throw new UnauthorizedAccessException("对方已拒绝本次请求。");
            if (access!=Access.View && !(requestControl && access==Access.Control))
                throw new InvalidDataException("收到无效授权。");
            return new ViewerSession(client,ssl,access);
        }
        catch (Exception ex)
        {
            client.Dispose();
            ssl?.Dispose();
            if (ex is OperationCanceledException && !ct.IsCancellationRequested)
                throw new TimeoutException("无法连接，请检查地址、网络和邀请有效期。");
            throw;
        }
    }
}
