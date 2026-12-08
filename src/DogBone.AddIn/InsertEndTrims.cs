using DogBone.Core;
using Inventor;
using System.Runtime.InteropServices;
using IApp=Inventor.Application;

namespace DogBone.AddIn;

public static partial class SolidOps {
    static SurfaceBody WorldCopy(IApp app,Plate plate,SurfaceBody body) {
        var copy=app.TransientBRep.Copy(body);
        if(plate.Placement!=null)app.TransientBRep.Transform(copy,plate.Placement);
        return copy;
    }
    static double VolumeMm3(SurfaceBody body)=>body.Faces.Count==0?0:body.Volume[1e-6]*1000;
    static SurfaceBody Intersection(IApp app,SurfaceBody a,SurfaceBody b) {
        var hit=app.TransientBRep.Copy(a);
        app.TransientBRep.DoBoolean(hit,app.TransientBRep.Copy(b),BooleanTypeEnum.kBooleanTypeIntersect);
        return hit;
    }

    // Paired operations form the joints to the cover. The unmachined ends of two inserts
    // sharing that cover may still occupy the very same stock.
    static void TrimInsertEnds(IApp app,Plan plan,List<RectCut> effective,Options options) {
        if(options.JointAnchorKey==null&&options.JointAnchorKeys.Count==0)return;
        var receivers=new Dictionary<Plate,HashSet<Plate>>();
        var allPairs=new HashSet<(Plate,Plate)>();
        foreach(var link in plan.JointPreviews.GroupBy(op=>op.ConnectionId)) {
            var insert=link.First(op=>op.Join).Plate;
            var receiver=link.First(op=>!op.Join).Plate;
            allPairs.Add((insert,receiver));
            if(!link.Any(op=>!options.ExcludedJoints.Contains(op.JointId)))continue;
            if(!receivers.TryGetValue(insert,out var mates))receivers[insert]=mates=[];
            mates.Add(receiver);
        }
        var inserts=receivers.Keys.OrderBy(Session.PlateKey,StringComparer.Ordinal).ToArray();
        if(inserts.Length<2)return;
        var world=inserts.ToDictionary(p=>p,p=>WorldCopy(app,p,p.PreviewBody!));
        var normals=inserts.ToDictionary(p=>p,p=>(Coordinates.World(app,p,p.Frame.N)-Coordinates.World(app,p,default)).Unit);
        var protectedCuts=plan.JointPreviews.Where(op=>!options.ExcludedJoints.Contains(op.JointId)).ToLookup(op=>op.Plate);
        for(int i=0;i<inserts.Length;i++)for(int j=i+1;j<inserts.Length;j++) {
            var a=inserts[i];var b=inserts[j];
            if(options.IsJointAnchor(Session.PlateKey(a))!=options.IsJointAnchor(Session.PlateKey(b))||
                !receivers[a].Overlaps(receivers[b])||allPairs.Contains((a,b))||allPairs.Contains((b,a))||
                Math.Abs(normals[a].Dot(normals[b]))>1e-6||world[a].RangeBox.IsDisjoint(world[b].RangeBox))continue;
            try {
                var hit=Intersection(app,world[a],world[b]);
                double volume=VolumeMm3(hit);
                if(volume<InterferenceVolumeMm3)continue;
                // Never resolve interference caused by new material by cutting away its counterpart.
                bool InOriginal(Plate p) {
                    var extra=app.TransientBRep.Copy(hit);
                    app.TransientBRep.DoBoolean(extra,WorldCopy(app,p,p.Baseline??p.Body),BooleanTypeEnum.kBooleanTypeDifference);
                    return VolumeMm3(extra)<InterferenceVolumeMm3;
                }
                if(!InOriginal(a)||!InOriginal(b))continue;
                foreach(var (end,mate) in new[]{(a,b),(b,a)}) {
                    if(!TryTrimInsertEnd(app,end,mate,normals[end],normals[mate],hit,world[mate],protectedCuts[end],effective))continue;
                    world[end]=WorldCopy(app,end,end.PreviewBody!);
                    plan.Notes.Add($"{end.BodyName} / {mate.BodyName}：已修齐插板 {end.BodyName} 与 {mate.BodyName} 重叠的板端（{volume:F3} mm³）。");
                    break;
                }
            }catch(COMException e) {
                Log.Error(e);
                plan.InterferenceFailures.Add($"{a.BodyName} / {b.BodyName}：Inventor 无法验证两块插板的端部退让。");
            }
        }
    }

    static bool TryTrimInsertEnd(IApp app,Plate end,Plate mate,V3 normal,V3 mateNormal,SurfaceBody hit,SurfaceBody mateWorld,
        IEnumerable<RectCut> protectedCuts,List<RectCut> effective) {
        const double tol=JointPlanner.CoincidenceTolerance;
        var brep=app.TransientBRep;var tg=app.TransientGeometry;
        var origin=Coordinates.World(app,end,end.Frame.Origin);
        var across=(mateNormal-normal*normal.Dot(mateNormal)).Unit;
        var along=across.Cross(normal);
        var toSeam=tg.CreateMatrix();
        toSeam.SetCoordinateSystem(Coordinates.Point(app,origin),Coordinates.Unit(app,along).AsVector(),
            Coordinates.Unit(app,across).AsVector(),Coordinates.Unit(app,normal).AsVector());
        toSeam.Invert();
        var original=WorldCopy(app,end,end.Baseline??end.Body);brep.Transform(original,toSeam);
        var box=original.PreciseRangeBox;var low=Coordinates.Mm(box.MinPoint);var high=Coordinates.Mm(box.MaxPoint);
        double Face(double depth)=>(Coordinates.World(app,mate,mate.Frame.World(default,depth))-origin).Dot(across);
        double bottom=Face(mate.Bottom),top=Face(mate.Top),slabLo=Math.Min(bottom,top),slabHi=Math.Max(bottom,top);
        var overlap=brep.Copy(hit);brep.Transform(overlap,toSeam);
        var cuts=new List<RectCut>();var candidate=brep.Copy(end.PreviewBody!);
        V2 Point(double x,double y)=>end.Frame.Project(Coordinates.Local(app,end,origin+along*x+across*y));
        foreach(var (lo,hi) in TrimBounds(overlap,tol)) {
            if(lo.Z>end.Bottom+tol||hi.Z<end.Top-tol||lo.Y<slabLo-tol||hi.Y>slabHi+tol||
                hi.X-lo.X<=1e-6||hi.Y-lo.Y<=1e-6)return false;
            bool AtEnd(double from,double to)=>
                (from>=slabLo-tol&&to>slabHi+tol&&Math.Abs(lo.Y-from)<=tol&&Math.Abs(hi.Y-slabHi)<=tol)||
                (to<=slabHi+tol&&from<slabLo-tol&&Math.Abs(hi.Y-to)<=tol&&Math.Abs(lo.Y-slabLo)<=tol);
            if(!AtEnd(low.Y,high.Y)) {
                // An outlying lug can extend past the seam elsewhere. Test the stock over this cut's height.
                var slice=tg.CreateBox();slice.MinPoint=Coordinates.Point(app,new(lo.X,low.Y-1,low.Z-1));
                slice.MaxPoint=Coordinates.Point(app,new(hi.X,high.Y+1,high.Z+1));
                var local=Intersection(app,original,brep.CreateSolidBlock(slice));
                if(local.Faces.Count==0)return false;
                var ext=local.PreciseRangeBox;
                if(!AtEnd(ext.MinPoint.Y*10,ext.MaxPoint.Y*10))return false;
            }
            var cut=new RectCut(end,false,[Point(lo.X,lo.Y),Point(hi.X,lo.Y),Point(hi.X,hi.Y),Point(lo.X,hi.Y)]){InsertEndTrim=true};
            if(protectedCuts.Any(op=>OverlappingProfiles(cut.Points,op.Points)))return false;
            var removed=Intersection(app,candidate,Tool(app,cut));
            if(end.Placement!=null)brep.Transform(removed,end.Placement);
            brep.DoBoolean(removed,brep.Copy(hit),BooleanTypeEnum.kBooleanTypeDifference);
            if(VolumeMm3(removed)>=InterferenceVolumeMm3||!Apply(app,candidate,cut))return false;
            cuts.Add(cut);
        }
        if(cuts.Count==0||candidate.FaceShells.Count!=end.PreviewBody!.FaceShells.Count||
            VolumeMm3(Intersection(app,WorldCopy(app,end,candidate),mateWorld))>=InterferenceVolumeMm3)return false;
        end.PreviewBody=candidate;effective.AddRange(cuts);return true;
    }

    static bool OverlappingProfiles(V2[] a,V2[] b) {
        foreach(var polygon in new[]{a,b})for(int i=1;i<=2;i++) {
            var side=(polygon[i]-polygon[i-1]).Unit;var axis=new V2(-side.Y,side.X);
            double gap=Math.Max(a.Min(p=>p.Dot(axis)),b.Min(p=>p.Dot(axis)))-Math.Min(a.Max(p=>p.Dot(axis)),b.Max(p=>p.Dot(axis)));
            if(gap>=-1e-6)return false;
        }
        return true;
    }
}
