using System.Runtime.InteropServices;
using System.Windows.Interop;
using WInput=System.Windows.Input;

namespace DogBone.AddIn;

internal static class DockedNumberInput {
    [DllImport("user32.dll")]static extern IntPtr GetFocus();
    [DllImport("user32.dll")]static extern IntPtr SetFocus(IntPtr window);
    [DllImport("user32.dll")]static extern bool TranslateMessage(ref WindowKeyMessages.NativeMessage message);
    [DllImport("user32.dll",EntryPoint="DispatchMessageW")]static extern IntPtr DispatchMessage(ref WindowKeyMessages.NativeMessage message);

    internal static void Focus(System.Windows.Controls.TextBox editor) {
        if(System.Windows.PresentationSource.FromVisual(editor) is HwndSource source&&GetFocus()!=source.Handle)
            SetFocus(source.Handle);
        editor.Focus();
    }
    internal static IDisposable Attach(HwndSource source,DockedCommandView view) {
        return WindowKeyMessages.Attach(source.Handle,false,Route)??throw new InvalidOperationException("数值编辑器须在面板所属线程启动。");

        bool Route(WindowKeyMessages.NativeMessage message) {
            if(GetFocus()!=source.Handle||!view.IsEditingNumber)return false;
            if(message.Id is 0x0100 or 0x0101) {
                var key=(Keys)message.WParam.ToInt32();
                var modifiers=WInput.Keyboard.Modifiers;
                if((modifiers&(WInput.ModifierKeys.Alt|WInput.ModifierKeys.Windows))!=0||
                    key is Keys.Escape or Keys.LWin or Keys.RWin or >=Keys.F1 and <=Keys.F24)return false;
                if((modifiers&WInput.ModifierKeys.Control)!=0&&key is not (Keys.A or Keys.C or Keys.V or Keys.X or Keys.Z or
                    Keys.Y or Keys.Left or Keys.Right or Keys.Home or Keys.End or Keys.Back or Keys.Delete or Keys.ControlKey))return false;
            }
            // Inventor may translate the queued key into a command before dispatching to its child.
            // Give WPF its normal preprocessing and exactly one Win32 translation for an unhandled key.
            var msg=new MSG{hwnd=message.Window,message=(int)message.Id,wParam=message.WParam,lParam=message.LParam,
                time=unchecked((int)message.Time),pt_x=message.X,pt_y=message.Y};
            if(!ComponentDispatcher.RaiseThreadMessage(ref msg)) {
                if(message.Id==0x0100)TranslateMessage(ref message);
                DispatchMessage(ref message);
            }
            return true;
        }
    }
}
