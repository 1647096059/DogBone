using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

public sealed class Session {
    public required IApp App {get;init;}
    public required Document Root {get;init;}
    public required List<Plate> Plates {get;init;}
    public bool Joints {get;set;}
    internal bool RequiresJointRoles {get;init;}
    public string Notice {get;set;}="";
    public Options Options {get;set;}=new();
    public SelectionState State {get;set;}=new();
    public Plan Plan {get;private set;}=new();
    internal bool HasPreview {get;private set;}
    public Dictionary<string,Candidate> Manual {get;}=[];
    public List<ClientFeature> Editing {get;init;}=[];
    internal List<StockRepair> StagedRepairs {get;}=[];
    public string Batch {get;init;}=Guid.NewGuid().ToString();
    List<Plate>? known;
    public IReadOnlyList<Plate> KnownPlates=>known??=Plates.ToList();
    public bool IsSelected(Plate plate)=>Plates.Any(p=>p.Id==plate.Id&&p.Instance==plate.Instance);
    public static string PlateKey(Plate plate)=>plate.Id+"@"+plate.Instance;
    public Plate? JointAnchor=>Plates.FirstOrDefault(IsJointAnchor);
    internal bool IsJointAnchor(Plate plate)=>Options.IsJointAnchor(PlateKey(plate));
    internal int JointAnchorCount=>Plates.Count(IsJointAnchor);
    public void EnsureJointAnchor() {
        if(Options.JointAnchorKey!=null&&!Plates.Any(p=>PlateKey(p)==Options.JointAnchorKey))Options.JointAnchorKey=null;
        Options.JointAnchorKeys.IntersectWith(Plates.Select(PlateKey));
    }
    public void SetSelected(Plate plate,bool selected) {
        if(Editing.Count>0)throw new ArgumentException("编辑已有操作时保留原板件；更换板件请新建操作。");
        _=KnownPlates;
        if(selected!=IsSelected(plate))StagedRepairs.Clear();
        if(selected&&!IsSelected(plate)) {
            var existing=known!.FirstOrDefault(p=>p.Id==plate.Id&&p.Instance==plate.Instance);
            if(existing==null){known!.Add(plate);existing=plate;}
            Plates.Add(existing);
        }else if(!selected)Plates.RemoveAll(p=>p.Id==plate.Id&&p.Instance==plate.Instance);
        EnsureJointAnchor();
    }
    public void ToggleTargets(object? entity) {
        if(entity==null)return;
        var targets=Targets.Find(Root,entity);
        if(RequiresJointRoles)targets.RemoveAll(IsJointAnchor);
        bool selected=targets.Any(p=>!IsSelected(p));
        foreach(var p in targets)SetSelected(p,selected);
    }
    internal bool PickJointInsert(object entity,bool ctrl) {
        var targets=Targets.Find(Root,entity);
        if(targets.Count==0)return false;
        if(targets.Count>1)throw new ArgumentException("请在模型中点选一个插板实体。");
        var target=targets[0];
        if(IsJointAnchor(target))return false;
        bool selected=IsSelected(target);
        if(selected&&!ctrl)return false;
        SetSelected(target,!selected);
        return true;
    }
    internal bool PickJointAnchor(object entity,bool ctrl) {
        var targets=Targets.Find(Root,entity);
        if(targets.Count==0)return false;
        if(targets.Count>1)throw new ArgumentException("请在模型中点选一个被插板实体。");
        var target=targets[0];
        var key=PlateKey(target);
        if(IsJointAnchor(target)) {
            if(!ctrl)return false;
            SetSelected(target,false);
            return true;
        }
        SetSelected(target,true);
        Options.JointAnchorKeys.Add(key);
        return true;
    }
    public void FlipDirection(string id) {
        var c=Plan.Candidates.FirstOrDefault(c=>c.Id==id);
        if(Options.Style!=ReliefStyle.SideSemicircle||c==null||(c.Relief??c.Attempted) is not {} shape)return;
        var direction=(shape.Center-c.Corner.Point).Unit;
        bool reverse=direction.Dot(c.Corner.B)>0.9999;
        Options.SideOverrides[id]=!reverse;Refresh();
    }
    public void ValidateTargets() {
        ValidateTargets(readPending:false);
    }
    void ValidateTargets(bool readPending) {
        if(App.ActiveDocument?.InternalName!=Root.InternalName)throw new ArgumentException("活动文档已切换，请回到原文档后重试。");
        foreach(var p in Plates) {
            var body=p.Document.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().SingleOrDefault(b=>b.Name==p.BodyName);
            if(body==null||(!p.NeedsReading&&History.Fingerprint(body)!=p.InputFingerprint))throw new ArgumentException("预览期间板件已改变，请取消并重新选择："+p.BodyName);
            if(p.NeedsReading&&!readPending)throw new ArgumentException("请先预览选定的板件。");
            p.Body=body;
            if(Root is AssemblyDocument assembly) {
                var occurrence=Targets.FindOccurrence(assembly,p.Instance,p.Document.InternalName);
                if(occurrence==null)
                    throw new ArgumentException("原零件实例已改变，请取消命令后重新选择。 "+p.Instance);
                var actual=History.MatrixData(Targets.Placement(occurrence));var expected=History.MatrixData(p.Placement);
                if(expected==null||actual==null||actual.Zip(expected).Any(v=>Math.Abs(v.First-v.Second)>1e-8))throw new ArgumentException("板件装配位置已改变，请重新选择："+p.Instance);
            }
        }
        if(!readPending||!Plates.Any(p=>p.NeedsReading))return;
        var prepared=Plates.Select(p=>p.NeedsReading?Targets.ReadPlate(App,p):p).ToList();
        if(known!=null){
            var byKey=prepared.ToDictionary(PlateKey);
            for(int i=0;i<known.Count;i++)
                if(byKey.TryGetValue(PlateKey(known[i]),out var plate))known[i]=plate;
        }
        Plates.Clear();
        Plates.AddRange(prepared);
    }
    internal void InvalidatePreview() {
        HasPreview=false;
        Plan=new Plan();
    }
    public void Refresh() {
        InvalidatePreview();
        EnsureJointAnchor();
        int anchorCount=RequiresJointRoles?JointAnchorCount:0;
        if(Plates.Count==0||(RequiresJointRoles&&(anchorCount==0||anchorCount==Plates.Count))){State.Refresh([]);return;}
        ValidateTargets(readPending:true);
        if(StagedRepairs.Count>0) {
            var doc=Root as PartDocument??throw new ArgumentException("请在多实体零件中处理重叠板。");
            foreach(var r in StagedRepairs) {
                if(Plates.Any(p=>p.BodyName==r.Remove))throw new ArgumentException("要移除的实体已被选为连接板。");
                r.Validate(doc);
            }
        }
        ReviewCandidates(SolidOps.Build(App,Plates,Options,Joints,Root,StagedRepairs));
    }
    internal void ReviewCandidates(Plan plan) {
        Plan=plan;
        var automaticIds=Plan.Candidates.Select(c=>c.Id).ToHashSet();
        var manual=Manual.Values.Where(c=>IsSelected(c.Plate)).ToList();
        foreach(var c in manual) {
            if(Plan.Candidates.Any(x=>x.Id==c.Id))continue;
            Plan.Candidates.Add(PlateReader.Validate(c.Plate,c.Corner,Options));
        }
        State.Refresh(automaticIds,manual.Select(c=>c.Id));
        var enabled=Plan.Candidates.Where(c=>State.Enabled(c.Id)&&c.Relief!=null).ToList();
        var lostFaces=new HashSet<string>();
        foreach(var group in enabled.GroupBy(c=>c.Plate.Id)) {
            var circles=group.ToList();
            foreach(var c in circles)
                foreach(var wall in new[]{(Ray:c.Corner.A,Span:c.Corner.SpanA),(Ray:c.Corner.B,Span:c.Corner.SpanB)}) {
                    var start=c.Corner.Point;var end=start+wall.Ray*wall.Span;
                    double requiredWall=Options.Style==ReliefStyle.Bisector?Options.MinWall*2:Options.MinWall;
                    double required=Math.Min(wall.Span,Math.Max(0.005,requiredWall));
                    if(Geometry.RemainingWallLength(start,end,circles.Select(x=>x.Relief!))+1e-6>=required)continue;
                    foreach(var cut in circles)
                        if(Geometry.RemainingWallLength(start,end,[cut.Relief!])<wall.Span-1e-6)lostFaces.Add(cut.Id);
                }
        }
        var conflicts=new HashSet<string>();
        for(int i=0;i<enabled.Count;i++)for(int j=i+1;j<enabled.Count;j++) {
            var a=enabled[i];var b=enabled[j];
            if(a.Plate.Id==b.Plate.Id&&a.Id!=b.Id&&(a.Relief!.Center-b.Relief!.Center).Length<a.Relief.Radius+b.Relief.Radius+Options.MinWall&&!SameOpeningWall(a.Corner,b.Corner)) {
                conflicts.Add(a.Id);conflicts.Add(b.Id);
            }
        }
        Plan.Candidates=Plan.Candidates.Select(c=>lostFaces.Contains(c.Id)?c with{Invalid="水口会切掉榫卯定位面，保留长度不足。请换半圆方向、减小刀具或排除该位置。",Relief=null}
            :conflicts.Contains(c.Id)?c with{Invalid="相邻避空重叠或间隔过小，请排除其中一个或调整刀具。",Relief=null}:c).ToList();
        if(Joints)
            Plan.InterferenceFailures.AddRange(SolidOps.InterferenceMessages(App,Plates,true,
                Plan.Candidates.Where(c=>State.Enabled(c.Id)),Options.UseWholeTabSeam));
        HasPreview=true;
    }
    static bool SameOpeningWall(Corner a,Corner b) {
        var delta=b.Point-a.Point;double length=delta.Length;if(length<1e-6)return false;
        var direction=delta.Unit;
        foreach(var x in new[]{(Ray:a.A,Other:a.B,Span:a.SpanA),(Ray:a.B,Other:a.A,Span:a.SpanB)})
            foreach(var y in new[]{(Ray:b.A,Other:b.B,Span:b.SpanA),(Ray:b.B,Other:b.A,Span:b.SpanB)})
                // Same-opening cuts are checked together for retained locating faces above.
                if(x.Ray.Dot(direction)>0.9999&&y.Ray.Dot(direction)<-0.9999&&x.Other.Dot(y.Other)>0.9999&&Math.Abs(x.Span-length)<0.01&&Math.Abs(y.Span-length)<0.01)return true;
        return false;
    }
    public void Add(Candidate c,bool ctrl) {
        Manual[c.Id]=c;State.Click(c.Id,ctrl);
        Refresh();
    }
    public void ToggleRelief(Candidate c,bool exclude=false) {
        State.Click(c.Id,exclude||State.Enabled(c.Id));Refresh();
    }
    public void ToggleJoint(string id,bool exclude=false) {
        if(!Plan.JointPreviews.Any(r=>r.JointId==id))return;
        if(exclude||!Options.ExcludedJoints.Remove(id))Options.ExcludedJoints.Add(id);
        Refresh();
    }
}
