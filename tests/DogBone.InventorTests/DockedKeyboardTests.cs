using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using A=Inventor;
using W=System.Windows;
using C=System.Windows.Controls;
using I=System.Windows.Interop;
using M=System.Windows.Media;
using D=System.Windows.Threading;
using DogBone.AddIn;
using DogBone.Core;
using IO=System.IO;

// No Inventor session or user input is used. The test posts keys to its own child window and
// runs a native host accelerator table before TranslateMessage/DispatchMessage.
internal static class DockedKeyboardTests {
    [StructLayout(LayoutKind.Sequential)]
    struct Accelerator { public byte Modifiers;public ushort Key,Command; }
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr CreateWindowEx(int exStyle,string className,string title,int style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr SetActiveWindow(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr GetFocus();
    [DllImport("user32.dll")]static extern IntPtr SetFocus(IntPtr h);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out System.Drawing.Point point);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="SendMessageW")]static extern IntPtr SendMessage(IntPtr h,uint id,IntPtr w,IntPtr l);
    [DllImport("user32.dll",EntryPoint="CreateAcceleratorTableW",SetLastError=true)]static extern IntPtr CreateAcceleratorTable(Accelerator[] table,int count);
    [DllImport("user32.dll")]static extern bool DestroyAcceleratorTable(IntPtr table);
    [DllImport("user32.dll",EntryPoint="TranslateAcceleratorW")]static extern int TranslateAccelerator(IntPtr h,IntPtr table,ref WindowKeyMessages.NativeMessage msg);
    [DllImport("user32.dll",EntryPoint="PeekMessageW")]static extern bool PeekMessage(out WindowKeyMessages.NativeMessage msg,IntPtr window,uint first,uint last,uint flags);
    [DllImport("user32.dll",EntryPoint="PostMessageW",SetLastError=true)]static extern bool PostMessage(IntPtr h,uint id,IntPtr w,IntPtr l);
    [DllImport("user32.dll")]static extern bool TranslateMessage(ref WindowKeyMessages.NativeMessage msg);
    [DllImport("user32.dll",EntryPoint="DispatchMessageW")]static extern IntPtr DispatchMessage(ref WindowKeyMessages.NativeMessage msg);
    [DllImport("user32.dll")]static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")]static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")]static extern uint MapVirtualKey(uint key,uint type);
    static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    static IEnumerable<W.DependencyObject> Visuals(W.DependencyObject e) {
        yield return e;
        for(int i=0;i<M.VisualTreeHelper.GetChildrenCount(e);i++)foreach(var child in Visuals(M.VisualTreeHelper.GetChild(e,i)))yield return child;
    }

    internal static int Run() {
        var results=new List<string>();string? error=null;IntPtr parent=IntPtr.Zero,table=IntPtr.Zero;
        var culture=CultureInfo.CurrentCulture;var saved=new byte[256];GetKeyboardState(saved);
        try {
            CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
            var session=new Session{App=null!,Root=DispatchProxy.Create<A.Document,KeyboardTestDocument>(),Plates=[],Joints=true,RequiresJointRoles=true};
            session.Options.Diameter=2;session.Options.Margin=0;session.Options.Style=ReliefStyle.SideSemicircle;session.Options.AutoSide=true;
            using var command=new CommandForm(session,false,true);
            var view=command.DockView!;
            parent=CreateWindowEx(0,"STATIC","DogBone native input test",unchecked((int)0x90000000),12,12,580,1180,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            if(parent==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            SetActiveWindow(parent);
            Keys[] shortcuts=[Keys.D2,Keys.Back,Keys.Enter,Keys.Tab,Keys.OemPeriod,Keys.Escape];
            var acc=shortcuts.Select(k=>new Accelerator{Modifiers=1,Key=(ushort)k,Command=100}).Append(new Accelerator{Modifiers=9,Key=(ushort)Keys.A,Command=101}).ToArray();
            table=CreateAcceleratorTable(acc,acc.Length);if(table==IntPtr.Zero)throw new Win32Exception(Marshal.GetLastWin32Error());
            int hostCommands=0;
            void Pump(){
                int n=0;
                while(PeekMessage(out var msg,IntPtr.Zero,0,0,1)){
                    if(++n>10000)throw new Exception("Message pump did not become idle");
                    if(TranslateAccelerator(parent,table,ref msg)!=0){hostCommands++;continue;}
                    TranslateMessage(ref msg);DispatchMessage(ref msg);
                }
            }
            void Key(Keys k,bool ctrl=false,IntPtr? target=null){
                var window=target??GetFocus();
                var state=(byte[])saved.Clone();
                foreach(int v in new[]{0x10,0x11,0x12,0xA0,0xA1,0xA2,0xA3,0xA4,0xA5})state[v]=0;
                if(ctrl)state[0x11]=state[0xA2]=0x80;
                state[(int)k]|=0x80;Require(SetKeyboardState(state),"Cannot set fixture modifier state");
                int bits=1|((int)MapVirtualKey((uint)k,0)<<16);
                Require(PostMessage(window,0x100,(IntPtr)(int)k,(IntPtr)bits),"Key down was not queued");Pump();
                state[(int)k]&=0x7f;SetKeyboardState(state);
                Require(PostMessage(window,0x101,(IntPtr)(int)k,(IntPtr)(bits|unchecked((int)0xc0000000))),"Key up was not queued");Pump();
                SetKeyboardState(saved);
            }
            C.TextBox Field(string id)=>Visuals(view.Root).OfType<C.TextBox>().Single(e=>W.Automation.AutomationProperties.GetAutomationId(e)==id+"Input");
            void Read()=>typeof(CommandForm).GetMethod("ReadOptions",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(command,null);
            using(var unbridged=new I.HwndSource(new I.HwndSourceParameters("Unbridged",560,1100){ParentWindow=parent,WindowStyle=0x50000000})){
                var baseline=new C.TextBox{Text="2.00"};unbridged.RootVisual=baseline;
                DockedNumberInput.Focus(baseline);Pump();Key(Keys.D2);
                Require(hostCommands==1&&baseline.Text=="2.00","Host accelerator baseline was not exercised");
            }
            var pane=DispatchProxy.Create<A.DockableWindow,KeyboardTestPane>();
            var native=(KeyboardTestPane)(object)pane;native.Parent=parent;
            using var dock=new DockedContent(pane,command);
            dock.Display(command.Width,command.MinimumSize.Width);command.StartSession();
            D.Dispatcher.CurrentDispatcher.Invoke(()=>{},D.DispatcherPriority.Loaded);
            view.Root.UpdateLayout();Pump();
            var surface=(I.HwndSource)W.PresentationSource.FromVisual(view.Root);
            Require(surface.Handle==native.Child,"Inventor pane did not receive the command surface");
            void Click(W.FrameworkElement element){
                element.BringIntoView();view.Root.UpdateLayout();Pump();
                var center=element.TranslatePoint(new W.Point(element.ActualWidth/2,element.ActualHeight/2),view.Root);
                var pixels=surface.CompositionTarget.TransformToDevice.Transform(center);
                var point=(IntPtr)(((int)Math.Round(pixels.Y)<<16)|(ushort)Math.Round(pixels.X));
                // WPF also hit-tests the desktop cursor. Position only our borderless test window
                // under it so mouse messages work on a private desktop without moving the pointer.
                GetCursorPos(out var cursor);
                var corner=view.Root.PointToScreen(default);
                var screen=view.Root.PointToScreen(center);
                Require(SetWindowPos(parent,IntPtr.Zero,(int)Math.Round(corner.X+cursor.X-screen.X),(int)Math.Round(corner.Y+cursor.Y-screen.Y),0,0,0x15),"Could not position test window");Pump();
                var mouseState=(byte[])saved.Clone();
                foreach(var (id,button) in new[]{(0x200,0),(0x201,1),(0x202,0)}){
                    mouseState[1]=(byte)(button==0?0:0x80);SetKeyboardState(mouseState);
                    Require(PostMessage(surface.Handle,(uint)id,(IntPtr)button,point),"Mouse input was not queued");Pump();
                }
                SetKeyboardState(saved);
            }
            void Focus(C.TextBox edit){
                Click(edit);
                Require(edit.IsKeyboardFocused&&GetFocus()==surface.Handle,"Mouse click did not focus "+W.Automation.AutomationProperties.GetAutomationId(edit));
            }
            var diameter=Field("Diameter");SetFocus(parent);Focus(diameter);
            dock.Focus();Require(diameter.IsKeyboardFocused,"Showing the dock took focus from its field");
            Require(diameter.SelectionLength==diameter.Text.Length,"First click did not select the old value");
            Require((SendMessage(surface.Handle,0x87,IntPtr.Zero,IntPtr.Zero).ToInt32()&0x83)==0x83,"Host did not receive the editor dialog-code flags");
            results.Add("docked command opens, mouse selects the numeric field, native focus follows");
            Key(Keys.A,true);Require(diameter.SelectionLength==diameter.Text.Length,"Ctrl+A did not select the field");
            Key(Keys.D2);Key(Keys.OemPeriod);Key(Keys.D7);Key(Keys.Back);Key(Keys.D5);
            Require(diameter.Text=="2.5","Decimal edit/backspace mismatch: "+diameter.Text);
            Key(Keys.Enter);Read();Require(diameter.Text=="2.50"&&session.Options.Diameter==2.5&&hostCommands==1,"Enter failed to commit only the editor");
            Require(diameter.IsKeyboardFocused&&!session.HasPreview,"Enter started a panel command while editing");
            results.Add("native-host decimal typing, Ctrl+A, backspace, Enter");
            var count=Field("Count");Focus(count);Key(Keys.D1);Key(Keys.D2);Read();
            Require(count.Text=="12"&&session.Options.Count==12,"Integer typing lost a digit or delivered it twice");
            Key(Keys.Left);Key(Keys.Delete);Read();Require(session.Options.Count==1,"Delete/Left did not edit the integer");
            results.Add("integer edit, navigation and Delete");
            var clearance=Field("Clearance");Focus(clearance);Key(Keys.A,true);Key(Keys.D0);Key(Keys.Decimal);Key(Keys.D2);Key(Keys.D5);
            Key(Keys.Tab);Read();Require(!clearance.IsKeyboardFocused&&session.Options.Clearance==0.25&&hostCommands==1,"Numpad decimal or Tab failed");
            results.Add("numpad decimal, Tab commits and traverses");
            SetFocus(parent);Pump();int prior=hostCommands;Key(Keys.D2);Require(hostCommands==prior+1&&!view.IsEditingNumber,"Host shortcut was captured after returning to its window");
            Focus(count);prior=hostCommands;Key(Keys.D2,target:parent);Require(hostCommands==prior+1,"A different HWND's key was captured");
            prior=hostCommands;Key(Keys.Escape);Require(hostCommands==prior+1,"The field captured the host Escape command");
            results.Add("keyboard ownership and host shortcuts");
            var advanced=Visuals(view.Root).OfType<C.Expander>().Single(e=>Equals(e.Header,"高级特性"));
            Click((C.Primitives.ToggleButton)advanced.Template.FindName("HeaderSite",advanced));Require(advanced.IsExpanded,"Section click did not expand the editor");var extra=Field("Extra");Focus(extra);Key(Keys.A,true);Key(Keys.D0);Key(Keys.OemPeriod);Key(Keys.D0);Key(Keys.D8);Key(Keys.Enter);Read();
            Require(session.Options.Extra==0.08,"Advanced numeric setting not applied");advanced.IsExpanded=false;view.Root.Focus();Pump();
            results.Add("advanced field editing");
            foreach(double height in new[]{700.0,320.0}) {
                var size=new W.Size(360,height);view.Root.Measure(size);view.Root.Arrange(new W.Rect(size));view.Root.UpdateLayout();
                foreach(string id in new[]{"PreviewButton","Apply","ApplyNext","Cancel"}){
                    var b=Visuals(view.Root).OfType<C.Button>().Single(e=>W.Automation.AutomationProperties.GetAutomationId(e)==id);
                    var point=b.TranslatePoint(default,view.Root);Require(b.IsVisible&&point.Y>=0&&point.Y+b.ActualHeight<=height+1,"Footer clipped: "+id);
                }
            }
            var full=new W.Size(370,810);view.Root.Measure(full);view.Root.Arrange(new W.Rect(full));view.Root.UpdateLayout();
            var dpi=M.VisualTreeHelper.GetDpi(view.Root);
            var bmp=new M.Imaging.RenderTargetBitmap((int)Math.Ceiling(full.Width*dpi.DpiScaleX),(int)Math.Ceiling(full.Height*dpi.DpiScaleY),
                dpi.PixelsPerInchX,dpi.PixelsPerInchY,M.PixelFormats.Pbgra32);
            bmp.Render(view.Root);var png=new M.Imaging.PngBitmapEncoder();png.Frames.Add(M.Imaging.BitmapFrame.Create(bmp));
            using(var output=IO.File.Create("artifacts/keyboard-panel.png"))png.Save(output);
            results.Add("original section layout and fixed footer at two sizes");
            dock.Dispose();Require(native.Child==IntPtr.Zero,"Pane retained its closed child");
            SetFocus(parent);prior=hostCommands;Key(Keys.D2);Require(hostCommands==prior+1,"Host shortcut did not work after closing the dock");
        }catch(Exception ex){error=ex.ToString();Console.WriteLine(error);}
        finally{
            SetKeyboardState(saved);CultureInfo.CurrentCulture=culture;
            if(table!=IntPtr.Zero)DestroyAcceleratorTable(table);
            if(parent!=IntPtr.Zero)DestroyWindow(parent);
        }
        IO.File.WriteAllText("artifacts/dock-keyboard.json",JsonSerializer.Serialize(new{status=error==null?"passed":"failed",version=typeof(CommandForm).Assembly.GetName().Version?.ToString(),results,error},new JsonSerializerOptions{WriteIndented=true}));
        foreach(var result in results)Console.WriteLine("PASS "+result);
        return error==null?0:1;
    }
}

public class KeyboardTestDocument : DispatchProxy {
    protected override object? Invoke(MethodInfo? method,object?[]? args)=>method?.Name switch {
        "get_DocumentType"=>A.DocumentTypeEnum.kPartDocumentObject,
        "get_InternalName"=>"DogBone numeric input test",
        _=>throw new NotSupportedException(method?.Name)
    };
}

public class KeyboardTestPane : DispatchProxy {
    internal IntPtr Parent,Child;
    bool visible;
    protected override object? Invoke(MethodInfo? method,object?[]? args){
        switch(method?.Name){
            case "get_HWND":return Convert.ChangeType(Parent.ToInt64(),method.ReturnType);
            case "AddChild":Child=new IntPtr(Convert.ToInt64(args![0]));return null;
            case "Clear":Child=IntPtr.Zero;return null;
            case "get_IsCustomized":return true;
            case "SetMinimumSize":return null;
            case "get_Width":return 580;
            case "set_Visible":visible=(bool)args![0]!;return null;
            case "get_Visible":return visible;
            default:throw new NotSupportedException(method?.Name);
        }
    }
}
