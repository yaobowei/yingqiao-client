using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace YingQiao.Session;

// libdatachannel 0.24.6 C ABI. Both peers negotiate reliable ordered SCTP stream 0.
internal sealed class RtcLink : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Config
    {
        public nint Servers;
        public int Count;
        public nint Proxy, Bind;
        public int Certificate, Policy;
        public byte Tcp, Mux, Manual, Media;
        public ushort Begin, End;
        public int Mtu, MaxMessage;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ChannelOptions
    {
        public byte Unordered, Unreliable;
        public uint Lifespan, Retries;
        public nint Protocol;
        public byte Negotiated, Manual;
        public ushort Id;
    }
    private const string Dll="datachannel";
    [DllImport(Dll)] private static extern int rtcCreatePeerConnection(ref Config config);
    [DllImport(Dll)] private static extern int rtcCreateDataChannelEx(int pc,string name,ref ChannelOptions init);
    [DllImport(Dll)] private static extern int rtcSetLocalDescription(int pc,string type);
    [DllImport(Dll)] private static extern int rtcSetRemoteDescription(int pc,[MarshalAs(UnmanagedType.LPUTF8Str)] string sdp,string type);
    [DllImport(Dll)] private static extern int rtcGetLocalDescription(int pc,[Out] byte[] data,int capacity);
    [DllImport(Dll)] private static extern byte rtcIsOpen(int dc);
    [DllImport(Dll)] private static extern byte rtcIsClosed(int dc);
    [DllImport(Dll)] private static extern int rtcGetBufferedAmount(int dc);
    [DllImport(Dll)] private static extern int rtcSendMessage(int dc,byte[] buffer,int length);
    [DllImport(Dll)] private static extern int rtcReceiveMessage(int dc,[Out] byte[] buffer,ref int length);
    [DllImport(Dll)] private static extern int rtcDeleteDataChannel(int dc);
    [DllImport(Dll)] private static extern int rtcDeletePeerConnection(int pc);

    private int _pc=-1, _dc=-1;
    private readonly object _gate=new();
    private const int Chunk=16384;
    private readonly byte[] _incoming=new byte[Chunk], _outgoing=new byte[Chunk];
    private int _offset, _count;

    private RtcLink() { }

    internal static RtcLink? Create(Uri gateway)
    {
        var link=new RtcLink();
        nint server=0, array=0;
        try
        {
            var config=new Config { Manual=1, MaxMessage=Chunk };
            if (!gateway.IsLoopback)
            {
                server=Marshal.StringToCoTaskMemUTF8("stun:"+gateway.IdnHost+":3478");
                array=Marshal.AllocHGlobal(nint.Size);
                Marshal.WriteIntPtr(array,server);
                config.Servers=array;
                config.Count=1;
            }
            link._pc=rtcCreatePeerConnection(ref config);
            var options=new ChannelOptions { Negotiated=1,Manual=1,Id=0 };
            if (link._pc>=0) link._dc=rtcCreateDataChannelEx(link._pc,"yingqiao",ref options);
            if (link._dc>=0) return link;
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        { /* Optional runtime unavailable. The TLS relay remains available. */ }
        finally
        {
            Marshal.FreeHGlobal(array);
            Marshal.FreeCoTaskMem(server);
        }
        link.Dispose();
        return null;
    }

    internal bool Apply(string sdp,string type) =>
        !sdp.Contains('\0') && rtcSetRemoteDescription(_pc,sdp,type)>=0;

    internal async Task<string> GatherAsync(string type,CancellationToken ct)
    {
        if (rtcSetLocalDescription(_pc,type)<0) return "";
        long start=Stopwatch.GetTimestamp();
        byte[] buffer=new byte[32768];
        string sdp="";
        do
        {
            await Task.Delay(35,ct).ConfigureAwait(false);
            int n=rtcGetLocalDescription(_pc,buffer,buffer.Length);
            if (n>0 && n<=buffer.Length)
            {
                sdp=Encoding.UTF8.GetString(buffer,0,n).TrimEnd('\0');
                if (sdp.Contains("a=end-of-candidates",StringComparison.Ordinal)) break;
            }
        } while (Stopwatch.GetElapsedTime(start).TotalSeconds<2);
        return sdp.Contains("a=candidate:",StringComparison.Ordinal) ? sdp : "";
    }

    internal async Task<bool> WaitOpenAsync(CancellationToken ct)
    {
        long start=Stopwatch.GetTimestamp();
        do
        {
            if (rtcIsOpen(_dc)!=0) return true;
            if (rtcIsClosed(_dc)!=0) return false;
            await Task.Delay(30,ct).ConfigureAwait(false);
        } while (Stopwatch.GetElapsedTime(start).TotalSeconds<4);
        return false;
    }

    public async ValueTask<int> ReadAsync(Memory<byte> data,CancellationToken ct)
    {
        while (_offset==_count)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                int n=Chunk;
                if (_dc<0) return 0;
                int result=rtcReceiveMessage(_dc,_incoming,ref n);
                if (result>=0 && n is >0 and <=Chunk) { _offset=0; _count=n; break; }
                if (result!=-3 || rtcIsClosed(_dc)!=0) throw new IOException("直连已断开，请重新发起协助。");
            }
            await Task.Delay(5,ct).ConfigureAwait(false);
        }
        int size=Math.Min(data.Length,_count-_offset);
        _incoming.AsMemory(_offset,size).CopyTo(data);
        _offset+=size;
        return size;
    }

    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data,CancellationToken ct)
    {
        while (!data.IsEmpty)
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (_dc<0 || rtcIsOpen(_dc)==0) throw new IOException("直连已关闭，请重新连接。");
                int buffered=rtcGetBufferedAmount(_dc);
                if (buffered<0) throw new IOException("无法获取直连状态。");
                if (buffered<512*1024)
                {
                    int n=Math.Min(Chunk,data.Length);
                    data[..n].CopyTo(_outgoing);
                    if (rtcSendMessage(_dc,_outgoing,n)<0) throw new IOException("直连发送失败。");
                    data=data[n..];
                    continue;
                }
            }
            await Task.Delay(5,ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_dc>=0) rtcDeleteDataChannel(_dc);
            if (_pc>=0) rtcDeletePeerConnection(_pc);
            _dc=_pc=-1;
        }
    }
}
