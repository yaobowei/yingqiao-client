using System.IO;
using System.Runtime.InteropServices;
using YingQiao.Session;

namespace YingQiao.Desktop;

// Executed only by an explicitly authorized host, always at the current user's integrity level.
internal sealed class RemoteInput
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Mouse
    {
        public int X, Y, Data;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Keyboard
    {
        public ushort Key, Scan;
        public uint Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    internal struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public Mouse Mouse;
        [FieldOffset(8)] public Keyboard Key;
    }

    [DllImport("user32.dll",SetLastError=true)]
    private static extern uint SendInput(uint count,ref Input input,int size);
    private static bool Send(Input input) => SendInput(1,ref input,Marshal.SizeOf<Input>())==1;

    private readonly Func<Input,bool> _send;
    private readonly HashSet<short> _keys=[];
    private bool _left, _right;
    public RemoteInput(Func<Input,bool>? send=null) => _send=send ?? Send;

    private static Input Key(short key,bool up)
    {
        bool extended=key is >=33 and <=40 or 45 or 46 or 111 or 163;
        return new Input { Type=1, Key=new Keyboard { Key=(ushort)key, Flags=(up?2u:0)|(extended?1u:0) } };
    }

    public void Apply(ControlInput e)
    {
        if (!e.Valid) throw new InvalidDataException("不支持此输入。");
        bool sent;
        if (e.Action is InputAction.KeyDown or InputAction.KeyUp)
        {
            bool up=e.Action==InputAction.KeyUp;
            if (up && !_keys.Contains(e.Value)) return;
            sent=_send(Key(e.Value,up));
            if (sent && up) _keys.Remove(e.Value);
            if (sent && !up) _keys.Add(e.Value);
        }
        else
        {
            if ((e.Action==InputAction.LeftUp && !_left) || (e.Action==InputAction.RightUp && !_right)) return;
            uint flags=e.Action switch
            {
                InputAction.LeftDown=>2u, InputAction.LeftUp=>4u,
                InputAction.RightDown=>8u, InputAction.RightUp=>16u,
                InputAction.Wheel=>0x800u, _=>0u
            };
            sent=_send(new Input { Mouse=new Mouse{ X=e.X, Y=e.Y, Data=e.Value, Flags=0x8001u|flags } });
            if (sent)
            {
                if (e.Action==InputAction.LeftDown) _left=true;
                if (e.Action==InputAction.RightDown) _right=true;
                if (e.Action==InputAction.LeftUp) _left=false;
                if (e.Action==InputAction.RightUp) _right=false;
            }
        }
        if (!sent) throw new IOException("Windows 未接受输入，已停止协助。请检查目标窗口的权限。");
    }

    public void Release()
    {
        foreach (short key in _keys) _send(Key(key,true));
        if (_left) _send(new Input { Mouse=new Mouse{ Flags=4 } });
        if (_right) _send(new Input { Mouse=new Mouse{ Flags=16 } });
        _keys.Clear();
        _left=_right=false;
    }
}

internal static class Viewport
{
    internal static bool Map(double x,double y,double width,double height,int pixelsX,int pixelsY,
        bool clamp,out ushort nx,out ushort ny)
    {
        nx=ny=0;
        if (width<=0 || height<=0 || pixelsX<=0 || pixelsY<=0) return false;
        double scale=Math.Min(width/pixelsX,height/pixelsY);
        double w=pixelsX*scale, h=pixelsY*scale;
        x-=(width-w)/2;
        y-=(height-h)/2;
        if (!clamp && (x<0 || x>w || y<0 || y>h)) return false;
        nx=(ushort)Math.Round(Math.Clamp(x/w,0,1)*65535);
        ny=(ushort)Math.Round(Math.Clamp(y/h,0,1)*65535);
        return true;
    }
}
