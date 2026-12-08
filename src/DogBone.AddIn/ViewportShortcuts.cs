using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DogBone.AddIn;

internal static class ViewportShortcuts {
    public static IDisposable? Attach(IntPtr viewport,Func<Keys,bool,bool> handleKey) =>
        WindowKeyMessages.Attach(viewport,true,message=>{
            if(message.Id!=0x0100)return false;
            var key=(Keys)message.WParam.ToInt64();
            return (key is Keys.Tab or Keys.Enter)&&handleKey(key|Control.ModifierKeys,(message.LParam.ToInt64()&(1L<<30))!=0);
        });
}

// Modeless controls share Inventor's native UI thread. Let the owning control process its
// queued keystroke before the host's command accelerators; ignore other windows and non-removing peeks.
internal sealed class WindowKeyMessages : IDisposable {
    readonly IntPtr owner;
    readonly bool includeChildren;
    readonly Func<NativeMessage,bool> consume;
    readonly HookProcedure callback;
    IntPtr hook;

    internal static WindowKeyMessages? Attach(IntPtr window,bool includeChildren,Func<NativeMessage,bool> consume) {
        uint thread=GetCurrentThreadId();
        if(window==IntPtr.Zero||GetWindowThreadProcessId(window,IntPtr.Zero)!=thread)return null;
        return new(window,thread,includeChildren,consume);
    }
    WindowKeyMessages(IntPtr window,uint thread,bool includeChildren,Func<NativeMessage,bool> consume) {
        owner=window;this.includeChildren=includeChildren;this.consume=consume;
        callback=FilterMessage;
        hook=SetWindowsHookEx(3,callback,IntPtr.Zero,thread); // WH_GETMESSAGE, this thread only
        if(hook==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    IntPtr FilterMessage(int code,IntPtr removed,IntPtr pointer) {
        if(code>=0&&removed==new IntPtr(1)) {
            var window=Marshal.ReadIntPtr(pointer);
            int id=Marshal.ReadInt32(pointer,IntPtr.Size);
            if(id is >=0x0100 and <=0x0103 &&(window==owner||(includeChildren&&IsChild(owner,window)))) {
                try {
                    if(consume(Marshal.PtrToStructure<NativeMessage>(pointer)))
                        Marshal.WriteInt32(pointer,IntPtr.Size,0); // WM_NULL; the host must not dispatch it again.
                }catch(Exception e){Log.Error(e);}
            }
        }
        return CallNextHookEx(hook,code,removed,pointer);
    }
    public void Dispose() {
        if(hook==IntPtr.Zero)return;
        UnhookWindowsHookEx(hook);hook=IntPtr.Zero;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeMessage {
        internal IntPtr Window;
        internal uint Id;
        internal IntPtr WParam,LParam;
        internal uint Time;
        internal int X,Y;
        internal uint Reserved;
    }
    delegate IntPtr HookProcedure(int code,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll",EntryPoint="SetWindowsHookExW",SetLastError=true)]static extern IntPtr SetWindowsHookEx(int id,HookProcedure procedure,IntPtr module,uint thread);
    [DllImport("user32.dll")]static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")]static extern IntPtr CallNextHookEx(IntPtr hook,int code,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr window,IntPtr processId);
    [DllImport("user32.dll")]static extern bool IsChild(IntPtr parent,IntPtr window);
    [DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
}
