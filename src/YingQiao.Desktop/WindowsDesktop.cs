using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;
using YingQiao.Session;

[assembly: InternalsVisibleTo("YingQiao.Tests")]

namespace YingQiao.Desktop;

internal sealed class CaptureHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    private CaptureHandle() : base(true) { }
    [DllImport("WindowsCapture",CallingConvention=CallingConvention.Cdecl)]
    internal static extern int yq_open(out CaptureHandle handle,out int width,out int height);
    [DllImport("WindowsCapture",CallingConvention=CallingConvention.Cdecl)]
    internal static extern int yq_next(CaptureHandle handle,[Out] byte[] pixels,int bytes);
    [DllImport("WindowsCapture",CallingConvention=CallingConvention.Cdecl)]
    internal static extern void yq_cursor(CaptureHandle handle,out int x,out int y);
    [DllImport("WindowsCapture",CallingConvention=CallingConvention.Cdecl)]
    private static extern void yq_close(nint handle);
    protected override bool ReleaseHandle() { yq_close(handle); return true; }
}

internal sealed class WindowsDesktop : IDesktop
{
    private readonly CaptureHandle _capture;
    private readonly byte[] _image;
    private readonly int _width, _height;
    private readonly RemoteInput _input=new();
    public WindowsDesktop()
    {
        int hr=CaptureHandle.yq_open(out _capture,out _width,out _height);
        if (hr!=0) throw new IOException($"无法采集主屏幕，请检查显示器方向和桌面权限（0x{hr:X8}）。");
        _image=GC.AllocateUninitializedArray<byte>(checked(_width*_height*4));
    }

    public byte[]? Capture()
    {
        int hr=CaptureHandle.yq_next(_capture,_image,_image.Length);
        if (hr==1) return null;
        if (hr!=0) throw new IOException($"桌面已切换或画面采集中断（0x{hr:X8}）。请重新授权。");
        return Jpeg.Encode(_image,_width,_height);
    }

    public CursorState Cursor
    {
        get
        {
            CaptureHandle.yq_cursor(_capture,out var x,out var y);
            if (x<0 || y<0 || x>=_width || y>=_height) return default;
            return new CursorState(true,(ushort)(x*65535/_width),(ushort)(y*65535/_height));
        }
    }

    public void Apply(ControlInput input) => _input.Apply(input);
    public void Release() => _input.Release();
    public void Dispose()
    {
        _capture.Dispose();
        Array.Clear(_image);
    }
}

internal static class Jpeg
{
    public const int Limit=1920;
    public static byte[] Encode(byte[] bgrx,int width,int height)
    {
        BitmapSource bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,bgrx,width*4);
        double scale=(double)Limit/Math.Max(width,height);
        if (scale<1) bitmap=new TransformedBitmap(bitmap,new ScaleTransform(scale,scale));
        var encoder=new JpegBitmapEncoder{ QualityLevel=82 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer=new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    public static BitmapSource Decode(byte[] jpeg)
    {
        // Check the baseline JPEG dimensions before giving untrusted data to WIC.
        var (w,h)=Dimensions(jpeg);
        using var buffer=new MemoryStream(jpeg,writable:false);
        var decoder=new JpegBitmapDecoder(buffer,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
        var frame=decoder.Frames[0];
        if (frame.PixelWidth!=w || frame.PixelHeight!=h) throw new InvalidDataException("解码尺寸不一致。");
        frame.Freeze();
        return frame;
    }

    private static (int,int) Dimensions(ReadOnlySpan<byte> b)
    {
        if (b.Length<4 || b[0]!=255 || b[1]!=216 || b[^2]!=255 || b[^1]!=217)
            throw new InvalidDataException("画面格式错误。");
        for (int i=2;i+4<b.Length;)
        {
            if (b[i++]!=255) break;
            int marker=b[i++];
            int n=(b[i]<<8)|b[i+1];
            if (n<2 || i+n>b.Length) break;
            if (marker==0xc0 && n>=8)
            {
                int h=(b[i+3]<<8)|b[i+4], w=(b[i+5]<<8)|b[i+6];
                if (w>0 && w<=Limit && h>0 && h<=Limit) return (w,h);
                break;
            }
            if (marker is not (>=0xe0 and <=0xef or 0xdb or 0xc4 or 0xdd or 0xfe)) break;
            i+=n;
        }
        throw new InvalidDataException("画面尺寸或编码方式不支持。");
    }
}
