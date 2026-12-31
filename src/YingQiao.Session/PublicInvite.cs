using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace YingQiao.Session;

public sealed class PublicInvite
{
    public Uri Gateway { get; }
    public string DeviceId { get; }
    public string Password => Convert.ToBase64String(Secret).TrimEnd('=').Replace('+','-').Replace('/','_');
    internal byte[] Secret { get; }

    internal PublicInvite(Uri gateway,string id,byte[] secret) => (Gateway, DeviceId, Secret)=(gateway,id,secret);

    public static Uri Server(string value)
    {
        value=value.Trim();
        if (!value.Contains("://",StringComparison.Ordinal)) value="https://"+value;
        if (value.Length>180 || !Uri.TryCreate(value,UriKind.Absolute,out var uri) ||
            uri.UserInfo.Length!=0 || uri.AbsolutePath!="/" || uri.Query.Length!=0 || uri.Fragment.Length!=0 ||
            uri.Port<1 || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4) ||
            (uri.Scheme!="https" && !(uri.Scheme=="http" && uri.Host=="127.0.0.1")))
            throw new FormatException("请填写 HTTPS 网关域名。本机演示仅允许 http://127.0.0.1 加端口。");
        return uri;
    }

    public string Export() => $"YQ2|{Gateway.GetLeftPart(UriPartial.Authority)}|{DeviceId}|{Password}";

    public static PublicInvite Parse(string text,string? configuredServer=null)
    {
        var error=new FormatException("请粘贴完整 YQ2 邀请，或填写 9 位设备码、空格和临时口令。");
        if (text.Length>256) throw error;
        string[] fields=text.Trim().Split('|');
        if (fields.Length==1 && configuredServer!=null)
        {
            var manual=fields[0].Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            if (manual.Length==2) fields=["YQ2",configuredServer,manual[0],manual[1]];
        }
        if (fields.Length!=4 || fields[0]!="YQ2" || fields[2].Length!=9 || !fields[2].All(char.IsAsciiDigit) ||
            fields[3].Length!=22 || !fields[3].All(c=>char.IsAsciiLetterOrDigit(c)||c is '-' or '_')) throw error;
        var key=Convert.FromBase64String(fields[3].Replace('-','+').Replace('_','/')+"==");
        var invite=new PublicInvite(Server(fields[1]),fields[2],key);
        if (invite.Password!=fields[3]) throw error;
        return invite;
    }

    // The gateway sees only a verifier and a keyed commitment to the temporary TLS certificate.
    internal static byte[] Pin(byte[] secret,X509Certificate cert) =>
        HMACSHA256.HashData(secret,cert.GetCertHash(HashAlgorithmName.SHA256));
    internal static byte[] Machine(byte[] secret) =>
        HMACSHA256.HashData(secret,Encoding.UTF8.GetBytes("YQ2-local:"+Environment.MachineName));

    internal static async Task<ClientWebSocket> OpenAsync(Uri server,string? key,CancellationToken ct,bool guest=false,Guid? activity=null)
    {
        bool local=server.Scheme=="http";
        var address=new UriBuilder(server){Scheme=local?"ws":"wss",Port=server.Port,
            Path=guest ? "/v2/assist" : "/v2/share"}.Uri;
        var ws=new ClientWebSocket();
        ws.Options.KeepAliveInterval=TimeSpan.FromSeconds(15);
        ws.Options.CollectHttpResponseDetails=true;
        if (key!=null) ws.Options.SetRequestHeader("Authorization","Bearer "+key);
        if (activity.HasValue) ws.Options.SetRequestHeader("X-YQ-Activity",activity.Value.ToString("N"));
        try
        {
            await ws.ConnectAsync(address,Connector,ct).ConfigureAwait(false);
            return ws;
        }
        catch (WebSocketException ex)
        {
            var status=ws.HttpStatusCode;
            ws.Dispose();
            throw new IOException(status switch {
                HttpStatusCode.Unauthorized=>"登录已失效，请重新登录。",
                HttpStatusCode.TooManyRequests=>"网关请求过于频繁，请稍后重试。",
                _=>"无法连接网关，请检查域名、证书与服务状态。"
            },ex);
        }
        catch { ws.Dispose(); throw; }
    }

    internal static readonly SocketsHttpHandler Handler=new(){
        AllowAutoRedirect=false, UseCookies=false, ConnectTimeout=TimeSpan.FromSeconds(10)
    };
    private static readonly HttpMessageInvoker Connector=new(Handler);

    internal static async Task<byte[]> MessageAsync(WebSocket ws,int length,CancellationToken ct)
    {
        byte[] buffer=new byte[length];
        int n=0;
        while (n<length)
        {
            var result=await ws.ReceiveAsync(buffer.AsMemory(n),ct).ConfigureAwait(false);
            if (result.MessageType!=WebSocketMessageType.Binary || result.Count==0) break;
            n+=result.Count;
            if (result.EndOfMessage)
            {
                if (n==1 && buffer[0]==0) throw new UnauthorizedAccessException(length==9
                    ? "网关会话已满，请稍后重试。" : "邀请无效、已被使用或已过期。");
                if (n==length) return buffer;
                break;
            }
        }
        throw new InvalidDataException("网关回复不完整。");
    }
}
