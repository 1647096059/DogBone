using DogBone.Core;
using Inventor;
using Point=Inventor.Point;
using System.Runtime.InteropServices;
namespace DogBone.AddIn;

public enum BoardPickingMode { None, Boards, JointAnchor, JointInserts }

public sealed class Preview : IDisposable {
    readonly Session session;
    readonly InteractionEvents interaction;
    readonly MouseEvents mouse;
    readonly SelectEvents select;
    ClientGraphics? graphics;
    readonly HighlightSet boards;
    readonly HighlightSet anchor;
    BoardPickingMode pickingMode;
    bool SelectingBoards=>pickingMode!=BoardPickingMode.None;
    public BoardPickingMode PickingMode {
        get=>pickingMode;
        set {
            pickingMode=value;
            hovered=null;hot=null;
            select.ResetSelections();select.ClearSelectionFilter();
            select.AddSelectionFilter(SelectingBoards?SelectionFilterEnum.kPartBodyFilter:SelectionFilterEnum.kPartEdgeFilter);
            // Face-priority clicks in a part and face proxies in an assembly both identify a body.
            if(SelectingBoards)select.AddSelectionFilter(SelectionFilterEnum.kPartFaceFilter);
            UpdateDisplay();
        }
    }
    public bool FlippingDirection {get;set;}
    object? hovered;
    string? hot;
    bool stopping;
    public event Action? Changed;
    public event Action? TargetsChanged;
    public event Action<string>? Failed;
    public event Action? Terminated;
    public Preview(Session session) {
        this.session=session;interaction=session.App.CommandManager.CreateInteractionEvents();
        boards=session.Root.CreateHighlightSet();boards.Color=session.App.TransientObjects.CreateColor(36,132,235,0.32);
        anchor=session.Root.CreateHighlightSet();anchor.Color=session.App.TransientObjects.CreateColor(40,177,87,0.32);
        interaction.SelectionActive=true;
        mouse=interaction.MouseEvents;select=interaction.SelectEvents;
        select.AddSelectionFilter(SelectionFilterEnum.kPartEdgeFilter);
        select.MouseMoveEnabled=false;
        mouse.MouseMoveEnabled=false;mouse.OnMouseClick+=Click;mouse.OnMouseMove+=Move;
        select.SingleSelectEnabled=true;select.WindowSelectEnabled=false;
        select.OnSelect+=Select;select.OnPreSelect+=PreSelect;select.OnStopPreSelect+=StopPreSelect;
        interaction.OnTerminate+=Terminate;interaction.Start();
        graphics=interaction.InteractionGraphics.PreviewClientGraphics;
    }
    void PreSelect(ref object entity,out bool highlight,ref ObjectCollection more,SelectionDeviceEnum device,Point point,Point2d view,Inventor.View window) {
        hovered=null;highlight=false;
        if(SelectingBoards) {
            try {
                var body=Targets.PickBody(session.Root,entity);
                if(body==null)return;
                entity=body;
            }catch(COMException){return;}
            highlight=true;
        }else if(session.HasPreview&&entity is Edge or EdgeProxy) {
            hovered=entity;highlight=true;
        }
    }
    void StopPreSelect(Point model,Point2d point,Inventor.View view)=>hovered=null;
    void Select(ObjectsEnumerator entities,SelectionDeviceEnum device,Point model,Point2d point,Inventor.View view) {
        if(!SelectingBoards)return;
        try{
            // Materialize before ResetSelections invalidates Inventor's live selection collection.
            var entity=entities.Cast<object>().LastOrDefault();select.ResetSelections();
            bool ctrl=(Control.ModifierKeys&Keys.Control)!=0;
            SelectTarget(entity,ctrl);
        }
        catch(Exception e){Log.Error(e);Failed?.Invoke(e.Message);}
    }
    void SelectTarget(object? entity,bool ctrl) {
        if(entity==null)return;
        if(!SelectingBoards)return;
        try {
            if(pickingMode==BoardPickingMode.JointAnchor){if(!session.PickJointAnchor(entity,ctrl))return;}
            else if(pickingMode==BoardPickingMode.JointInserts){if(!session.PickJointInsert(entity,ctrl))return;}
            else session.ToggleTargets(entity);
        }catch(ArgumentException e) {
            Log.Error(e);
            try{interaction.StatusBarText=e.Message;}catch(COMException statusError){Log.Error(statusError);}
            return;
        }
        TargetsChanged?.Invoke();
        UpdateDisplay();
    }
    Candidate? Hit(Point2d point,Inventor.View view) {
        if(!session.HasPreview||session.Plan.Candidates.Count==0)return null;
        if(view?.Camera is not {} camera)return null;
        bool perspective=camera.Perspective;var cursor=new Pixel(point.X,point.Y);
        return session.Plan.Candidates.Select(c=> {
            var relief=c.Relief??c.Attempted;
            double distance=new[]{c.Plate.Bottom,c.Plate.Top}.Min(z=> {
                double cornerDistance=Distance(Screen(c.Plate,c.Corner.Point,z,camera),cursor);
                if(relief==null)return cornerDistance;
                var center=Screen(c.Plate,relief.Center,z,camera);
                var x=perspective?default:Screen(c.Plate,relief.Center+new V2(relief.Radius,0),z,camera);
                var y=perspective?default:Screen(c.Plate,relief.Center+new V2(0,relief.Radius),z,camera);
                // Orthographic projection is affine: project two axes once, then sample
                // the screen ellipse locally instead of making 64 COM calls per circle.
                var circle=Enumerable.Range(0,32).Select(i=> {
                    double cos=Math.Cos(i*Math.PI/16),sin=Math.Sin(i*Math.PI/16);
                    return perspective?Screen(c.Plate,relief.Center+new V2(cos,sin)*relief.Radius,z,camera)
                        :new Pixel(center.X+(x.X-center.X)*cos+(y.X-center.X)*sin,center.Y+(x.Y-center.Y)*cos+(y.Y-center.Y)*sin);
                }).ToArray();
                return Math.Min(Math.Min(Distance(center,cursor),cornerDistance),
                    Enumerable.Range(0,circle.Length).Min(i=>EdgeDistance(cursor,circle[i],circle[(i+1)%circle.Length])));
            });
            return new{Candidate=c,Distance=distance};
        }).Where(x=>x.Distance<12).OrderBy(x=>x.Distance).FirstOrDefault()?.Candidate;
    }
    readonly record struct Pixel(double X,double Y) {
        public bool IsFinite=>double.IsFinite(X)&&double.IsFinite(Y);
    }
    Pixel Screen(Plate plate,V2 p,double z,Camera camera) {
        try {
            var point=camera.ModelToViewSpace(Coordinates.Point(session.App,Coordinates.World(session.App,plate,plate.Frame.World(p,z))));
            return new(point.X,point.Y);
        }catch(Exception){
            // A transient projection failure makes this point unavailable for hit testing.
            return new(double.NaN,double.NaN);
        }
    }
    static double Distance(Pixel a,Pixel b)=>a.IsFinite&&b.IsFinite
        ?Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2)):double.MaxValue;
    static double EdgeDistance(Pixel p,Pixel a,Pixel b) {
        if(!p.IsFinite||!a.IsFinite||!b.IsFinite)return double.MaxValue;
        double x=b.X-a.X,y=b.Y-a.Y,length=x*x+y*y;
        double t=length<1e-8?0:Math.Clamp(((p.X-a.X)*x+(p.Y-a.Y)*y)/length,0,1);
        return Math.Sqrt(Math.Pow(p.X-a.X-t*x,2)+Math.Pow(p.Y-a.Y-t*y,2));
    }
    RectCut? HitJoint(Point2d point,Inventor.View view) {
      if(!session.HasPreview||session.Plan.JointPreviews.Count==0)return null;
      if(view?.Camera is not {} camera)return null;
      var cursor=new Pixel(point.X,point.Y);
      return session.Plan.JointPreviews.Select(op=> {
        double distance=new[]{op.Plate.Bottom,op.Plate.Top}.Min(z=> {
            var vertices=op.Points.Select(p=>Screen(op.Plate,p,z,camera)).ToArray();
            var center=op.Points.Aggregate(default(V2),(sum,p)=>sum+p)*0.25;
            return Math.Min(Distance(cursor,Screen(op.Plate,center,z,camera)),Enumerable.Range(0,4).Min(i=>EdgeDistance(cursor,vertices[i],vertices[(i+1)%4])));
        });
        return new{Operation=op,Distance=distance};
      }).Where(x=>x.Distance<10).OrderBy(x=>x.Distance).FirstOrDefault()?.Operation;
    }
    void Move(MouseButtonEnum button,ShiftStateEnum shift,Point model,Point2d point,Inventor.View view) {
        try {
            var id=Hit(point,view)?.Id??(FlippingDirection?null:HitJoint(point,view)?.JointId);
            if(hot==id)return;
            hot=id;Draw();
        }catch(Exception e){
            hot=null;
            Log.Error(e);
        }
    }
    void Click(MouseButtonEnum button,ShiftStateEnum shift,Point model,Point2d point,Inventor.View view) {
        if(button!=MouseButtonEnum.kLeftMouseButton||SelectingBoards||!session.HasPreview)return;
        try {
            if(FlippingDirection){var hit=Hit(point,view);if(hit!=null){session.FlipDirection(hit.Id);Draw();Changed?.Invoke();}return;}
            bool ctrl=(Control.ModifierKeys&Keys.Control)!=0||((int)shift&(int)ShiftStateEnum.kShiftStateCtrl)!=0;
            var c=Hit(point,view);
            if(c!=null)session.ToggleRelief(c,ctrl);
            else if(HitJoint(point,view) is {} joint)session.ToggleJoint(joint.JointId,ctrl);
            else {
                c=ManualPicking.Try(session,hovered,Coordinates.Mm(model));if(c==null)return;
                session.Add(c,ctrl);
            }
            Draw();Changed?.Invoke();
        }catch(Exception e){Log.Error(e);Failed?.Invoke(e.Message);}
    }
    public void Clear() {
        if(stopping)return;
        hovered=null;hot=null;
        mouse.MouseMoveEnabled=false;
        boards.Clear();anchor.Clear();
        if(graphics!=null)while(graphics.Count>0)graphics[1].Delete();
        session.App.ActiveView?.Update();
    }
    internal void UpdateDisplay() {
        if(stopping)return;
        boards.Clear();anchor.Clear();
        if(SelectingBoards||!session.HasPreview) {
            foreach(var plate in session.Plates) {
                try {
                    object entity=plate.Body;
                    if(session.Root is AssemblyDocument assembly) {
                        var occurrence=Targets.FindOccurrence(assembly,plate.Instance,plate.Document.InternalName);
                        if(occurrence==null)continue;
                        entity=Targets.ProxyFor(occurrence,plate.Body);
                    }
                    (session.Joints&&session.IsJointAnchor(plate)?anchor:boards).AddItem(entity);
                }catch(Exception e){Log.Error(e);}
            }
        }
        Draw();
    }
    public void Draw() {
        if(graphics==null||stopping)return;
        while(graphics.Count>0)graphics[1].Delete();
        bool showPreview=session.HasPreview&&!SelectingBoards;
        mouse.MouseMoveEnabled=showPreview&&(session.Plan.Candidates.Count>0||session.Plan.JointPreviews.Count>0);
        var app=session.App;
        if(!showPreview){hot=null;app.ActiveView.Update();return;}
        int id=1;
        void Curve(Plate plate,object curve,byte r,byte g,byte b,double width=2) {
            var node=graphics.AddNode(id++);if(plate.Placement!=null)node.Transformation=plate.Placement;
            node.Selectable=false;var line=node.AddCurveGraphics(curve);line.Color=app.TransientObjects.CreateColor(r,g,b);line.LineWeight=width;line.BurnThrough=true;
        }
        foreach(var op in session.Plan.JointPreviews.Concat(session.Plan.Rectangles.Where(r=>r.JointId.Length==0))) {
            bool on=!session.Options.ExcludedJoints.Contains(op.JointId),active=hot==op.JointId&&op.JointId.Length>0;
            byte r=active?(byte)255:!on?(byte)145:op.Join?(byte)30:(byte)240;
            byte g=active?(byte)215:!on?(byte)145:op.Join?(byte)140:(byte)155;
            byte b=active?(byte)30:!on?(byte)145:op.Join?(byte)245:(byte)25;
            for(int i=0;i<4;i++)for(int side=0;side<2;side++) {
                double z=side==0?op.Plate.Bottom:op.Plate.Top;
                Curve(op.Plate,app.TransientGeometry.CreateLineSegment(Coordinates.Point(app,op.Plate.Frame.World(op.Points[i],z)),Coordinates.Point(app,op.Plate.Frame.World(op.Points[(i+1)%4],z))),r,g,b,active?4:2);
            }
            if(op.JointId.Length>0)foreach(double z in new[]{op.Plate.Bottom,op.Plate.Top}) {
                var center=op.Points.Aggregate(default(V2),(sum,p)=>sum+p)*0.25;
                foreach(var axis in new[]{new V2(1,0),new V2(0,1)})
                    Curve(op.Plate,app.TransientGeometry.CreateLineSegment(Coordinates.Point(app,op.Plate.Frame.World(center-axis,z)),Coordinates.Point(app,op.Plate.Frame.World(center+axis,z))),r,g,b,active?4:2);
            }
        }
        foreach(var c in session.Plan.Candidates) {
            bool on=session.State.Enabled(c.Id);byte r=!on?(byte)145:c.Invalid!=null?(byte)235:(byte)30,g=!on?(byte)145:c.Invalid!=null?(byte)55:(byte)210,b=!on?(byte)145:c.Invalid!=null?(byte)55:(byte)95;
            if(hot==c.Id){r=255;g=215;b=30;}
            var shape=c.Relief??c.Attempted;
            foreach(double z in new[]{c.Plate.Bottom,c.Plate.Top}) {
                if(shape==null) {
                    var corner=c.Corner.Point;
                    foreach(var axis in new[]{new V2(0.75,0.75),new V2(0.75,-0.75)})
                        Curve(c.Plate,app.TransientGeometry.CreateLineSegment(Coordinates.Point(app,c.Plate.Frame.World(corner-axis,z)),Coordinates.Point(app,c.Plate.Frame.World(corner+axis,z))),r,g,b,hot==c.Id?4:2);
                    continue;
                }
                var center=shape.Center;double radius=shape.Radius;
                Curve(c.Plate,app.TransientGeometry.CreateCircle(Coordinates.Point(app,c.Plate.Frame.World(center,z)),Coordinates.Unit(app,c.Plate.Frame.N),radius/10),r,g,b,hot==c.Id?4:2);
                if(session.Options.Style==ReliefStyle.SideSemicircle) {
                    var tip=c.Corner.Point+(center-c.Corner.Point)*2;
                    Curve(c.Plate,app.TransientGeometry.CreateLineSegment(Coordinates.Point(app,c.Plate.Frame.World(c.Corner.Point,z)),Coordinates.Point(app,c.Plate.Frame.World(tip,z))),r,g,b);
                }
            }
        }
        app.ActiveView.Update();
    }
    void Terminate(){if(!stopping)Terminated?.Invoke();}
    public void Dispose() {
        if(stopping)return;stopping=true;
        mouse.MouseMoveEnabled=false;
        select.MouseMoveEnabled=false;
        interaction.SelectionActive=false;
        mouse.OnMouseClick-=Click;mouse.OnMouseMove-=Move;select.OnSelect-=Select;select.OnPreSelect-=PreSelect;select.OnStopPreSelect-=StopPreSelect;interaction.OnTerminate-=Terminate;
        try {
            try{boards.Delete();}catch(Exception e){Log.Error(e);}
            try{anchor.Delete();}catch(Exception e){Log.Error(e);}
        } finally {
            try{interaction.Stop();session.App.ActiveView?.Update();}
            finally{
                ReleaseCom(boards);
                ReleaseCom(anchor);
                ReleaseCom(mouse);
                ReleaseCom(select);
                ReleaseCom(interaction);
            }
        }
    }
    static void ReleaseCom(object value) {
        if(Marshal.IsComObject(value))Marshal.FinalReleaseComObject(value);
    }
}

