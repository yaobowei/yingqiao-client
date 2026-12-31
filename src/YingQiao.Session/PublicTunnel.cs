using System.Buffers.Binary;
using System.Net.Security;
using System.Net.WebSockets;
using System.Text;

namespace YingQiao.Session;

// The same end-to-end TLS stream is used before and after the transport switch.
// Only the two authenticated endpoints exchange SDP, after local consent.
internal sealed class PublicTunnel(ClientWebSocket socket,Uri gateway,bool allowDirect) : Stream
{
    private RtcLink? _peer;
    private int _disposed;
    public string Route { get; private set; }="协商中";

    public async Task SelectAsync(SslStream secure,bool host,CancellationToken ct)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        var token=limit.Token;
        Route="加密中继";
        RtcLink? candidate=null;
        try
        {
            if (host)
            {
                bool requested=await ReadFlag(secure,token).ConfigureAwait(false);
                if (allowDirect && requested) candidate=RtcLink.Create(gateway);
                string offer=candidate==null ? "" : await candidate.GatherAsync("offer",token).ConfigureAwait(false);
                await SendSdp(secure,offer,token).ConfigureAwait(false);
                if (candidate==null || offer.Length==0) return;
                string answer=await GetSdp(secure,token).ConfigureAwait(false);
                if (answer.Length==0) return;
                if (!candidate.Apply(answer,"answer")) { candidate.Dispose(); candidate=null; }
            }
            else
            {
                await SendFlag(secure,allowDirect,token).ConfigureAwait(false);
                string offer=await GetSdp(secure,token).ConfigureAwait(false);
                if (offer.Length==0) return;
                if (allowDirect) candidate=RtcLink.Create(gateway);
                string answer=candidate!=null && candidate.Apply(offer,"offer")
                    ? await candidate.GatherAsync("answer",token).ConfigureAwait(false) : "";
                await SendSdp(secure,answer,token).ConfigureAwait(false);
                if (candidate==null || answer.Length==0) return;
            }

            bool ready=candidate!=null && await candidate.WaitOpenAsync(token).ConfigureAwait(false);
            await SendFlag(secure,ready,token).ConfigureAwait(false);
            bool remoteReady=await ReadFlag(secure,token).ConfigureAwait(false);
            if (!ready || !remoteReady || candidate==null) return;
            // Both parties have consumed the final record on the old transport.
            _peer=candidate;
            candidate=null;
            await SendFlag(secure,true,token).ConfigureAwait(false);
            if (!await ReadFlag(secure,token).ConfigureAwait(false)) throw new InvalidDataException("直连确认失败。");
            Route="P2P 直连";
            socket.Dispose();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new TimeoutException("协商超时，请选择仅使用中继后重试。"); }
        finally { candidate?.Dispose(); }
    }

    private static ValueTask SendFlag(Stream stream,bool value,CancellationToken ct) =>
        stream.WriteAsync(new byte[]{(byte)(value?1:0)},ct);
    private static async Task<bool> ReadFlag(Stream stream,CancellationToken ct)
    {
        byte[] b=new byte[1];
        await stream.ReadExactlyAsync(b,ct).ConfigureAwait(false);
        if (b[0]>1) throw new InvalidDataException("无效的路径确认。");
        return b[0]==1;
    }

    private static async Task SendSdp(Stream stream,string value,CancellationToken ct)
    {
        byte[] b=Encoding.UTF8.GetBytes(value);
        byte[] header=new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header,b.Length);
        await stream.WriteAsync(header,ct).ConfigureAwait(false);
        if (b.Length>0) await stream.WriteAsync(b,ct).ConfigureAwait(false);
    }
    private static async Task<string> GetSdp(Stream stream,CancellationToken ct)
    {
        byte[] header=new byte[4];
        await stream.ReadExactlyAsync(header,ct).ConfigureAwait(false);
        int n=BinaryPrimitives.ReadInt32BigEndian(header);
        if (n is <0 or >32768) throw new InvalidDataException("协商数据长度超限。");
        if (n==0) return "";
        byte[] data=new byte[n];
        await stream.ReadExactlyAsync(data,ct).ConfigureAwait(false);
        return Encoding.UTF8.GetString(data);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
    {
        if (buffer.IsEmpty) return 0;
        if (_peer!=null) return await _peer.ReadAsync(buffer,ct).ConfigureAwait(false);
        var r=await socket.ReceiveAsync(buffer,ct).ConfigureAwait(false);
        if (r.MessageType==WebSocketMessageType.Close) return 0;
        if (r.MessageType!=WebSocketMessageType.Binary || r.Count==0) throw new InvalidDataException("中继数据无效。");
        return r.Count;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)
    {
        if (buffer.IsEmpty) return ValueTask.CompletedTask;
        if (_peer!=null) return _peer.WriteAsync(buffer,ct);
        return socket.SendAsync(buffer,WebSocketMessageType.Binary,true,ct);
    }
    public override Task<int> ReadAsync(byte[] b,int offset,int size,CancellationToken ct) =>
        ReadAsync(b.AsMemory(offset,size),ct).AsTask();
    public override Task WriteAsync(byte[] b,int offset,int size,CancellationToken ct) =>
        WriteAsync(b.AsMemory(offset,size),ct).AsTask();
    public override int Read(byte[] b,int offset,int count) => ReadAsync(b,offset,count).GetAwaiter().GetResult();
    public override void Write(byte[] b,int offset,int count) => WriteAsync(b,offset,count).GetAwaiter().GetResult();
    public override bool CanRead=>true;
    public override bool CanSeek=>false;
    public override bool CanWrite=>true;
    public override long Length=>throw new NotSupportedException();
    public override long Position {get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
    public override void SetLength(long value)=>throw new NotSupportedException();
    public override void Flush() { }
    protected override void Dispose(bool disposing)
    {
        if (disposing && Interlocked.Exchange(ref _disposed,1)==0)
        {
            socket.Dispose();
            _peer?.Dispose();
        }
        base.Dispose(disposing);
    }
}
