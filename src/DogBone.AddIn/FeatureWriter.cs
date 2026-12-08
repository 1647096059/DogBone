using System.Runtime.InteropServices;
using System.Text.Json;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

public static class FeatureWriter {
    public const string ClientId="{3F2D8B19-41B9-4D91-A2E5-7AD99135D4B1}";
    internal const double ReliefProfileOverlap=0.02; // mm; turn tangent rectangle/circle contacts into a finite overlap
    internal static double ReliefProfileRadiusCm(Relief relief)=>(relief.Radius+ReliefProfileOverlap)/10;
    [ThreadStatic] static int? unfinishedTransactionId;
    public static void Commit(Session session) {
        var app=session.App;var root=session.Root;var state=session.State;var plan=session.Plan;
        session.ValidateTargets();
        var enabled=plan.Candidates.Where(c=>state.Enabled(c.Id)).DistinctBy(c=>c.Id).ToList();
        if(plan.Rectangles.Count==0&&enabled.Count==0)throw new ArgumentException("没有启用的有效位置。");
        if(enabled.Any(c=>c.Relief==null))throw new ArgumentException("包含无法生成的位置，请先排除或修改参数。");
        var changed=plan.Rectangles.Select(r=>r.Plate.Id).Concat(enabled.Select(c=>c.Plate.Id)).ToHashSet();
        var targets=session.Plates.Where(p=>changed.Contains(p.Id)).DistinctBy(p=>p.Id).ToList();
        var documentIds=targets.Select(p=>p.Document.InternalName).Distinct().Order().ToList();
        foreach(var p in targets)
            if(!((Document)p.Document).IsModifiable)throw new ArgumentException("目标零件不可编辑："+p.Document.DisplayName);
        // Inventor exports native bodies reliably; retain the native snapshot captured before preview.
        // During history editing the original snapshot must survive replacement of the old node.
        var snapshots=targets.ToDictionary(p=>p.Id,p=>p.BaselineSnapshot);
        var title=session.Joints?"自动榫卯":"狗骨头";
        var manager=app.TransactionManager;
        var parent=RecoverOwnStaleTransaction(manager);
        Transaction tx;
        try {
            tx=manager.StartGlobalTransaction((_Document)root,title)
                ??throw new InvalidOperationException("Inventor 未返回生成事务。");
        }catch(Exception failure) {
            string parentName=TransactionName(parent);
            throw new InvalidOperationException(
                "Inventor 未能启动生成事务。请先按 Esc 结束当前命令后重试。当前事务："+parentName,failure);
        }
        try {
            unfinishedTransactionId=tx.Id;
            foreach(var node in session.Editing)node.Delete(false,false,false);
            foreach(var p in session.Plates)p.Body=p.Document.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Single(b=>b.Name==p.BodyName);
            foreach(var dg in targets.GroupBy(p=>p.Document.InternalName)) {
                var doc=dg.First().Document;var def=doc.ComponentDefinition;
                // Keep the named stock correction upstream of the editable join, in the same undo transaction.
                foreach(var repair in plan.StockRemovals)repair.Apply(doc);
                int bodyCount=def.SurfaceBodies.Count;
                object? first=null,last=null;
                foreach(var p in dg) {
                    var rectangles=plan.Rectangles.Where(r=>r.Plate.Id==p.Id).DistinctBy(JointPlanner.Signature).ToList();
                    var features=WritePlateFeatures(app,def,p,rectangles,enabled.Where(c=>c.Plate.Id==p.Id).ToList());
                    first??=features.First;
                    if(features.Last!=null)last=features.Last;
                }
                if(first==null)continue;
                var cdef=def.Features.ClientFeatures.CreateDefinition(title,first,last);
                var node=def.Features.ClientFeatures.Add(cdef,ClientId);node.Name=title+" · "+node.Name;
                doc.Update();
                if(def.SurfaceBodies.Count!=bodyCount||node.HealthStatus!=HealthStatusEnum.kUpToDateHealth)
                    throw new InvalidOperationException("生成后实体数量或特征健康检查失败。");
                var saved=session.Plates.Where(p=>p.Document.InternalName==doc.InternalName&&changed.Contains(p.Id)).Select(p=>new SavedPlate(p.BodyName,p.Frame,p.Bottom,p.Top,History.MatrixData(p.Placement),p.Instance,snapshots[p.Id],History.Fingerprint(def.SurfaceBodies.Cast<SurfaceBody>().Single(b=>b.Name==p.BodyName)),session.Manual.Values.Where(c=>c.Plate.Id==p.Id).Select(c=>new SavedCorner(c.Id,c.Corner)).ToList())).ToList();
                var recipe=new SavedNode(session.Batch,root.InternalName,documentIds,session.Joints,session.Options,state,saved) {
                    SplitTabSeams=session.Options.SplitTabSeams,ObliqueEnds=session.Options.ObliqueEnds,WholeTabSeam=session.Options.UseWholeTabSeam
                };
                node.AttributeSets.Add("DogBoneV1").Add("Recipe",ValueTypeEnum.kStringType,JsonSerializer.Serialize(recipe));
            }
            // Serialize context after every document has finished so fingerprints are
            // final even for a counterpart written later in this global transaction.
            var context=session.Plates.Where(p=>!changed.Contains(p.Id)).Select(p=>new SavedParticipant(p.Document.InternalName,
                // Context plates are unchanged and can be recovered from the open
                // native body. Avoid duplicating a full SAT snapshot in every node.
                new SavedPlate(p.BodyName,p.Frame,p.Bottom,p.Top,History.MatrixData(p.Placement),p.Instance,"",History.Fingerprint(p.Body),
                    session.Manual.Values.Where(c=>c.Plate.Id==p.Id).Select(c=>new SavedCorner(c.Id,c.Corner)).ToList()))).ToList();
            foreach(var doc in targets.Select(p=>p.Document).DistinctBy(d=>d.InternalName))foreach(ClientFeature node in doc.ComponentDefinition.Features.ClientFeatures) {
                if(!History.Ours(node))continue;var recipe=History.Read(node);if(recipe.Batch!=session.Batch)continue;
                node.AttributeSets["DogBoneV1"]["Recipe"].Value=JsonSerializer.Serialize(recipe with{Context=context});
            }
            var interferences=SolidOps.InterferenceMessages(app,session.Plates,false,reportCheckFailures:session.Options.UseWholeTabSeam);
            if(session.Options.UseWholeTabSeam)interferences.AddRange(SolidOps.MissingTabMessages(plan,session.Options,false));
            if(interferences.Count>0)throw new InvalidOperationException(string.Join(System.Environment.NewLine,interferences));
            root.Update();tx.End();
            unfinishedTransactionId=null;
        }catch{
            try {
                var current=manager.CurrentTransaction;
                if(current!=null&&current.Id==unfinishedTransactionId)tx.Abort();
            }catch(Exception rollback){
                Log.Error(rollback);
            }finally{
                unfinishedTransactionId=null;
            }
            throw;
        }
    }
    internal static (object? First,object? Last) WritePlateFeatures(IApp app,PartComponentDefinition def,Plate p,
        IReadOnlyList<RectCut> rectangles,IReadOnlyList<Candidate> circles) {
        object? first=null,last=null;
        void Rectangles(List<RectCut> group,bool join,string name) {
            if(group.Count==0)return;
            var (plane,sketch)=Sketch(app,def,p);first??=plane;
            foreach(var op in group) {
                var points=op.Points.Select(v=>sketch.SketchPoints.Add(sketch.ModelToSketchSpace(Coordinates.Point(app,p.Frame.World(v,p.Bottom))),false)).ToArray();
                for(int i=0;i<4;i++)sketch.SketchLines.AddByTwoPoints(points[i],points[(i+1)%4]);
            }
            last=Extrude(app,def,p,sketch,join?PartFeatureOperationEnum.kJoinOperation:PartFeatureOperationEnum.kCutOperation,name);
            p.Body=def.SurfaceBodies.Cast<SurfaceBody>().Single(b=>b.Name==p.BodyName);
        }
        Rectangles(rectangles.Where(r=>r.Join).ToList(),true,"榫头增料");
        Rectangles(rectangles.Where(r=>!r.Join&&!r.InsertEndTrim).ToList(),false,"榫眼切除");
        // A trim is computed on the already machined stock. Put it in its own profile so a
        // shared edge or overlapping outline cannot become an island in an Inventor sketch.
        foreach(var trim in rectangles.Where(r=>r.InsertEndTrim))Rectangles([trim],false,"插板端部修齐");
        if(circles.Count>0) {
            var (plane,sketch)=Sketch(app,def,p);first??=plane;
            foreach(var c in circles){var r=c.Relief!;sketch.SketchCircles.AddByCenterRadius(sketch.ModelToSketchSpace(Coordinates.Point(app,p.Frame.World(r.Center,p.Bottom))),ReliefProfileRadiusCm(r));}
            last=Extrude(app,def,p,sketch,PartFeatureOperationEnum.kCutOperation,"狗骨头切除");
            p.Body=def.SurfaceBodies.Cast<SurfaceBody>().Single(b=>b.Name==p.BodyName);
        }
        return (first,last);
    }
    static Transaction? RecoverOwnStaleTransaction(TransactionManager manager) {
        try {
            var current=manager.CurrentTransaction;
            if(current==null||unfinishedTransactionId is not int ownId||current.Id!=ownId)return current;
            try{current.Abort();}catch(Exception e){Log.Error(e);}
            return manager.CurrentTransaction;
        }finally{
            unfinishedTransactionId=null;
        }
    }
    static string TransactionName(Transaction? transaction) {
        if(transaction==null)return "无";
        try {
            var name=transaction.DisplayName?.Trim();
            return string.IsNullOrEmpty(name)?"未命名":name;
        }catch(COMException) {
            return "读取失败";
        }
    }
    static (WorkPlane Plane,PlanarSketch Sketch) Sketch(IApp app,PartComponentDefinition def,Plate p) {
        var plane=def.WorkPlanes.AddFixed(Coordinates.Point(app,p.Frame.World(default,p.Bottom)),Coordinates.Unit(app,p.Frame.U),Coordinates.Unit(app,p.Frame.V));plane.Visible=false;
        var sketch=def.Sketches.Add(plane,false);sketch.Name="连接轮廓 · "+sketch.Name;return (plane,sketch);
    }
    static ExtrudeFeature Extrude(IApp app,PartComponentDefinition def,Plate p,PlanarSketch sketch,PartFeatureOperationEnum operation,string name) {
        Profile profile;
        try{profile=sketch.Profiles.AddForSolid();}
        catch(Exception e){throw new InvalidOperationException("无法建立封闭轮廓："+string.Join(";",sketch.SketchLines.Cast<SketchLine>().Select(l=>FormattableString.Invariant($"({l.StartSketchPoint.Geometry.X:F6},{l.StartSketchPoint.Geometry.Y:F6})->({l.EndSketchPoint.Geometry.X:F6},{l.EndSketchPoint.Geometry.Y:F6})"))),e);}
        var ex=def.Features.ExtrudeFeatures.CreateExtrudeDefinition(profile,operation);
        ex.SetDistanceExtent(p.Thickness/10,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        var affected=app.TransientObjects.CreateObjectCollection();affected.Add(p.Body);ex.AffectedBodies=affected;
        var feature=def.Features.ExtrudeFeatures.Add(ex);
        if(feature.HealthStatus!=HealthStatusEnum.kUpToDateHealth)throw new InvalidOperationException("增减料特征未通过健康检查："+name);
        feature.Name=name+" · "+feature.Name;sketch.Visible=false;return feature;
    }
}
