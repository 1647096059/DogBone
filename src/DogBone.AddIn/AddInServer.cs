using System.Runtime.InteropServices;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

[Guid("3F2D8B19-41B9-4D91-A2E5-7AD99135D4B1"),ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class AddInServer : ApplicationAddInServer {
    IApp? app;
    CommandForm? form;
    DockableWindow? pane;
    DockableWindowsEvents? dockEvents;
    DockedContent? dockedContent;
    readonly List<ButtonDefinition> buttons=[];
    ModelingEvents? modeling;
    public object Automation=>this;
    public void Activate(ApplicationAddInSite site,bool firstTime) {
        try {
            app=site.Application;
            ButtonDefinition Button(string caption,string name,CommandSymbol symbol,string description,string help) {
                ButtonDefinition b;
                try{b=(ButtonDefinition)app.CommandManager.ControlDefinitions[name];}
                catch{b=app.CommandManager.ControlDefinitions.AddButtonDefinition(caption,name,CommandTypesEnum.kShapeEditCmdType,FeatureWriter.ClientId);}
                b.DescriptionText=description;b.ToolTipText=description;
                b.StandardIcon=(stdole.IPictureDisp)CommandArt.Picture(CommandArt.Icon(symbol,16));b.LargeIcon=(stdole.IPictureDisp)CommandArt.Picture(CommandArt.Icon(symbol,32));
                var tip=b.ProgressiveToolTip;tip.Title=caption;tip.Description=description;tip.ExpandedDescription=help;tip.Image=CommandArt.Picture(CommandArt.Diagram(symbol));tip.IsProgressive=true;
                buttons.Add(b);return b;
            }
            var dog=Button("狗骨头","DogBone.Relief",CommandSymbol.Relief,"识别通孔和开口槽内角，添加刀具避空水口。","打开后直接点击板件实体加入，再点一次取消。设置完成后点击“预览”。可单击内角边补选，Ctrl + 单击排除。按当前模型新增操作；修改已有节点请用“编辑连接”。");dog.OnExecute+=Dog;
            var tabs=Button("矩形榫卯","DogBone.Tabs",CommandSymbol.Tabs,"在接触或相交的直角板件间，均匀生成榫头和榫眼。","适合板端与板面连接，包括 T 形连接。板件应处于最终装配位置；可设置数量、两端预留和每侧间隙，并同时生成狗骨头。");tabs.OnExecute+=Tabs;
            var fingers=Button("指接","DogBone.Fingers",CommandSymbol.Fingers,"将两块板的端部制成互相咬合的交错齿槽。","用于直角或斜交板端。齿段交替属于两块板，可交换首齿归属。T 形连接请用矩形榫卯。");fingers.OnExecute+=Fingers;
            var edit=Button("编辑连接","DogBone.Edit",CommandSymbol.Edit,"载入已有连接的参数，预览后可替换原节点。","选择板件或插件节点；只有一组操作时可直接执行。装配中会编辑整批配合零件。也可双击插件节点；生成可撤销，取消保留原结果。");edit.OnExecute+=Edit;
            foreach(var ribbonName in new[]{"Part","Assembly"}) {
                var ribbon=app.UserInterfaceManager.Ribbons[ribbonName];RibbonTab tab;
                try{tab=ribbon.RibbonTabs["DogBone.Tools"];}catch{tab=ribbon.RibbonTabs.Add("板件连接","DogBone.Tools",FeatureWriter.ClientId);}
                // Migrate the original compact panel on existing installations as well.
                try {
                    var old=tab.RibbonPanels.Cast<RibbonPanel>().FirstOrDefault(p=>p.InternalName=="DogBone.Commands");
                    old?.Delete();
                }catch(COMException e){Log.Error(e);}
                void Panel(string caption,string name,params ButtonDefinition[] commands) {
                    RibbonPanel panel;try{panel=tab.RibbonPanels[name];}catch{panel=tab.RibbonPanels.Add(caption,name,FeatureWriter.ClientId);}
                    var installed=panel.CommandControls.Cast<CommandControl>()
                        .Select(control=>control.ControlDefinition?.InternalName).ToHashSet(StringComparer.Ordinal);
                    foreach(var button in commands)
                        if(installed.Add(button.InternalName))panel.CommandControls.AddButton(button,true,true);
                }
                Panel("刀具避空","DogBone.Reliefs",dog);Panel("自动榫卯","DogBone.Joints",tabs,fingers);Panel("修改连接","DogBone.History",edit);
            }
            modeling=app.ModelingEvents;modeling.OnClientFeatureDoubleClick+=DoubleClick;
            dockEvents=app.UserInterfaceManager.DockableWindows.Events;dockEvents.OnHide+=HidePane;
        }catch(Exception e){Log.Error(e);MessageBox.Show("插件加载失败："+e.Message,"板件连接");}
    }
    void Dog(NameValueMap context)=>Open(false,JointKind.Tabs);
    void Tabs(NameValueMap context)=>Open(true,JointKind.Tabs);
    void Fingers(NameValueMap context)=>Open(true,JointKind.Fingers);
    void Edit(NameValueMap context) {
        if(app==null)return;
        try{Show(CommandSessions.Edit(app,app.ActiveDocument));}
        catch(Exception e){Report(e);}
    }
    void DoubleClick(_Document document,ClientFeature feature,NameValueMap context,out HandlingCodeEnum handling) {
        handling=HandlingCodeEnum.kEventNotHandled;if(app==null||!History.Ours(feature))return;
        handling=HandlingCodeEnum.kEventHandled;
        try{Show(History.Edit(app,app.ActiveDocument,feature));}catch(Exception e){Report(e);}
    }
    void Open(bool joints,JointKind kind) {
        if(app==null)return;
        if(form!=null&&!form.IsDisposed){if(pane!=null)pane.Visible=true;dockedContent?.Focus();return;}
        try{var root=app.ActiveDocument??throw new ArgumentException("请先打开板件模型。");Show(CommandSessions.Open(app,root,joints,kind));}
        catch(Exception e){Report(e);}
    }
    void Show(Session session) {
        if(form!=null&&!form.IsDisposed){if(pane!=null)pane.Visible=true;dockedContent?.Focus();return;}
        var host=pane??=app!.UserInterfaceManager.DockableWindows.Add(FeatureWriter.ClientId,"DogBone.Properties","特性 · 板件连接");
        var command=new CommandForm(session,true,true);
        form=command;
        command.Disposed+=(_,_)=>{
            if(!ReferenceEquals(form,command))return;
            form=null;var binding=dockedContent;dockedContent=null;
            try{binding?.Dispose();}finally{try{host.Visible=false;}catch(COMException e){Log.Error(e);}}
        };
        try {
            dockedContent=new DockedContent(host,command);
            dockedContent.Display(command.Width,command.MinimumSize.Width);
            command.StartSession();
        }catch{
            command.Dispose();
            throw;
        }
    }
    void HidePane(DockableWindow window,EventTimingEnum timing,NameValueMap context,out HandlingCodeEnum handling) {
        handling=HandlingCodeEnum.kEventNotHandled;
        if(timing==EventTimingEnum.kAfter&&window.InternalName=="DogBone.Properties")form?.Close();
    }
    void Report(Exception e){
        Log.Error(e);
        if(e is System.ComponentModel.Win32Exception w&&CommandForm.IsWindowResourceError(w)&&app!=null) {
            app.StatusBarText="Windows 桌面窗口资源不足。请关闭暂不用的窗口后重新打开板件连接。";
            return;
        }
        MessageBox.Show(e.Message,"板件连接",MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
    public void Deactivate(){form?.Close();if(dockEvents!=null)dockEvents.OnHide-=HidePane;dockEvents=null;pane?.Delete();pane=null;if(modeling!=null)modeling.OnClientFeatureDoubleClick-=DoubleClick;if(buttons.Count==4){buttons[0].OnExecute-=Dog;buttons[1].OnExecute-=Tabs;buttons[2].OnExecute-=Fingers;buttons[3].OnExecute-=Edit;}buttons.Clear();modeling=null;app=null;}
    public void ExecuteCommand(int commandID){}
}
