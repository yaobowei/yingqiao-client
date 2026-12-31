using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using YingQiao.Session;
using Action = YingQiao.Session.InputAction;

namespace YingQiao.Desktop;

public partial class MainWindow
{
    private long _previousMove;
    private CursorState _cursor;

    private void DrawPointer()
    {
        RemotePointer.Visibility=Visibility.Collapsed;
        if (!_cursor.Visible || Screen.Source is not BitmapSource image ||
            (_viewer?.Permission==Access.Control && CanvasArea.IsKeyboardFocused)) return;
        double scale=Math.Min(CanvasArea.ActualWidth/image.PixelWidth,CanvasArea.ActualHeight/image.PixelHeight);
        double width=image.PixelWidth*scale, height=image.PixelHeight*scale;
        Canvas.SetLeft(RemotePointer,(CanvasArea.ActualWidth-width)/2+_cursor.X*width/65535);
        Canvas.SetTop(RemotePointer,(CanvasArea.ActualHeight-height)/2+_cursor.Y*height/65535);
        RemotePointer.Visibility=Visibility.Visible;
    }

    private bool Pointer(MouseEventArgs e,Action action,short delta=0)
    {
        if (_viewer?.Permission!=Access.Control || Screen.Source is not BitmapSource image) return false;
        Point p=e.GetPosition(CanvasArea);
        if (!Viewport.Map(p.X,p.Y,CanvasArea.ActualWidth,CanvasArea.ActualHeight,image.PixelWidth,image.PixelHeight,
                CanvasArea.IsMouseCaptured,out ushort x,out ushort y)) return false;
        return _viewer.Post(new ControlInput(action,x,y,delta));
    }

    private void PointerDown(object sender,MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (!Pointer(e,e.ChangedButton==MouseButton.Left?Action.LeftDown:Action.RightDown)) return;
        CanvasArea.Focus();
        DrawPointer();
        CanvasArea.CaptureMouse();
        e.Handled=true;
    }

    private void PointerUp(object sender,MouseButtonEventArgs e)
    {
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Right)) return;
        if (!CanvasArea.IsMouseCaptured) return;
        Pointer(e,e.ChangedButton==MouseButton.Left?Action.LeftUp:Action.RightUp);
        if (e.LeftButton==MouseButtonState.Released && e.RightButton==MouseButtonState.Released)
            CanvasArea.ReleaseMouseCapture();
        e.Handled=true;
    }

    private void PointerMove(object sender,MouseEventArgs e)
    {
        long now=Environment.TickCount64;
        if (!CanvasArea.IsKeyboardFocused || now-_previousMove<16) return;
        _previousMove=now;
        Pointer(e,Action.Move);
    }

    private void PointerWheel(object sender,MouseWheelEventArgs e)
    {
        if (CanvasArea.IsKeyboardFocused)
            e.Handled=Pointer(e,Action.Wheel,(short)Math.Clamp(e.Delta,-1200,1200));
    }

    private void KeyPressed(object sender,KeyEventArgs e) => Forward(e,true);
    private void KeyReleased(object sender,KeyEventArgs e) => Forward(e,false);
    private void Forward(KeyEventArgs e,bool down)
    {
        if (_viewer?.Permission!=Access.Control || !CanvasArea.IsKeyboardFocused) return;
        if (e.Key==Key.F12)
        {
            DropInput();
            Keyboard.ClearFocus();
            e.Handled=true;
            return;
        }
        if (e.Key==Key.System || (Keyboard.Modifiers & (ModifierKeys.Windows|ModifierKeys.Alt))!=0) return;
        var key=new ControlInput(down?Action.KeyDown:Action.KeyUp,Value:(short)KeyInterop.VirtualKeyFromKey(e.Key));
        if (key.Valid) e.Handled=_viewer.Post(key);
    }

    private void DropInput()
    {
        if (CanvasArea.IsMouseCaptured) CanvasArea.ReleaseMouseCapture();
        _viewer?.Release();
        DrawPointer();
    }

    private void OnDeactivated(object? sender,EventArgs e) => DropInput();
    private void LostCanvasFocus(object sender,KeyboardFocusChangedEventArgs e) => DropInput();
}
