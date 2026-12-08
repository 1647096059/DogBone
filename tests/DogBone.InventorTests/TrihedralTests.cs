using System.Text.Json;
using DogBone.AddIn;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;

internal static class TrihedralTests {
    public static void CappedInsert(IApp app,PartDocument doc,string order) {
        doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
        double leftEnd=order=="0.00006 mm offset"?-2.00006:-2;
        Box(app,doc,-80,0,2,leftEnd,2,50);
        Box(app,doc,-2,0,2,0,64,50);
        Box(app,doc,-80,0,0,0,80,2);
        var bodies=doc.ComponentDefinition.SurfaceBodies;
        if(order=="remote overhang") {
            Fixtures.Cut(app,doc,-6.5,1,-1,6.5);
            Box(app,doc,-1,70,0,8,80,2,bodies[3]);
        }
        doc.Update();
        var original=bodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
        int[][] batches=order switch {"left first"=>[[0],[1]],"right first"=>[[1],[0]],_=>[[0,1]]};
        void CheckEmpty(SurfaceBody body,double x0,double y0,double x1,double y1) {
            var box=app.TransientGeometry.CreateBox();
            box.MinPoint=Coordinates.Point(app,new(x0,y0,-0.1));
            box.MaxPoint=Coordinates.Point(app,new(x1,y1,2.1));
            var clipped=app.TransientBRep.Copy(body);
            app.TransientBRep.DoBoolean(clipped,app.TransientBRep.CreateSolidBlock(box),BooleanTypeEnum.kBooleanTypeIntersect);
            double volume=clipped.Faces.Count==0?0:clipped.Volume[1e-6]*1000;
            if(volume>1e-8)throw new Exception($"Corner or foil still present in ({x0},{y0})..({x1},{y1}): {volume:G9} mm³");
        }
        for(int i=0;i<batches.Length;i++) {
            var all=Targets.Read(app,(Document)doc);
            var insert=all[2];
            var receivers=batches[i].Select(index=>all[index]).ToArray();
            var s=new Session{App=app,Root=(Document)doc,Plates=[..receivers,insert],Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=2,Margin=4.8,Diameter=2,Extra=0.05,MinWall=0.5,
                    Style=ReliefStyle.SideSemicircle,AutoSide=true,JointAnchorKeys=receivers.Select(Session.PlateKey).ToHashSet(),
                    UseMaxSegmentLength=order=="unequal counts",MaxSegmentLength=20}};
            s.Refresh();
            if(order=="unequal counts") {
                var slots=s.Plan.JointPreviews.Where(op=>!op.Join).GroupBy(op=>op.Plate).ToArray();
                if(!slots.Select(g=>g.Count()).Order().SequenceEqual(new[]{2,3}))throw new Exception("Expected a 2-tab and a 3-tab seam");
                s.Options.ExcludedJoints.UnionWith(slots[0].Select(op=>op.JointId));
                s.Refresh();
                if(!Coordinates.Inside(insert.PreviewBody!,new(-1,1,1)))throw new Exception("Excluded connection consumed the common corner");
                s.Options.ExcludedJoints.Clear();
                s.Refresh();
            }
            if(i<batches.Length-1&&!Coordinates.Inside(insert.PreviewBody!,new(-1,1,1)))
                throw new Exception("The first batch removed the unpaired corner cell");
            var roots=s.Plan.Candidates.Where(c=>c.Plate==insert).ToArray();
            if(roots.Any(c=>(c.Corner.Point-new V2(-2,2)).Length<0.02))
                throw new Exception($"Batch {i+1}: spurious relief at the blocker end of the insert shoulder");
            foreach(int receiver in batches[i]) {
                var root=receiver==0?new V2(-6.8,2):new V2(-2,6.8);
                if(!roots.Any(c=>c.Relief!=null&&(c.Corner.Point-root).Length<0.001))
                    throw new Exception($"Batch {i+1}: missing real tab root at {root.X},{root.Y}. "+
                        string.Join(" | ",roots.Select(c=>$"({c.Corner.Point.X:F4},{c.Corner.Point.Y:F4}) {c.Invalid}"))+
                        " | "+string.Join(" | ",s.Plan.Notes));
            }
            void CheckCorner(SurfaceBody body) {
                CheckEmpty(body,-1.99,0.01,-0.01,2.05);
                CheckEmpty(body,-2.05,0.01,-1.99,1.99);
                if(!Coordinates.Inside(body,new(-3.05,2.5,1)))throw new Exception("Spare semicircle cut into the straight edge");
                if(body.FaceShells.Cast<FaceShell>().Count(shell=>!shell.IsVoid)!=1)throw new Exception("Detached corner shell");
            }
            if(i==batches.Length-1)CheckCorner(insert.PreviewBody!);
            FeatureWriter.Commit(s);
            if(i==batches.Length-1)CheckCorner(insert.Body);
        }
        for(int i=0;i<batches.Length;i++)app.TransactionManager.UndoTransaction();
        if(!original.SequenceEqual(bodies.Cast<SurfaceBody>().Select(History.Fingerprint)))throw new Exception("Undo did not restore corner stock");
    }
    public static void UserCorner(IApp app,PartDocument doc) {
        // Same layout as the reported model, reduced in length; all boards are 2 mm.
        doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
        Box(app,doc,-100,0,0,0,2,80);Box(app,doc,0,0,0,2,60,80);Box(app,doc,-100,0,-2,2,60,0);doc.Update();
    }
    public static void Box(IApp app,PartDocument doc,double x0,double y0,double z0,double x1,double y1,double z1,SurfaceBody? body=null) {
        var d=doc.ComponentDefinition;var tg=app.TransientGeometry;
        var plane=d.WorkPlanes.AddFixed(tg.CreatePoint(0,0,z0/10),tg.CreateUnitVector(1,0,0),tg.CreateUnitVector(0,1,0));
        var s=d.Sketches.Add(plane,false);
        s.SketchLines.AddAsTwoPointRectangle(tg.CreatePoint2d(x0/10,y0/10),tg.CreatePoint2d(x1/10,y1/10));
        var ex=d.Features.ExtrudeFeatures.CreateExtrudeDefinition(s.Profiles.AddForSolid(),
            body==null?PartFeatureOperationEnum.kNewBodyOperation:PartFeatureOperationEnum.kJoinOperation);
        ex.SetDistanceExtent((z1-z0)/10,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        if(body!=null) {
            var affected=app.TransientObjects.CreateObjectCollection();affected.Add(body);ex.AffectedBodies=affected;
        }
        d.Features.ExtrudeFeatures.Add(ex);
    }
    public static void AssertMating(IApp app,Session session) {
        foreach(var group in session.Plan.JointPreviews.GroupBy(r=>r.JointId)) {
            if(session.Options.ExcludedJoints.Contains(group.Key))continue;
            V3 World(RectCut r,V2 q)=>Coordinates.World(app,r.Plate,r.Plate.Frame.World(q,(r.Plate.Bottom+r.Plate.Top)/2));
            foreach(var owner in group.Where(r=>r.Join)) {
                var center=World(owner,(owner.Points[0]+owner.Points[2])*0.5);
                if(!Coordinates.Inside(owner.Plate.PreviewBody!,Coordinates.Local(app,owner.Plate,center)))throw new Exception("Tab removed by another connection");
            }
            foreach(var slot in group.Where(r=>!r.Join)) {
                // Longitudinal end stops must exist across the thickness of each mating tab.
                var edges=new[]{slot.Points[1]-slot.Points[0],slot.Points[3]-slot.Points[0]};
                var along=edges.MaxBy(v=>v.Length);var mid=(slot.Points[0]+slot.Points[2])*0.5;
                foreach(int sign in new[]{-1,1}) {
                    var stop=World(slot,mid+along.Unit*(sign*(along.Length/2+0.25)));
                    if(!Coordinates.Inside(slot.Plate.PreviewBody!,Coordinates.Local(app,slot.Plate,stop)))
                        throw new Exception("Empty mortise: missing receiving end stop on "+slot.Plate.BodyName);
                }
            }
        }
        for(int i=0;i<session.Plates.Count;i++)for(int j=i+1;j<session.Plates.Count;j++) {
            var a=session.Plates[i];var b=session.Plates[j];
            var intersection=app.TransientBRep.Copy(a.PreviewBody!);
            app.TransientBRep.DoBoolean(intersection,app.TransientBRep.Copy(b.PreviewBody!),BooleanTypeEnum.kBooleanTypeIntersect);
            if(intersection.Faces.Count>0&&intersection.Volume[0.001]>1e-8) {
                System.IO.File.WriteAllText("artifacts/corner-overlap.json",JsonSerializer.Serialize(new{a=a.BodyName,b=b.BodyName,volumeMm3=intersection.Volume[0.001]*1000,
                    min=Coordinates.Mm(intersection.RangeBox.MinPoint),max=Coordinates.Mm(intersection.RangeBox.MaxPoint),session.Options.ExcludedJoints,
                    operations=session.Plan.Rectangles.Select(r=>new{r.Plate.BodyName,r.Join,r.ConnectionId,r.JointId,r.Points})},new JsonSerializerOptions{WriteIndented=true}));
                throw new Exception("Final boards overlap: "+a.BodyName+" / "+b.BodyName);
            }
        }
    }
    // Three 3 mm boards overlap in the 0..3 mm cube at the box corner.
    public static void AddThird(IApp app,PartDocument doc) {
        var d=doc.ComponentDefinition;var tg=app.TransientGeometry;
        var plane=d.WorkPlanes.AddFixed(tg.CreatePoint(),tg.CreateUnitVector(0,1,0),tg.CreateUnitVector(0,0,1));
        var s=d.Sketches.Add(plane,false);
        s.SketchLines.AddAsTwoPointRectangle(s.ModelToSketchSpace(tg.CreatePoint()),s.ModelToSketchSpace(tg.CreatePoint(0,6,6)));
        var ex=d.Features.ExtrudeFeatures.CreateExtrudeDefinition(s.Profiles.AddForSolid(),PartFeatureOperationEnum.kNewBodyOperation);
        ex.SetDistanceExtent(0.3,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        d.Features.ExtrudeFeatures.Add(ex);doc.Update();
    }
    public static void Prepare(IApp app,PartDocument doc) {
        doc.ComponentDefinition.Features.ExtrudeFeatures[1].SetDistanceExtent(0.3,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);doc.Update();
        Fixtures.SecondBoard(app,doc,0,0,0.3);AddThird(app,doc);
    }
    public static int Diagnose(IApp app) {
        var previous=app.ActiveDocument;var rows=new List<object>();int failed=0;
        try {
            foreach(var kind in new[]{JointKind.Fingers,JointKind.Tabs})foreach(double margin in new[]{6.0,0.0}) {
                PartDocument? doc=null;
                try {
                    doc=Fixtures.Board(app,"plain");Prepare(app,doc);
                    var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                        Options=new Options{Kind=kind,Count=4,Margin=margin,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
                    var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();s.Refresh();
                    rows.Add(new{kind,margin,unchanged=before.SequenceEqual(s.Plates.Select(p=>History.Fingerprint(p.Body))),
                        cornerOwners=s.Plates.Where(p=>Coordinates.Inside(p.PreviewBody!,Coordinates.Local(app,p,new V3(1.5,1.5,1.5)))).Select(p=>p.BodyName).ToArray(),
                        rectangles=s.Plan.Rectangles.Select(r=>new{r.Plate.BodyName,r.Join,r.ConnectionId,r.Points}),s.Plan.Notes,
                        candidates=s.Plan.Candidates.Select(c=>new{c.Plate.BodyName,c.Corner,world=c.World,c.Relief,c.Invalid})});
                    Console.WriteLine($"Trihedral {kind}, margin={margin}: {s.Plan.Rectangles.Count} rectangles, {s.Plan.Candidates.Count} reliefs, {s.Plan.Candidates.Count(c=>c.Invalid!=null)} invalid");
                }catch(Exception e){failed++;rows.Add(new{kind,margin,error=e.ToString()});Console.WriteLine(e);}
                finally{
                    System.IO.File.WriteAllText("artifacts/trihedral-diagnostic.json",JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
                    doc?.Close(true);
                }
                if(failed>0)break;
            }
        }finally{previous?.Activate();}
        System.IO.File.WriteAllText("artifacts/trihedral-diagnostic.json",JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
}
