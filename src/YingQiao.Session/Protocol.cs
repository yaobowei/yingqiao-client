using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("YingQiao.Tests")]

namespace YingQiao.Session;

public enum Access : byte { Deny, View, Control }
public enum InputAction : byte { Move=1, LeftDown, LeftUp, RightDown, RightUp, Wheel, KeyDown, KeyUp }
internal enum Kind : byte { Join=1, Decision, Jpeg, Input, Ping, ViewOnly, Release, Cursor }

public readonly record struct CursorState(bool Visible,ushort X,ushort Y)
{
    internal byte[] Pack() => [(byte)(Visible?1:0),(byte)(X>>8),(byte)X,(byte)(Y>>8),(byte)Y];

    internal static CursorState Unpack(ReadOnlySpan<byte> b)
    {
        if (b.Length!=5 || b[0]>1) throw new InvalidDataException("光标数据无效。");
        return new CursorState(b[0]==1,BinaryPrimitives.ReadUInt16BigEndian(b[1..]),BinaryPrimitives.ReadUInt16BigEndian(b[3..]));
    }
}

public readonly record struct ControlInput(InputAction Action, ushort X=0, ushort Y=0, short Value=0)
{
    public bool Valid => Core.rc_valid_input(Action, X, Y, Value) == 1;

    internal byte[] Pack()
    {
        if (!Valid) throw new InvalidDataException("键鼠事件无效。");
        var data = new byte[7];
        data[0] = (byte)Action;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(1), X);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(3), Y);
        BinaryPrimitives.WriteInt16BigEndian(data.AsSpan(5), Value);
        return data;
    }

    internal static ControlInput Unpack(ReadOnlySpan<byte> data)
    {
        if (data.Length != 7) throw new InvalidDataException("输入长度错误。");
        var e = new ControlInput((InputAction)data[0],
            BinaryPrimitives.ReadUInt16BigEndian(data[1..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[3..]),
            BinaryPrimitives.ReadInt16BigEndian(data[5..]));
        return e.Valid ? e : throw new InvalidDataException("输入超出允许范围。");
    }
}

internal static class Core
{
    [DllImport("RemoteCore", CallingConvention=CallingConvention.Cdecl)]
    internal static extern uint rc_version();
    [DllImport("RemoteCore", CallingConvention=CallingConvention.Cdecl)]
    internal static extern int rc_valid_input(InputAction action, ushort x, ushort y, short value);
    [DllImport("RemoteCore", CallingConvention=CallingConvention.Cdecl)]
    private static extern int rc_write_header([Out] byte[] dst, uint size, Kind kind, uint length);
    [DllImport("RemoteCore", CallingConvention=CallingConvention.Cdecl)]
    private static extern int rc_read_header(byte[] src, uint size, out Kind kind, out uint length);

    internal static byte[] Header(Kind kind, int size)
    {
        var header = new byte[8];
        if (rc_write_header(header, (uint)header.Length, kind, (uint)size) != 1)
            throw new InvalidDataException("消息类型或长度不符合协议。");
        return header;
    }

    internal static (Kind Type, int Length) Parse(byte[] header)
    {
        if (rc_read_header(header, (uint)header.Length, out var type, out uint length) != 1)
            throw new InvalidDataException("协议版本、类型或消息长度错误。");
        return (type, (int)length);
    }
}

internal sealed class Wire(Stream stream)
{
    public async Task WriteAsync(Kind kind, byte[] payload, CancellationToken ct)
    {
        var header = Core.Header(kind, payload.Length);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await stream.WriteAsync(header, limit.Token).ConfigureAwait(false);
            if (payload.Length > 0) await stream.WriteAsync(payload, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("发送超时，已结束连接。");
        }
    }

    public async Task<(Kind Type,byte[] Data)> ReadAsync(CancellationToken ct,
        Kind allowed, Kind? also=null, Kind? extra=null, Kind? fourth=null, int seconds=10)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            var header = new byte[8];
            await stream.ReadExactlyAsync(header, limit.Token).ConfigureAwait(false);
            var (kind,n) = Core.Parse(header);
            if (kind != allowed && kind != also && kind != extra && kind != fourth)
                throw new InvalidDataException("当前会话不接受该消息。");
            var payload = new byte[n];
            if (n > 0) await stream.ReadExactlyAsync(payload, limit.Token).ConfigureAwait(false);
            return (kind, payload);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("未收到对方响应，连接已结束。");
        }
    }
}
