using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace YingQiao.Session;

public sealed class GatewayLogin
{
    private static readonly HttpClient Client=new(new SocketsHttpHandler{
        AllowAutoRedirect=false,UseCookies=false,ConnectTimeout=TimeSpan.FromSeconds(7)
    }){Timeout=TimeSpan.FromSeconds(12),MaxResponseContentBufferSize=8192};
    public Uri Server {get;}
    public string Name {get;}
    public string Token {get;}
    public DateTimeOffset Expires {get;}
    private GatewayLogin(Uri server,string name,string token,DateTimeOffset expires)=>
        (Server,Name,Token,Expires)=(server,name,token,expires);

    public static async Task<GatewayLogin> LoginAsync(string server,string name,string password,CancellationToken ct)
    {
        var url=PublicInvite.Server(server);
        using var r=await Client.PostAsJsonAsync(new Uri(url,"api/login"),new {name,password},ct);
        if (!r.IsSuccessStatusCode) throw new UnauthorizedAccessException(r.StatusCode switch{
            HttpStatusCode.Unauthorized=>"账号或密码错误，或账号已停用。",
            HttpStatusCode.TooManyRequests=>"登录次数过多，请稍后再试。",
            _=>"登录服务暂不可用，请检查网关地址。"
        });
        using var json=JsonDocument.Parse(await r.Content.ReadAsByteArrayAsync(ct));
        var root=json.RootElement;
        string token=root.GetProperty("token").GetString()??"";
        if (token.Length!=64 || !token.All(char.IsAsciiHexDigit)) throw new InvalidDataException();
        return new GatewayLogin(url,root.GetProperty("name").GetString()!,token,root.GetProperty("expires").GetDateTimeOffset());
    }

    private async Task Send(string path,object? body,CancellationToken ct)
    {
        using var req=new HttpRequestMessage(body==null?HttpMethod.Get:HttpMethod.Post,new Uri(Server,"api/"+path));
        req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",Token);
        if (body!=null) req.Content=JsonContent.Create(body);
        using var r=await Client.SendAsync(req,ct);
        if(r.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new UnauthorizedAccessException("登录已失效，请重新登录。");
        r.EnsureSuccessStatusCode();
    }
    public Task Check(CancellationToken ct)=>Send("me",null,ct);
    public Task Logout(CancellationToken ct)=>Send("logout",new {},ct);
    public Task Report(Guid id,Access grant,CancellationToken ct)=>Send("decision",
        new {id,decision=grant==Access.View?"view":grant==Access.Control?"control":"denied"},ct);
}
