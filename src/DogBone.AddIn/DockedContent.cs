using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Inventor;

namespace DogBone.AddIn;

// Inventor owns the outer dock. WPF lays out the panel in DIPs inside one native child.
sealed class DockedContent : IDisposable {
    readonly DockableWindow pane;
    readonly CommandForm command;
    readonly IntPtr parent;
    readonly HwndSource surface;
    readonly DispatcherTimer monitor;
    IDisposable? numberInput;
    int width,height;
    bool attached,disposed;

    [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll",SetLastError=true)] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);

    internal DockedContent(DockableWindow pane,CommandForm command) {
        this.pane=pane;this.command=command;parent=new IntPtr(pane.HWND);
        var parameters=new HwndSourceParameters(command.Text){
            ParentWindow=parent,TreatAsInputRoot=true,WindowStyle=0x40000000|0x02000000|0x04000000,Width=1,Height=1
        };
        surface=new HwndSource(parameters);
        monitor=new DispatcherTimer(DispatcherPriority.Background,surface.Dispatcher){Interval=TimeSpan.FromMilliseconds(160)};
        try {
            surface.RootVisual=command.DockView!.Root;
            surface.SizeToContent=System.Windows.SizeToContent.Manual;
            surface.AddHook(Messages);
            numberInput=DockedNumberInput.Attach(surface,command.DockView);
            monitor.Tick+=Tick;
            pane.AddChild(surface.Handle.ToInt64());attached=true;
        }catch{Dispose();throw;}
    }
    internal void Display(int preferredWidth,int minimumWidth) {
        bool customized=pane.IsCustomized;
        if(!customized)pane.SetDockingState(DockingStateEnum.kDockRight);
        pane.SetMinimumSize(260,minimumWidth);pane.Visible=true;
        if(!customized||pane.Width<minimumWidth)pane.Width=preferredWidth;
        Resize();monitor.Start();
    }
    internal void Focus(){if(command.DockView is {} view&&!view.Root.IsKeyboardFocusWithin)view.Root.Focus();}
    void Tick(object? sender,EventArgs e) {
        if(disposed)return;
        try{
            if(!pane.Visible){command.Close();return;}
            Resize();
        }catch(Exception error) when(error is COMException or System.ComponentModel.Win32Exception){
            Log.Error(error);command.Close();
        }
    }
    void Resize() {
        if(!GetClientRect(parent,out var r)||r.Right<=0||r.Bottom<=0||(r.Right==width&&r.Bottom==height))return;
        if(!SetWindowPos(surface.Handle,IntPtr.Zero,0,0,r.Right,r.Bottom,0x0004|0x0010|0x0040))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        width=r.Right;height=r.Bottom;
    }
    IntPtr Messages(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled) {
        if(message==0x0087&&command.DockView?.IsEditingNumber==true){handled=true;return new IntPtr(0x83);} // WM_GETDLGCODE: arrows, Tab and characters
        if(message==0x10&&!disposed){handled=true;surface.Dispatcher.BeginInvoke((Action)command.Close);}
        return IntPtr.Zero;
    }
    public void Dispose() {
        if(disposed)return;disposed=true;
        numberInput?.Dispose();numberInput=null;
        monitor.Stop();monitor.Tick-=Tick;
        try{if(attached)pane.Clear();}catch(COMException e){Log.Error(e);}
        finally{surface.RemoveHook(Messages);surface.RootVisual=null;surface.Dispose();}
    }
}
