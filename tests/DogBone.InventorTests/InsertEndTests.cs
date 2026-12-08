using DogBone.AddIn;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;

internal static class InsertEndTests {
    public static void Check(IApp app,PartDocument doc,string mode) {
        var def=doc.ComponentDefinition;
        def.Features.ExtrudeFeatures[1].Delete();
        TrihedralTests.Box(app,doc,-6,-7,0,98,66,3);
        TrihedralTests.Box(app,doc,-6,-7,-36,98,66,-33);
        TrihedralTests.Box(app,doc,0,22,-36,mode=="corner"?51:90,24,3);
        TrihedralTests.Box(app,doc,49,0,-36,51,mode=="cross"?50:24,3);
        doc.Update();
        var plates=def.SurfaceBodies.Cast<SurfaceBody>().SelectMany(b=>Targets.FromEntity(app,(Document)doc,b)).ToList();
        var a=plates[2];var b=plates[3];
        var options=new Options{Kind=JointKind.Tabs,Count=2,Margin=0,Diameter=2,WithDogBones=false,
            JointAnchorKeys=plates.Take(2).Select(Session.PlateKey).ToHashSet()};
        var before=plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
        Plan Build()=>SolidOps.Build(app,plates,options,true,(Document)doc);
        double Hit(SurfaceBody a,SurfaceBody b) {
            var hit=app.TransientBRep.Copy(a);app.TransientBRep.DoBoolean(hit,app.TransientBRep.Copy(b),BooleanTypeEnum.kBooleanTypeIntersect);
            return hit.Faces.Count==0?0:hit.Volume[1e-6]*1000;
        }
        var plan=Build();
        if(Math.Abs(Hit(a.Body,b.Body)-156)>1e-5)throw new Exception("Wrong baseline intersection");
        if(mode=="excluded") {
            options.ExcludedJoints.UnionWith(plan.JointPreviews.Where(op=>op.Join&&op.Plate==b).Select(op=>op.JointId));
            plan=Build();
        }
        var notes=plan.Notes.Where(n=>n.Contains("已修齐插板")).ToArray();
        double remaining=Hit(a.PreviewBody!,b.PreviewBody!);
        if(mode is "cross" or "excluded") {
            if(notes.Length!=0||remaining<0.001)throw new Exception("A through crossing or disabled pair was cut automatically");
        } else {
            if(notes.Length!=1||remaining>1e-6)throw new Exception("Unused end stock remains");
            if(mode=="tee"&&!Coordinates.Inside(a.PreviewBody!,new(50,23,-15)))throw new Exception("The continuous insert lost its stock");
            foreach(var tab in plan.JointPreviews.Where(op=>op.Join)) {
                var slot=plan.JointPreviews.Single(op=>!op.Join&&op.ConnectionId==tab.ConnectionId&&op.JointId==tab.JointId);
                var center=tab.Plate.Frame.World((tab.Points[0]+tab.Points[2])*0.5,(tab.Plate.Top+tab.Plate.Bottom)/2);
                if(!Coordinates.Inside(tab.Plate.PreviewBody!,center)||Coordinates.Inside(slot.Plate.PreviewBody!,center))
                    throw new Exception("The end trim disturbed a mating tab");
            }
            plates.Reverse();var reversed=Build();
            if(!notes.SequenceEqual(reversed.Notes.Where(n=>n.Contains("已修齐插板"))))throw new Exception("Selection order changed end ownership");
        }
        if(!before.SequenceEqual(def.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)))throw new Exception("Preview modified the native bodies");
    }
}
