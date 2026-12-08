using System.Drawing;
using DogBone.Core;
namespace DogBone.AddIn;

public sealed class CommandForm : Form {
    Session session;
    readonly bool enablePreview;
    Preview? preview;
    IDisposable? viewportShortcuts;
    readonly NumericUpDown diameter=Number("Diameter",0.1m,1000,3),extra=Number("Extra",0,100,0.05m),wall=Number("MinWall",0,100,0.5m),
        count=Number("Count",1,100,3,0),margin=Number("Margin",0,10000,6),clearance=Number("Clearance",0,100,0.1m);
    readonly CheckBox byLength=new(){Name="ByMaxSegmentLength",Text="按最大段长",AutoSize=true};
    readonly NumericUpDown maxLength=Number("MaxSegmentLength",0.1m,10000,30);
    readonly CheckBox dogs=new(){Text="同时生成狗骨头",AutoSize=true},swap=new(){AutoSize=true};
    readonly Button apply=new(){Name="Apply",Text="确定",Enabled=false};
    readonly Button applyNext=new(){Name="ApplyNext",Text="+",AccessibleName="确定并开始下一批",Enabled=false};
    readonly Button previewButton=new(){Name="PreviewButton",Text="预览",Enabled=false};
    readonly Label status=new(){AutoSize=true,Dock=DockStyle.Top};
    readonly ListBox problems=new(){Dock=DockStyle.Top,HorizontalScrollbar=true,Height=64,BorderStyle=BorderStyle.FixedSingle};
    readonly LinkLabel safeSemicircles=new(){Name="SafeSemicircles",Text="改用沿边半圆（自动）",AutoSize=true,LinkColor=Accent,Visible=false};
    readonly Button repairStock=new(){Name="RepairStock",AutoSize=true,Visible=false,FlatStyle=FlatStyle.Flat};
    readonly ToolTip hints=new(){AutoPopDelay=15000,InitialDelay=450,ReshowDelay=100};
    readonly List<Image> ownedImages=[];
    readonly List<Button> styleButtons=[];
    readonly List<Button> directionButtons=[];
    readonly Button autoDirection=new(){Name="DirectionAuto",Text="自动",Size=new Size(44,32),FlatStyle=FlatStyle.Flat,Margin=new Padding(0,0,5,0)};
    readonly Button boardSelect=new(){Name="BoardSelect",Height=24,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,FlatStyle=FlatStyle.Flat};
    readonly Button anchorSelect=new(){Name="JointAnchorSelect",Height=24,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,FlatStyle=FlatStyle.Flat};
    readonly Button insertSelect=new(){Name="JointInsertSelect",Height=24,Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,FlatStyle=FlatStyle.Flat};
    readonly Button editPreview=new(){Name="EditPreview",Text="编辑预览 · 取消 / 恢复",Height=24,Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,Enabled=false};
    readonly CheckBox flipOne=new(){Name="FlipOne",Text="单点换向",Appearance=Appearance.Button,AutoSize=true,FlatStyle=FlatStyle.Flat};
    BoardPickingMode pickingMode;
    ReliefStyle selectedStyle;
    bool ready,closing,released;
    readonly bool docked;
    TableLayoutPanel? detachedLayout;
    internal DockedCommandView? DockView {get;private set;}
    readonly Dictionary<Control,Action> linkActions=[];
    static readonly Color Surface=Color.FromArgb(245,245,245),Bar=Color.FromArgb(232,232,232),Accent=Color.FromArgb(0,157,209);
    public CommandForm(Session initialSession,bool enablePreview=true):this(initialSession,enablePreview,false) {}
    internal CommandForm(Session initialSession,bool enablePreview,bool docked) {
        this.docked=docked;
        SuspendLayout();session=initialSession;this.enablePreview=enablePreview;
        Text=(session.Editing.Count>0?"编辑 · ":"")+(session.Joints?(session.Options.Kind==JointKind.Tabs?"矩形榫卯":"指接"):"狗骨头");
        AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Microsoft YaHei UI",9);BackColor=Surface;ForeColor=Color.FromArgb(65,65,65);
        ClientSize=new Size(360,session.Joints?525:420);MinimumSize=new Size(330,350);StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;MaximizeBox=false;MinimizeBox=false;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,40));
        if(docked)detachedLayout=layout;else Controls.Add(layout);
        var content=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=1,Margin=Padding.Empty};
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
        layout.Controls.Add(scroll,0,0);scroll.Controls.Add(content);
        var sections=new List<(string Title,ParameterGrid Grid,bool Expanded)>();
        void Wide(Control c){c.Dock=DockStyle.Top;c.Margin=Padding.Empty;int r=content.RowCount++;content.RowStyles.Add(new RowStyle(SizeType.AutoSize));content.Controls.Add(c,0,r);}
        void Section(string title,ParameterGrid fields,bool expanded=true) {
            if(docked){sections.Add((title,fields,expanded));Wide(fields);return;}
            var bar=new Button{Text=(expanded?"▾  ":"▸  ")+title,TextAlign=ContentAlignment.MiddleLeft,FlatStyle=FlatStyle.Flat,
                Dock=DockStyle.Top,Height=24,BackColor=Bar,Padding=new Padding(8,0,0,0)};
            bar.FlatAppearance.BorderSize=0;
            fields.Visible=expanded;Wide(bar);Wide(fields);
            bar.Click+=(_,_)=>{
                try {fields.Visible=!expanded;expanded=!expanded;}
                catch(System.ComponentModel.Win32Exception error) when(IsWindowResourceError(error)) {
                    fields.Visible=false;expanded=false;
                    Log.Error(error);status.Text="Windows 窗口资源不足，暂时无法展开这组参数。";
                }
                bar.Text=(expanded?"▾  ":"▸  ")+title;
            };
        }
        var symbol=!session.Joints?CommandSymbol.Relief:session.Options.Kind==JointKind.Fingers?CommandSymbol.Fingers:CommandSymbol.Tabs;
        if(!docked) {
            var breadcrumb=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Padding=new Padding(12,4,8,4),BackColor=Surface};
            breadcrumb.Controls.Add(new PictureBox{Image=CommandArt.Icon(symbol,32),Size=new Size(20,20),SizeMode=PictureBoxSizeMode.Zoom,Margin=new Padding(0,0,7,0)});
            var title=new Label{Text=Text,AutoSize=true,ForeColor=Accent,Margin=new Padding(0,3,6,0)};
            breadcrumb.Controls.Add(title);TextChanged+=(_,_)=>title.Text=Text;
            Wide(breadcrumb);
        }
        if(session.Notice.Length>0) {
            var notice=Note(session.Notice);Wide(notice);
            TextChanged+=(_,_)=>notice.Visible=session.Notice.Length>0;
        }
        var input=Fields();
        bool canPick=session.Editing.Count==0;
        if(session.Joints) {
            Field(input,"被插板（多选）",anchorSelect,"单击加入被插板（绿色），Ctrl + 单击切换。选完按 Tab 选择插板。");
            Field(input,"插板（多选）",insertSelect,"单击加入插板（蓝色），Ctrl + 单击切换。选完按 Enter 预览。");
            anchorSelect.Enabled=insertSelect.Enabled=canPick;
            anchorSelect.Click+=(_,_)=>TogglePicking(BoardPickingMode.JointAnchor);
            insertSelect.Click+=(_,_)=>TogglePicking(BoardPickingMode.JointInserts);
        }else{
            Field(input,"板件",boardSelect,"激活后单击板件加入或取消，再次点击此按钮结束选择。");
            boardSelect.Enabled=canPick;
            boardSelect.Click+=(_,_)=>TogglePicking(BoardPickingMode.Boards);
        }
        if(canPick)pickingMode=session.Joints?BoardPickingMode.JointAnchor:BoardPickingMode.Boards;
        hints.SetToolTip(editPreview,"单击水口圆或榫卯轮廓 / 中心十字取消，再点恢复；Ctrl + 单击始终排除。榫和槽成对取消。");
        Field(input,"预览操作",editPreview);
        editPreview.Click+=(_,_)=>{flipOne.Checked=false;SetPickingMode(BoardPickingMode.None);};
        SyncBoards();
        if(session.Root.DocumentType==Inventor.DocumentTypeEnum.kAssemblyDocumentObject)Span(input,Note("修改引用的原零件，同源实例同步变化。"));Section("输入几何图元",input);
        var behavior=Fields();
        Field(behavior,"刀具直径",diameter,"实际铣刀直径；避空半径 = 刀具半径 + 径向附加余量。","mm");
        var choices=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Dock=DockStyle.Top,Margin=Padding.Empty};
        foreach(var (choice,tip) in new[]{(ReliefStyle.Bisector,"角平分线狗骨头"),(ReliefStyle.SideSemicircle,"沿边半圆水口")}) {
            var art=CommandArt.ReliefOption(choice);ownedImages.Add(art);
            var b=new Button{Image=art,Size=new Size(32,32),FlatStyle=FlatStyle.Flat,Margin=new Padding(0,0,5,0),Tag=choice,BackColor=Surface};b.FlatAppearance.BorderSize=1;b.FlatAppearance.BorderColor=Surface;
            hints.SetToolTip(b,tip);b.Click+=(_,_)=>{selectedStyle=choice;StyleSelection();Changed(b,EventArgs.Empty);};styleButtons.Add(b);choices.Controls.Add(b);
        }
        Field(behavior,"水口形式",choices);
        var directions=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Dock=DockStyle.Top,Margin=Padding.Empty};
        hints.SetToolTip(autoDirection,"优先沿长边布置半圆，保留短边定位面；放不下时检查另一边。保留单点换向，并检查整组水口是否破坏定位面。");
        autoDirection.Click+=(_,_)=>{session.Options.AutoSide=true;session.Options.SideOverrides.Clear();StyleSelection();InvalidatePlan();};directions.Controls.Add(autoDirection);
        foreach(bool reverse in new[]{false,true}) {
            var art=CommandArt.ReliefOption(ReliefStyle.SideSemicircle,reverse);ownedImages.Add(art);
            var b=new Button{Name=reverse?"DirectionB":"DirectionA",Image=art,Size=new Size(32,32),FlatStyle=FlatStyle.Flat,Margin=new Padding(0,0,5,0),Tag=reverse};
            hints.SetToolTip(b,reverse?"全部沿相邻边 B；清除单点换向":"全部沿相邻边 A；清除单点换向");
            b.Click+=(_,_)=>{session.Options.AutoSide=false;session.Options.SideReverse=reverse;session.Options.SideOverrides.Clear();StyleSelection();InvalidatePlan();};directionButtons.Add(b);directions.Controls.Add(b);
        }
        directions.Controls.Add(flipOne);Field(behavior,"半圆方向",directions);
        hints.SetToolTip(flipOne,"激活后，单击预览圆切换该内角的相邻边方向。");
        flipOne.CheckedChanged+=(_,_)=>{if(flipOne.Checked)SetPickingMode(BoardPickingMode.None);if(preview!=null)preview.FlippingDirection=flipOne.Checked;};
        if(session.Joints) {
            bool tabs=session.Options.Kind==JointKind.Tabs;
            Field(behavior,"排布方式",byLength,"启用后，每处连接按自身长度增加数量，使名义段长不超过上限；关闭后使用固定数量。");
            string quantityHint=session.Options.UseWholeTabSeam?"每对板件整条接缝的榫头总数，包含接缝上的所有可用段。":"每处连接的榫头个数，配合板生成相同数量的榫眼。";
            Field(behavior,tabs?"榫头数量":"总齿段数",count,tabs?quantityHint:"两块板合计的交替齿段数；例如 4 段为 2 + 2，3 段为 2 + 1。至少 2 段。",tabs?"个":"段");
            Field(behavior,"最大段长",maxLength,tabs?"限制名义榫头与中间间隔的长度；两端预留不计入。间隙另计。每处连接独立计算，最多 100 个榫头。":"限制每个名义齿段，包含首尾齿段的端部预留；间隙另计。须大于两端预留，每处连接最多 100 段。","mm");
            string reserveHint=session.Options.UseWholeTabSeam?"接缝两端各留出至少此长度，按榫眼与水口的切削范围计算。":"连接线两端各留出此长度，不参与均匀排布。";
            Field(behavior,"两端预留",margin,tabs?reserveHint:"中间按扣除两端预留后的长度均分；两端预留各并入首尾齿段，不同时切空两块板。","mm");
            Field(behavior,"每侧间隙",clearance,"每侧装配间隙；0.10 mm 表示总共扩宽 0.20 mm。","mm");
            swap.Text=session.Options.Kind==JointKind.Fingers?"交换首齿归属":"交换榫头 / 榫眼板件";Field(behavior,"方向",swap,"切换两块板的榫卯分工。");
        }
        Section("行为",behavior);
        var output=Fields();if(session.Joints)Field(output,"避空",dogs,"榫卯生成后，同时添加铣刀避空水口。");
        var native=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty};
        native.Controls.Add(new PictureBox{Image=CommandArt.Icon(CommandSymbol.Edit,32),Size=new Size(26,26),SizeMode=PictureBoxSizeMode.Zoom,Margin=new Padding(0,0,5,0)});
        native.Controls.Add(new Label{Text="原实体特征",AutoSize=true,Margin=new Padding(0,4,0,0)});
        Field(output,"输出到",native,"写入原零件模型树，可撤销 / 重做；不自动保存模型。");Section("输出",output);
        var advanced=Fields();Field(advanced,"附加余量",extra,"在刀具半径之外额外增加的径向余量。","mm");Field(advanced,"剩余壁厚",wall,"水口与外轮廓或其他开口之间的最小材料厚度；同时用于检查切削后连续定位面的保留长度。","mm");Section("高级特性",advanced,false);
        var inspection=Fields();Span(inspection,status);Span(inspection,problems);
        Span(inspection,repairStock);
        repairStock.Click+=(_,_)=>{
            if(repairStock.Tag is not StockRepair repair)return;
            session.StagedRepairs.RemoveAll(r=>r.Remove==repair.Remove);
            session.StagedRepairs.Add(repair);
            RefreshPlan();
        };
        Span(inspection,safeSemicircles);
        hints.SetToolTip(safeSemicircles,"改用自动方向的沿边半圆，保留已取消的榫卯和水口。点击预览重新检查定位面。");
        linkActions[safeSemicircles]=()=>{selectedStyle=ReliefStyle.SideSemicircle;session.Options.AutoSide=true;session.Options.SideOverrides.Clear();StyleSelection();InvalidatePlan();};
        safeSemicircles.LinkClicked+=(_,_)=>linkActions[safeSemicircles]();
        var reset=new LinkLabel{Text="恢复自动识别",AutoSize=true,LinkColor=Accent};Span(inspection,reset);Section("预览",inspection);
        hints.SetToolTip(reset,"清除手动补选 / 排除，恢复自动识别结果。");
        var footer=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Surface,ColumnCount=4,Padding=new Padding(10,5,10,5),Margin=Padding.Empty};layout.Controls.Add(footer,0,1);
        layout.Controls.SetChildIndex(footer,0);
        var cancel=new Button{Name="Cancel",Text="取消"};
        foreach(var button in new[]{previewButton,apply,applyNext,cancel}){
            footer.ColumnStyles.Add(button==applyNext?new ColumnStyle(SizeType.Absolute,36):new ColumnStyle(SizeType.Percent,100f/3));
            button.Dock=DockStyle.Fill;button.Margin=new Padding(3,0,3,0);button.FlatStyle=FlatStyle.Flat;
            button.FlatAppearance.BorderColor=Color.FromArgb(178,178,178);footer.Controls.Add(button);
        }
        hints.SetToolTip(applyNext,"确定本次生成，然后用当前参数开始下一批选板。榫卯预览完成后可按 Enter。");
        apply.BackColor=Accent;apply.ForeColor=Color.White;apply.FlatAppearance.BorderColor=Accent;
        diameter.Value=(decimal)session.Options.Diameter;extra.Value=(decimal)session.Options.Extra;wall.Value=(decimal)session.Options.MinWall;selectedStyle=session.Options.Style;StyleSelection();
        count.Value=session.Options.Count;margin.Value=(decimal)session.Options.Margin;clearance.Value=(decimal)session.Options.Clearance;dogs.Checked=session.Options.WithDogBones;swap.Checked=session.Options.Swap;
        byLength.Checked=session.Options.UseMaxSegmentLength;maxLength.Value=(decimal)session.Options.MaxSegmentLength;
        void EnableLayout(){count.Enabled=!byLength.Checked;maxLength.Enabled=byLength.Checked;}EnableLayout();byLength.CheckedChanged+=(_,_)=>{EnableLayout();Changed(byLength,EventArgs.Empty);};
        void EnableRelief(){bool enabled=!session.Joints||dogs.Checked;diameter.Enabled=enabled;extra.Enabled=enabled;wall.Enabled=enabled;foreach(var b in styleButtons)b.Enabled=enabled;StyleSelection();}EnableRelief();dogs.CheckedChanged+=(_,_)=>EnableRelief();
        foreach(var number in new[]{diameter,extra,wall,count,margin,clearance,maxLength})number.ValueChanged+=Changed;dogs.CheckedChanged+=Changed;swap.CheckedChanged+=Changed;
        previewButton.Click+=(_,_)=>RefreshPlan();cancel.Click+=(_,_)=>Close();apply.Click+=(_,_)=>Commit(false);
        applyNext.Click+=(_,_)=>Commit(true);
        linkActions[reset]=()=>{session.Manual.Clear();session.StagedRepairs.Clear();session.State=new SelectionState();session.Options.ExcludedJoints.Clear();session.Options.SideOverrides.Clear();StyleSelection();InvalidatePlan();};
        reset.LinkClicked+=(_,_)=>linkActions[reset]();
        CancelButton=cancel;
        Shown+=(_,_)=>{
            if(TopLevel){var area=Screen.FromControl(this).WorkingArea;if(Height>area.Height-40)Height=area.Height-40;}
            if(!docked)StartSession();
        };
        AutoScaleDimensions=new SizeF(96,96);ResumeLayout(true);
        if(docked) {
            try{DockView=new DockedCommandView(sections,[previewButton,apply,applyNext,cancel],symbol,()=>Text,()=>session.Notice,hints,ActivateControl,HandleShortcut);}
            catch{Dispose();throw;}
        }
    }
    void ActivateControl(Control control) {
        if(!control.Enabled)return;
        if(linkActions.TryGetValue(control,out var action))action();
        else InvokeOnClick(control,EventArgs.Empty);
    }
    internal static bool IsWindowResourceError(System.ComponentModel.Win32Exception e)=>e.NativeErrorCode is 8 or 14 or 1450 or 1816;
    internal void StartSession() {
        if(ready||IsDisposed)return;
        ready=true;InvalidatePlan();if(enablePreview)StartPreview();
    }
    protected override void Dispose(bool disposing) {
        if(disposing&&!released) {
            closing=true;released=true;
            viewportShortcuts?.Dispose();viewportShortcuts=null;
            try{preview?.Dispose();}catch(System.Runtime.InteropServices.COMException error){Log.Error(error);}finally{
                preview=null;DockView?.Dispose();DockView=null;detachedLayout?.Dispose();detachedLayout=null;hints.Dispose();foreach(var img in ownedImages)img.Dispose();
            }
        }
        base.Dispose(disposing);
    }
    void StyleSelection(){
        foreach(var b in styleButtons){bool selected=b.Tag is ReliefStyle style&&style==selectedStyle;b.BackColor=selected?Color.FromArgb(220,242,251):Surface;b.FlatAppearance.BorderColor=selected?Accent:Surface;}
        bool enabled=selectedStyle==ReliefStyle.SideSemicircle&&(!session.Joints||dogs.Checked);
        autoDirection.Enabled=enabled;autoDirection.BackColor=session.Options.AutoSide?Color.FromArgb(220,242,251):Surface;autoDirection.FlatAppearance.BorderColor=session.Options.AutoSide?Accent:Surface;
        foreach(var b in directionButtons){b.Enabled=enabled;bool selected=!session.Options.AutoSide&&b.Tag is bool reverse&&reverse==session.Options.SideReverse;b.BackColor=selected?Color.FromArgb(220,242,251):Surface;b.FlatAppearance.BorderColor=selected?Accent:Surface;}
        flipOne.Enabled=enabled&&session.HasPreview;if(!flipOne.Enabled)flipOne.Checked=false;
    }
    void TogglePicking(BoardPickingMode mode){
        var next=pickingMode==mode?BoardPickingMode.None:mode;
        if(next!=BoardPickingMode.None)flipOne.Checked=false;
        SetPickingMode(next);
    }
    void SetPickingMode(BoardPickingMode mode){
        pickingMode=mode;
        if(preview!=null)preview.PickingMode=mode;
        SyncBoards();DockView?.Refresh();
    }
    void SyncBoards(){
        int anchorCount=session.Joints?session.JointAnchorCount:0;
        void DisplayPicker(Button button,BoardPickingMode mode,int count){
            bool active=pickingMode==mode;
            button.Text=(active?"↖  选择中 · ":"↖  已选 ")+count+" 块";
            MarkActive(button,active);
        }
        if(session.Joints){
            DisplayPicker(anchorSelect,BoardPickingMode.JointAnchor,anchorCount);
            DisplayPicker(insertSelect,BoardPickingMode.JointInserts,session.Plates.Count-anchorCount);
        }else DisplayPicker(boardSelect,BoardPickingMode.Boards,session.Plates.Count);
        MarkActive(editPreview,session.HasPreview&&pickingMode==BoardPickingMode.None);
    }
    static void MarkActive(Button button,bool active){
        button.BackColor=active?Color.FromArgb(220,242,251):Color.White;
        button.FlatAppearance.BorderColor=active?Accent:Color.FromArgb(178,178,178);
    }
    static Label Note(string text)=>new(){Text=text,AutoSize=true,Dock=DockStyle.Top,MaximumSize=new Size(330,0),ForeColor=Color.FromArgb(100,100,100),Margin=new Padding(0,2,0,2)};
    static ParameterGrid Fields()=>new();
    void Field(ParameterGrid grid,string label,Control control,string? hint=null,string? unit=null) {
        grid.AddField(label,control,unit);
        if(hint==null)return;
        void Hint(Control item){hints.SetToolTip(item,hint);foreach(Control child in item.Controls)Hint(child);}
        Hint(control);
    }
    static void Span(TableLayoutPanel grid,Control control){int r=grid.RowCount++;grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));grid.Controls.Add(control,0,r);grid.SetColumnSpan(control,grid.ColumnCount);}
    static NumericUpDown Number(string name,decimal min,decimal max,decimal value,int decimals=2)=>new(){Name=name,Minimum=min,Maximum=max,Value=value,DecimalPlaces=decimals,Increment=decimals==0?1:0.1m,Dock=DockStyle.Fill,BorderStyle=BorderStyle.FixedSingle};
    void Changed(object? sender,EventArgs args){if(ready)InvalidatePlan();}
    void InvalidatePlan(bool updateDisplay=true){
        bool hadPreview=session.HasPreview;
        session.InvalidatePreview();
        UpdateStatus();
        if(updateDisplay&&hadPreview)preview?.UpdateDisplay();
    }
    protected override bool ProcessCmdKey(ref Message message,Keys keyData) {
        const long previouslyDown=1L<<30;
        return (ActiveControl is not (NumericUpDown or TextBoxBase)
                &&HandleShortcut(keyData,(message.LParam.ToInt64()&previouslyDown)!=0))
            ||base.ProcessCmdKey(ref message,keyData);
    }
    bool HandleShortcut(Keys key,bool repeated) {
        if(!ready||closing||(!docked&&!Visible)||!session.RequiresJointRoles||DockView?.IsEditingNumber==true)return false;
        Action? action;
        if(key==Keys.Tab&&pickingMode==BoardPickingMode.JointAnchor&&session.JointAnchorCount>0) {
            action=()=>{SetPickingMode(BoardPickingMode.JointInserts);UpdateStatus();};
        }else if(key==Keys.Enter) {
            action=session.HasPreview
                ?(applyNext.Enabled?()=>ActivateControl(applyNext):null)
                :(previewButton.Enabled?()=>ActivateControl(previewButton):null);
        }
        else return false;

        if(!repeated&&action!=null) {
            // Leave the native message callback before starting preview or replacing
            // the current Inventor interaction during commit.
            var batch=session;
            void Run(){if(!closing&&(docked||Visible)&&ReferenceEquals(batch,session))action();}
            if(DockView!=null)DockView.Root.Dispatcher.BeginInvoke((Action)Run);else BeginInvoke((Action)Run);
        }
        return true;
    }
    void StartPreview(){
        try{
            preview=new Preview(session);
            preview.Changed+=UpdateStatus;
            preview.TargetsChanged+=()=>InvalidatePlan(updateDisplay:false);
            preview.Failed+=PreviewFailed;
            if(pickingMode==BoardPickingMode.None)preview.UpdateDisplay();
            else preview.PickingMode=pickingMode;
            preview.FlippingDirection=flipOne.Checked;
            preview.Terminated+=()=>{if(!closing)Close();};
        }catch(Exception e){
            var failed=preview;preview=null;
            try{failed?.Dispose();}catch(Exception cleanup){Log.Error(cleanup);}
            ShowError("无法启动模型点选："+e.Message);Log.Error(e);return;
        }
        if(preview!=null&&session.RequiresJointRoles&&viewportShortcuts==null) {
            try {
                if(session.App.ActiveView is {} view)viewportShortcuts=ViewportShortcuts.Attach(new IntPtr(view.HWND),HandleShortcut);
            }catch(Exception e){Log.Error(e);}
        }
    }
    void ShowError(string message){apply.Enabled=applyNext.Enabled=false;status.ForeColor=Color.Firebrick;status.Text=message;DockView?.Refresh();}
    void PreviewFailed(string message){
        InvalidatePlan(updateDisplay:false);
        ShowError(message);
        try{preview?.Clear();}catch(Exception cleanup){Log.Error(cleanup);}
    }
    void ReadOptions(){var o=session.Options;o.Diameter=(double)diameter.Value;o.Extra=(double)extra.Value;o.MinWall=(double)wall.Value;o.Style=selectedStyle;o.Count=(int)count.Value;o.UseMaxSegmentLength=byLength.Checked;o.MaxSegmentLength=(double)maxLength.Value;o.Margin=(double)margin.Value;o.Clearance=(double)clearance.Value;o.WithDogBones=dogs.Checked;o.Swap=swap.Checked;}
    void OfferRepair(StockRepair? repair) {
        repairStock.Tag=repair;repairStock.Visible=repair!=null;
        if(repair==null)return;
        repairStock.Text=$"保留{repair.Keep}，移除{repair.Remove}并预览";
        hints.SetToolTip(repairStock,$"提交时移除整个{repair.Remove}，包括其未重合的 {repair.OutsideMm3:F2} mm³ 材料。可随榫卯一起撤销。");
    }
    bool RefreshPlan() {
        try{
            ReadOptions();
            flipOne.Checked=false;
            session.Refresh();
            if(pickingMode!=BoardPickingMode.None)SetPickingMode(BoardPickingMode.None);
            else preview?.UpdateDisplay();
            UpdateStatus();return true;
        }
        catch(StockRepairException e){
            PreviewFailed(e.Message);OfferRepair(e.Repair);DockView?.Refresh();return false;
        }catch(Exception e){
            Log.Error(e);PreviewFailed(e.Message);
            return false;
        }
    }
    void UpdateStatus(){UpdateFormStatus();DockView?.Refresh();}
    void UpdateFormStatus(){
        bool hasPreview=session.HasPreview;
        OfferRepair(hasPreview?session.Plan.RepairChoices.FirstOrDefault():null);
        int anchorCount=session.RequiresJointRoles?session.JointAnchorCount:0;
        string? missingInput=session.RequiresJointRoles&&anchorCount==0?"请选择至少一块被插板。"
            :session.RequiresJointRoles&&anchorCount==session.Plates.Count?"请选择至少一块插板。"
            :session.Plates.Count==0?"请选择要加工的板件。":null;
        SyncBoards();StyleSelection();
        editPreview.Enabled=hasPreview;
        previewButton.Enabled=missingInput==null;
        if(!hasPreview){
            apply.Enabled=applyNext.Enabled=false;safeSemicircles.Visible=false;
            problems.Items.Clear();problems.Visible=false;
            status.ForeColor=ForeColor;
            status.Text=missingInput??(session.RequiresJointRoles?"设置完成后，按 Enter 预览。":"设置完成后，点击“预览”。");
            if(session.RequiresJointRoles&&pickingMode==BoardPickingMode.JointAnchor&&anchorCount>0)
                status.Text+="\nTab 切换到插板选择。";
            return;
        }
        var active=session.Plan.Candidates.Where(c=>session.State.Enabled(c.Id)).ToList();int invalid=active.Count(c=>c.Invalid!=null);
        safeSemicircles.Visible=invalid>0&&selectedStyle==ReliefStyle.Bisector;
        var joints=session.Plan.JointPreviews.Select(r=>r.JointId).Distinct().ToList();
        bool unverifiedClearance=session.Plan.FailedThirdPlateChecks.Count>0;
        bool interference=session.Plan.InterferenceFailures.Count>0;
        status.Text=$"启用 {active.Count} 处水口；{joints.Count(id=>!session.Options.ExcludedJoints.Contains(id))} 组榫卯。"+(invalid>0?$"\n{invalid} 处需排除或调整参数。":"");
        if(unverifiedClearance)status.Text+="\n部分横板避让无法验证，请检查预览后决定是否继续。";
        if(interference)status.Text+="\n板件几何检查未通过，已禁止提交。";
        foreach(var r in session.Plan.StockRemovals)
            status.Text+=$"\n提交时保留{r.Keep}、移除整个{r.Remove}（未重合材料 {r.OutsideMm3:F2} mm³）。";
        problems.Items.Clear();
        foreach(var c in active.Where(c=>c.Invalid!=null))
            problems.Items.Add(c.Plate.Body.Name+"："+c.Invalid);
        foreach(var message in session.Plan.FailedThirdPlateChecks.Select(x=>x.Message).Distinct())
            problems.Items.Add(message);
        foreach(var message in session.Plan.InterferenceFailures.Distinct())
            problems.Items.Add(message);
        foreach(var note in session.Plan.Notes.Distinct().Where(IsActionableNote))
            problems.Items.Add(note);
        problems.Visible=problems.Items.Count>0;
        status.ForeColor=invalid>0||unverifiedClearance||interference?Color.Firebrick:Color.FromArgb(65,65,65);
        apply.Enabled=applyNext.Enabled=invalid==0&&!interference&&(active.Count>0||session.Plan.Rectangles.Count>0);
        if(session.RequiresJointRoles&&applyNext.Enabled)status.Text+="\nEnter 提交并开始下一批。";
    }
    static bool IsActionableNote(string note)=>note.Contains("连接带有空洞或根部不连续",StringComparison.Ordinal)
        ||note.Contains("未找到连续的实体接触段",StringComparison.Ordinal)
        ||note.Contains("该接触段根部不连续",StringComparison.Ordinal)
        ||note.Contains("净壁厚",StringComparison.Ordinal)
        ||note.Contains("隔梁过窄",StringComparison.Ordinal)
        ||note.Contains("接触段被横板或对侧榫眼占用",StringComparison.Ordinal)
        ||note.Contains("占用部分接缝",StringComparison.Ordinal)
        ||note.Contains("剩余接缝（",StringComparison.Ordinal)
        ||note.Contains("斜交接缝",StringComparison.Ordinal)||note.Contains("斜交处",StringComparison.Ordinal)
        ||note.Contains("从当前板端量起",StringComparison.Ordinal)
        ||note.Contains("已沿接缝错开对侧榫眼",StringComparison.Ordinal)
        ||note.Contains("横板旁",StringComparison.Ordinal)
        ||note.Contains("插板原有台阶",StringComparison.Ordinal)
        ||note.Contains("两端预留采用至少",StringComparison.Ordinal)
        ||note.Contains("整条接缝长",StringComparison.Ordinal)
        ||note.Contains("已修齐榫头之外仍重叠的插板边缘",StringComparison.Ordinal)
        ||note.Contains("已修齐插板",StringComparison.Ordinal)
        ||note.Contains("为保留最小榫宽及隔梁",StringComparison.Ordinal)
        ||note.Contains("近边窄悬挑",StringComparison.Ordinal);
    void Commit(bool next){
        if(!session.HasPreview||!apply.Enabled)return;
        try {
            preview?.Dispose();preview=null;
            FeatureWriter.Commit(session);
        }catch(Exception e) {
            Log.Error(e);InvalidatePlan();ShowError(e.Message);
            if(!docked)MessageBox.Show(this,e.Message,"生成失败",MessageBoxButtons.OK,MessageBoxIcon.Warning);
            if(enablePreview)StartPreview();
            return;
        }
        if(!next){closing=true;Close();return;}
        session=CommandSessions.NextBatch(session);
        if(Text.StartsWith("编辑 · ",StringComparison.Ordinal))Text=Text["编辑 · ".Length..];
        anchorSelect.Enabled=insertSelect.Enabled=boardSelect.Enabled=true;
        pickingMode=session.Joints?BoardPickingMode.JointAnchor:BoardPickingMode.Boards;
        UpdateStatus();
        if(enablePreview)StartPreview();
    }
}
