using System.Runtime.InteropServices;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

public static partial class JointPlanner {
    record Bounds(double Lo,double Hi);
    static Bounds Range(IEnumerable<V3> vertices,V3 axis)=>new(vertices.Min(p=>p.Dot(axis)),vertices.Max(p=>p.Dot(axis)));
    static bool Finite(Bounds range)=>double.IsFinite(range.Lo)&&double.IsFinite(range.Hi)&&range.Hi>=range.Lo;
    // Use vertices and clipped edge segments near the other plate's projected span
    // when deciding which end of an irregular plate reaches the joint.
    static Bounds LocalRange(IEnumerable<V3> vertices,IEnumerable<(V3 Start,V3 End)> edges,V3 axis,V3 along,Bounds span,double tolerance=1.0) {
        var (lo,hi)=Geometry.ClippedRange(vertices,edges,axis,along,span.Lo,span.Hi,tolerance);
        return new(lo,hi);
    }
    static int EndSide(Bounds range,Bounds slab,double tolerance=0.1) {
        bool positive=range.Lo>=slab.Lo-tolerance&&range.Lo<=slab.Hi+tolerance&&range.Hi>slab.Hi+tolerance;
        bool negative=range.Hi>=slab.Lo-tolerance&&range.Hi<=slab.Hi+tolerance&&range.Lo<slab.Lo-tolerance;
        return positive==negative?0:positive?1:-1;
    }
    static V3 Normal(IApp app,Plate p) {
        var o=Coordinates.World(app,p,default);return (Coordinates.World(app,p,p.Frame.N)-o).Unit;
    }
    static Bounds Slab(IApp app,Plate p,V3 axis) {
        double d0=Coordinates.World(app,p,p.Frame.World(default,p.Bottom)).Dot(axis);
        double d1=Coordinates.World(app,p,p.Frame.World(default,p.Top)).Dot(axis);
        return new(Math.Min(d0,d1),Math.Max(d0,d1));
    }
    static List<V3> Vertices(IApp app,Plate p)=>(p.Baseline??p.Body).Vertices.Cast<Vertex>().Select(v=>Coordinates.World(app,p,Coordinates.Mm(v.Point))).ToList();
    static List<(V3 Start,V3 End)> Edges(IApp app,Plate p) {
        var list=new List<(V3,V3)>();
        foreach(Edge edge in (p.Baseline??p.Body).Edges) {
            if(edge.StartVertex==null||edge.StopVertex==null)continue;
            var a=Coordinates.World(app,p,Coordinates.Mm(edge.StartVertex.Point));
            var b=Coordinates.World(app,p,Coordinates.Mm(edge.StopVertex.Point));
            if(edge.GeometryType==CurveTypeEnum.kLineSegmentCurve) {
                list.Add((a,b));
                continue;
            }
            try {
                var eval=edge.Evaluator;
                eval.GetParamExtents(out double p0,out double p1);
                var prev=a;
                for(int k=1;k<=4;k++) {
                    double[] param=[p0+(p1-p0)*k/4.0];
                    double[] pt=new double[3];
                    eval.GetPointAtParam(ref param,ref pt);
                    var next=Coordinates.World(app,p,new(pt[0]*10,pt[1]*10,pt[2]*10));
                    list.Add((prev,next));
                    prev=next;
                }
            }catch(COMException){list.Add((a,b));}
        }
        return list;
    }
    // Inventor's point-containment test is least reliable exactly on the
    // interface face.  Probe a few depths into each plate so a coincident
    // face, a rabbet step, or a transient BRep seam does not make an
    // otherwise solid joint look hollow.
    static IEnumerable<double> RootOffsets(Plate p) {
        double max=Math.Min(1.0,Math.Max(0.05,p.Thickness*0.45));
        return new[]{0.05,0.25,0.5,max}
            .Where(x=>x>0&&x<=max+1e-9)
            .Distinct()
            .OrderBy(x=>x);
    }
    static bool HasContinuousRoot(IApp app,Plate a,Plate b,V3 na,V3 nb,V3 s,
        Bounds aa,Bounds bb,int source,int receiver,double t) {
        double midA=(aa.Lo+aa.Hi)/2;
        foreach(double da in RootOffsets(a)) {
            var pb=na*(source>0?aa.Hi+da:aa.Lo-da)+nb*((bb.Lo+bb.Hi)/2)+s*t;
            if(!Coordinates.Inside(b.Baseline??b.Body,Coordinates.Local(app,b,pb)))continue;
            double skinA=source>0?aa.Hi-da:aa.Lo+da;
            bool Backed(double acrossA) {
                var at=nb*acrossA+s*t;
                return Coordinates.Inside(a.Baseline??a.Body,Coordinates.Local(app,a,at+na*midA))||
                    Coordinates.Inside(a.Baseline??a.Body,Coordinates.Local(app,a,at+na*skinA));
            }
            if(receiver==0) {
                if(Backed((bb.Lo+bb.Hi)/2))return true;
            }else foreach(double db in RootOffsets(b))
                if(Backed(receiver>0?bb.Hi+db:bb.Lo-db))return true;
        }
        return false;
    }
    static bool HasTransverseMaterial(IApp app,Plate plate,V3 normal,V3 across,V3 s,Bounds depth,double acrossPos,double t) {
        foreach(double d in InteriorSamples(depth)) {
            var point=normal*d+across*acrossPos+s*t;
            if(Coordinates.Inside(plate.Baseline??plate.Body,Coordinates.Local(app,plate,point)))return true;
        }
        return false;
    }
    static IEnumerable<double> InteriorSamples(Bounds range) {
        double span=range.Hi-range.Lo;
        if(span<=1e-9)return new[]{(range.Lo+range.Hi)/2};
        double inset=Math.Min(0.05,span*0.2);
        return new[]{range.Lo+inset,(range.Lo+range.Hi)/2,range.Hi-inset}.Distinct();
    }
    // Check the receiver at a connection endpoint without requiring the source
    // plate to continue there.  This distinguishes an open board edge from a
    // closed slot end even when the outline is irregular or locally stepped.
    static bool HasPlateMaterial(IApp app,Plate plate,V3 normal,V3 across,V3 s,
        Bounds depth,Bounds acrossRange,double t) {
        foreach(double d in InteriorSamples(depth)) foreach(double q in InteriorSamples(acrossRange)) {
            var point=normal*d+across*q+s*t;
            if(Coordinates.Inside(plate.Baseline??plate.Body,Coordinates.Local(app,plate,point)))return true;
        }
        return false;
    }
    // Find the portions of the projected overlap that really contain material
    // in both plates.  This keeps holes, stepped cut-outs, and diagonal ends
    // from invalidating an otherwise usable connection.
    static List<(double Start,double End)> FindContactSegments(IApp app,Plate a,Plate b,V3 na,V3 nb,V3 s,
        Bounds aa,Bounds bb,int source,int receiver,double start,double end,bool preciseEndpoints) {
        return FindSegments(start,end,preciseEndpoints,t=>HasContinuousRoot(app,a,b,na,nb,s,aa,bb,source,receiver,t));
    }
    static List<(double Start,double End)> FindSegments(double start,double end,bool preciseEndpoints,Func<double,bool> probe,double? knownGap=null) {
        var segments=new List<(double,double)>();
        double total=end-start;
        if(!double.IsFinite(total)||total<=0)return segments;
        int steps=Math.Clamp((int)Math.Ceiling(total/1.5),16,preciseEndpoints?1024:120);
        double step=total/steps;
        // Contact coordinates are part of saved joint IDs. Old recipes keep
        // the original refinement; new tabs can end flush at a local edge.
        const double endpointTolerance=0.0001;
        double Refine(double lo,double hi,bool entering) {
            for(int k=0;k<7||(preciseEndpoints&&k<32&&hi-lo>endpointTolerance);k++) {
                double mid=(lo+hi)*0.5;
                if(probe(mid)==entering)hi=mid;else lo=mid;
            }
            return entering?hi:lo;
        }
        bool inside=false;double segmentStart=start;
        var samples=Enumerable.Range(0,steps+1).Select(k=>start+Math.Min(total,k*step));
        if(knownGap is double gap)samples=samples.Append(gap).Order();
        double previous=start;
        foreach(double t in samples) {
            bool hit=t!=knownGap&&probe(t);
            if(hit&&!inside) {
                segmentStart=t==start?t:Refine(previous,t,true);inside=true;
            } else if(!hit&&inside) {
                double segmentEnd=Refine(previous,t,false);
                if(segmentEnd-segmentStart>0.1)segments.Add((segmentStart,segmentEnd));
                inside=false;
            }
            previous=t;
        }
        if(inside&&end-segmentStart>0.1)segments.Add((segmentStart,end));
        return segments;
    }
    record ObstacleBody(string Key,string Name,SurfaceBody Body,Matrix? Placement,Plate? Plate=null);
    readonly record struct SkinEdge(V3 Start,V3 End,V3 Outward,bool Top,bool Outer);
    const double StraightEdgeTolerance=0.000001; // mm
    internal const double CoincidenceTolerance=0.001; // mm
    record BlockerFaces(string Key,double Low,double High);

    static List<V3> BoxCorners(IApp app,Box box,Matrix? placement) {
        var min=Coordinates.Mm(box.MinPoint);var max=Coordinates.Mm(box.MaxPoint);
        var corners=new List<V3>(8);
        foreach(double x in new[]{min.X,max.X})
        foreach(double y in new[]{min.Y,max.Y})
        foreach(double z in new[]{min.Z,max.Z})
            corners.Add(Coordinates.Transform(app,new(x,y,z),placement));
        return corners;
    }

    static List<ObstacleBody> CollectObstacles(List<Plate> plates,Document? root,bool includeUnselected) {
        var obstacles=new List<ObstacleBody>();
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in plates) {
            string key=Session.PlateKey(p);
            if(seen.Add(key))obstacles.Add(new(key,p.BodyName,p.Baseline??p.Body,p.Placement,p));
        }
        if(!includeUnselected)return obstacles;
        if(root is AssemblyDocument assembly) {
            foreach(ComponentOccurrence occ in Targets.ObstacleOccurrences(assembly,plates)) {
                try {
                    if(occ.BOMStructure==BOMStructureEnum.kReferenceBOMStructure||occ.Definition is not PartComponentDefinition def)continue;
                    string docId=((Document)def.Document).InternalName;
                    string instance=Targets.InstanceKey(occ);
                    var placement=Targets.Placement(occ);
                    foreach(SurfaceBody body in def.SurfaceBodies) {
                        if(!body.IsSolid)continue;
                        string key=docId+"/"+body.Name+"@"+instance;
                        if(seen.Add(key))obstacles.Add(new(key,instance+":"+body.Name,body,placement));
                    }
                }catch(COMException){continue;}
            }
        } else {
            foreach(var doc in plates.Where(p=>p.Placement==null).Select(p=>p.Document).DistinctBy(d=>d.InternalName)) {
                foreach(SurfaceBody body in doc.ComponentDefinition.SurfaceBodies) {
                    try {
                        if(!body.IsSolid)continue;
                        string key=doc.InternalName+"/"+body.Name+"@";
                        if(seen.Add(key))obstacles.Add(new(key,body.Name,body,null));
                    }catch(COMException){continue;}
                }
            }
        }
        return obstacles;
    }

    static List<SkinEdge> SkinEdges(IApp app,Plate plate) {
        var result=new List<SkinEdge>();
        foreach(Face face in (plate.Baseline??plate.Body).Faces) {
            if(face.SurfaceType!=SurfaceTypeEnum.kPlaneSurface)continue;
            var normal=Coordinates.Direction(((Plane)face.Geometry).Normal);
            if(Math.Abs(normal.Dot(plate.Frame.N))<1-1e-8)continue;

            double depth=plate.Frame.Depth(Coordinates.Mm(face.PointOnFace));
            bool top=Math.Abs(depth-plate.Top)<=StraightEdgeTolerance;
            if(!top&&Math.Abs(depth-plate.Bottom)>StraightEdgeTolerance)continue;
            foreach(EdgeLoop loop in face.EdgeLoops) {
                bool outer=loop.IsOuterEdgeLoop;
                foreach(Edge edge in loop.Edges) {
                    if(edge.GeometryType!=CurveTypeEnum.kLineSegmentCurve)continue;
                    foreach(Face side in edge.Faces) {
                        if(side.SurfaceType!=SurfaceTypeEnum.kPlaneSurface)continue;
                        var outward=Coordinates.Direction(((Plane)side.Geometry).Normal);
                        if(Math.Abs(outward.Dot(plate.Frame.N))>1e-8)continue;
                        if(side.IsParamReversed)outward=outward*-1;
                        var start=Coordinates.Mm(edge.StartVertex.Point);
                        var end=Coordinates.Mm(edge.StopVertex.Point);
                        var worldStart=Coordinates.World(app,plate,start);
                        var worldEnd=Coordinates.World(app,plate,end);
                        var worldOutward=(Coordinates.World(app,plate,start+outward)-worldStart).Unit;
                        result.Add(new(worldStart,worldEnd,worldOutward,top,outer));
                    }
                }
            }
        }
        return result;
    }

    static double FlushCutEnd(List<SkinEdge> edges,V3 along,V3 across,Bounds width,double end,int direction,
        double tolerance=CoincidenceTolerance) {
        var matches=new List<(double Position,bool Top)>();
        foreach(var edge in edges) {
            if(!edge.Outer||edge.Outward.Dot(along)*direction<1-1e-8)continue;
            double start=edge.Start.Dot(along),stop=edge.End.Dot(along);
            if(Math.Abs(start-stop)>StraightEdgeTolerance)continue;
            double position=(start+stop)/2,distance=(position-end)*direction;
            if(distance<=StraightEdgeTolerance||distance>tolerance)continue;
            double a=edge.Start.Dot(across),b=edge.End.Dot(across);
            if(Math.Min(a,b)>width.Lo+StraightEdgeTolerance||Math.Max(a,b)<width.Hi-StraightEdgeTolerance)continue;
            matches.Add((position,edge.Top));
        }
        // A matching outer edge on each skin rules out holes and one-sided steps.
        return matches.Where(m=>m.Top&&matches.Any(n=>!n.Top&&Math.Abs(m.Position-n.Position)<=StraightEdgeTolerance))
            .Select(m=>m.Position).DefaultIfEmpty(end).MinBy(position=>Math.Abs(position-end));
    }

    static bool HasThroughOpeningAt(List<SkinEdge> edges,V3 along,V3 across,Bounds width,double end,int direction) {
        bool top=false,bottom=false;
        foreach(var edge in edges) {
            if(edge.Outer||edge.Outward.Dot(along)*direction<1-1e-8)continue;
            double start=edge.Start.Dot(along),stop=edge.End.Dot(along);
            if(Math.Abs(start-end)>CoincidenceTolerance||Math.Abs(stop-end)>CoincidenceTolerance)continue;
            double a=edge.Start.Dot(across),b=edge.End.Dot(across);
            if(Math.Min(a,b)>width.Lo+StraightEdgeTolerance||Math.Max(a,b)<width.Hi-StraightEdgeTolerance)continue;
            if(edge.Top)top=true;else bottom=true;
            if(top&&bottom)return true;
        }
        return false;
    }

    // Matching straight edges on both skins prove a through opening at the side of the slot.
    // A thin parallel lip or a one-sided pocket must still satisfy the closed-slot web check.
    static List<ContactSpan> FlushReceiverRuns(List<SkinEdge> edges,V3 along,V3 across,Bounds slab,ContactSpan span,bool abutting=false) {
        var runs=new List<ContactSpan>();
        foreach(int outward in new[]{-1,1}) {
            bool highFace=abutting?outward<0:outward>0;
            double face=highFace?slab.Hi:slab.Lo;
            var matches=edges.Where(e=>e.Outward.Dot(across)*outward>1-1e-8&&
                Math.Abs(e.Start.Dot(across)-face)<=StraightEdgeTolerance&&Math.Abs(e.End.Dot(across)-face)<=StraightEdgeTolerance)
                .Select(e=>(e.Top,Lo:Math.Min(e.Start.Dot(along),e.End.Dot(along)),Hi:Math.Max(e.Start.Dot(along),e.End.Dot(along)))).ToList();
            var ranges=(from top in matches where top.Top from bottom in matches where !bottom.Top
                        let lo=Math.Max(span.Start,Math.Max(top.Lo,bottom.Lo))
                        let hi=Math.Min(span.End,Math.Min(top.Hi,bottom.Hi))
                        where hi>lo+StraightEdgeTolerance orderby lo select new Bounds(lo,hi)).ToList();
            foreach(var range in ranges) {
                if(runs.Count>0&&runs[^1].ReceiverSide==-outward&&range.Lo<=runs[^1].End+StraightEdgeTolerance)
                    runs[^1]=Within(span,runs[^1].Start,Math.Max(runs[^1].End,range.Hi)) with{ReceiverSide=-outward};
                else runs.Add(Within(span,range.Lo,range.Hi) with{ReceiverSide=-outward});
            }
        }
        return runs;
    }

    static IEnumerable<ContactSpan> AbuttingContact(IApp app,Plate receiver,Plate insert,V3 normal,V3 across,V3 along,
        Bounds depth,Bounds width,int source,Bounds overlap,List<SkinEdge> edges) {
        double mid=(width.Lo+width.Hi)/2;
        double root=(source>0?depth.Hi:depth.Lo)+source*CoincidenceTolerance;
        foreach(var wall in FlushReceiverRuns(edges,along,across,width,new(overlap.Lo,overlap.Hi),abutting:true)) {
            int side=wall.ReceiverSide!.Value;
            double face=side>0?width.Hi:width.Lo;
            double outside=side>0?width.Lo-CoincidenceTolerance:width.Hi+CoincidenceTolerance;
            bool Contact(double t) {
                var rootPoint=normal*root+across*mid+along*t;
                if(!Coordinates.Inside(insert.Baseline??insert.Body,Coordinates.Local(app,insert,rootPoint)))return false;
                // The insert is immediately outside this wall. Keep pre-existing enclosed slots and gaps.
                if(HasTransverseMaterial(app,receiver,normal,across,along,depth,mid,t)||
                    HasTransverseMaterial(app,receiver,normal,across,along,depth,outside,t))return false;
                return HasContinuousRoot(app,receiver,insert,normal,across,along,depth,width,source,side,t);
            }
            foreach(var run in FindSegments(wall.Start,wall.End,true,Contact))
                yield return new ContactSpan(run.Start,run.End){ReceiverSide=side,ReceiverEdge=face};
        }
    }

    static double ReserveAtInsertRim(IEnumerable<ContactSpan> rims,double end,double reserve,int intoSeam,double required) {
        double shoulder=end+intoSeam*reserve;
        foreach(var rim in rims) {
            if(shoulder<=rim.Start+CoincidenceTolerance||shoulder>=rim.End-CoincidenceTolerance)continue;
            double edge=intoSeam>0?rim.Start:rim.End;
            double innerDistance=(edge-end)*intoSeam;
            if(innerDistance>CoincidenceTolerance)
                reserve=Math.Max(reserve,innerDistance+required);
        }
        return reserve;
    }

    static List<ContactSpan> SplitTabSegments(IApp app,List<ObstacleBody> obstacles,Plate a,Plate b,
        V3 na,V3 nb,V3 s,Bounds aa,Bounds bb,double clearance,List<ContactSpan> segments,
        List<string> notes,List<ThirdPlateCheckFailure> failures,List<BlockerFaces> faces,List<StockRepair>? repairs) {
        const double selectedContactTolerance=0.01;
        double endTolerance=JointIntegrity.SeamEndTolerance(clearance);
        double start=segments[0].Start-endTolerance,end=segments[^1].End+endTolerance;
        string keyA=Session.PlateKey(a),keyB=Session.PlateKey(b);
        double interiorDepthInset=Math.Min(0.15,(aa.Hi-aa.Lo)*0.2);
        double interiorAcrossInset=Math.Min(0.1,(bb.Hi-bb.Lo)*0.15);
        foreach(var third in obstacles) {
            if(third.Key==keyA||third.Key==keyB)continue;
            if(third.Plate==null&&((third.Key.StartsWith(a.Id+"@",StringComparison.Ordinal)&&a.Instance.Length==0)||
               (third.Key.StartsWith(b.Id+"@",StringComparison.Ordinal)&&b.Instance.Length==0)))continue;
            if(third.Plate!=null) {
                var normal=Normal(app,third.Plate);
                if(Math.Abs(normal.Dot(na))>1e-4||Math.Abs(normal.Dot(nb))>1e-4)continue;
            }
            double dLo=aa.Lo-selectedContactTolerance,dHi=aa.Hi+selectedContactTolerance;
            double wLo=bb.Lo-clearance-selectedContactTolerance,wHi=bb.Hi+clearance+selectedContactTolerance;
            List<V3> corners;
            try{corners=BoxCorners(app,third.Body.RangeBox,third.Placement);}
            catch(COMException){continue;}
            var along=Range(corners,s);
            if(along.Hi<start||along.Lo>end)continue;
            var depth=Range(corners,na);var across=Range(corners,nb);
            if(depth.Hi<dLo||depth.Lo>dHi||across.Hi<wLo||across.Lo>wHi)continue;

            // Intersect in seam coordinates so a remote edge or a hole in the
            // obstacle cannot block a slot it never reaches.
            if(!segments.Any(segment=>along.Hi>=segment.Start-endTolerance&&along.Lo<=segment.End+endTolerance))continue;
            List<Bounds> blocked;
            Plate? sameSlab=null;
            try {
                var geometry=app.TransientGeometry;var brep=app.TransientBRep;
                var worldToSeam=geometry.CreateMatrix();
                worldToSeam.SetCoordinateSystem(geometry.CreatePoint(),Coordinates.Unit(app,na).AsVector(),
                    Coordinates.Unit(app,s.Cross(na)).AsVector(),Coordinates.Unit(app,s).AsVector());
                worldToSeam.Invert();
                var occupied=brep.Copy(third.Body);
                if(third.Placement!=null)brep.Transform(occupied,third.Placement);
                brep.Transform(occupied,worldToSeam);
                var precise=occupied.PreciseRangeBox;
                double low=precise.MinPoint.Z*10,high=precise.MaxPoint.Z*10;
                bool transverse=third.Plate!=null;
                if(!transverse) {
                    var main=occupied.Faces.Cast<Face>().Where(f=>f.SurfaceType==SurfaceTypeEnum.kPlaneSurface)
                        .MaxBy(f=>f.Evaluator.Area);
                    var normal=main==null?default:Coordinates.Direction(((Plane)main.Geometry).Normal);
                    var min=Coordinates.Mm(precise.MinPoint);
                    var max=Coordinates.Mm(precise.MaxPoint);
                    bool SameFaces(double lo,double hi,Bounds slab)=>
                        Math.Abs(lo-slab.Lo)<=CoincidenceTolerance&&Math.Abs(hi-slab.Hi)<=CoincidenceTolerance;
                    if(Math.Abs(normal.X)>1-1e-8&&SameFaces(min.X,max.X,aa))sameSlab=a;
                    else if(Math.Abs(normal.Y)>1-1e-8&&SameFaces(min.Y,max.Y,bb))sameSlab=b;
                    transverse=Math.Abs(normal.Z)>1-1e-8&&high-low<0.65*Math.Min(max.X-min.X,max.Y-min.Y);
                    bool MeetsEnd(double t)=>t>=low-endTolerance&&t<=high+endTolerance;
                    if(!transverse||!segments.Any(span=>MeetsEnd(span.Start)||MeetsEnd(span.End))) {
                        // A resting cover or payload only blocks an interior seam if it penetrates the mortise.
                        dLo=aa.Lo+interiorDepthInset;dHi=aa.Hi-interiorDepthInset;
                        wLo=bb.Lo+interiorAcrossInset;wHi=bb.Hi-interiorAcrossInset;
                        if(dHi<=dLo||wHi<=wLo)continue;
                    }
                }
                var envelope=geometry.CreateBox();
                envelope.MinPoint=Coordinates.Point(app,new(dLo,wLo,Math.Min(start,low)));
                envelope.MaxPoint=Coordinates.Point(app,new(dHi,wHi,Math.Max(end,high)));
                brep.DoBoolean(occupied,brep.CreateSolidBlock(envelope),BooleanTypeEnum.kBooleanTypeIntersect);
                if(occupied.Faces.Count==0||occupied.Volume[0.001]<1e-10)continue;
                var shells=occupied.FaceShells.Cast<FaceShell>().Where(shell=>!shell.IsVoid).ToArray();
                // A single neighbour can touch the seam in several disjoint places.
                // Its overall bounding box would also hide every clear span between them.
                blocked=(shells.Length>1?shells.Select(shell=>shell.RangeBox):[occupied.PreciseRangeBox])
                    .Select(box=>new Bounds(box.MinPoint.Z*10,box.MaxPoint.Z*10)).OrderBy(span=>span.Lo).ToList();
                if(transverse&&blocked.Any(span=>Math.Abs(span.Lo-low)<=CoincidenceTolerance&&Math.Abs(span.Hi-high)<=CoincidenceTolerance))
                    faces.Add(new(third.Key,low,high));
            }catch(COMException e) {
                string message=$"{a.BodyName} / {b.BodyName} / {third.Name}：无法验证横板避让，接触段已保留。请检查是否与横板干涉。";
                Log.Error(new InvalidOperationException(message,e));
                notes.Add(message);
                if(third.Plate!=null)failures.Add(new(a,b,third.Plate,message));
                continue;
            }

            var before=segments;
            foreach(var span in blocked)
                segments=JointIntegrity.SplitByBlocker(segments,span.Lo,span.Hi,clearance);
            if(segments.Count==0) {
                double remaining=before.Sum(span=>span.End-span.Start);
                string detail=sameSlab==null
                    ? $"邻板 {third.Name} 占用剩余接缝（{remaining:F2} mm）。"
                    : $"邻板 {third.Name} 与 {sameSlab.BodyName} 的板面重合，覆盖剩余接缝（{remaining:F2} mm）。请检查该处的重复实体或阵列。";
                notes.Insert(0,$"{a.BodyName} / {b.BodyName}：{detail}");
                if(sameSlab!=null&&repairs!=null&&StockRepair.Identify(app,sameSlab,sameSlab==a?b:a,third.Body) is {} repair&&
                    !repairs.Contains(repair))repairs.Add(repair);
                break;
            }
            if(!segments.SequenceEqual(before))
                notes.Add(a.BodyName+" / "+b.BodyName+"：邻板 "+third.Name+" 占用部分接缝。");
        }
        return segments;
    }
    record DirectionCandidate(int Source,int Receiver,List<(double Start,double End)> Segments) {
        public double TotalLength=>Segments.Sum(s=>s.End-s.Start);
        public double LongestLength=>Segments.Count==0?0:Segments.Max(s=>s.End-s.Start);
    }
    static bool TryInferDirection(IApp app,Plate a,Plate b,V3 na,V3 nb,V3 s,Bounds aa,Bounds bb,
        double start,double end,JointKind kind,double minimumLength,bool preciseEndpoints,out int source,out int receiver,
        out List<ContactSpan> segments) {
        var candidates=new List<DirectionCandidate>();
        var receivers=kind==JointKind.Fingers?new[]{-1,1}:new[]{-1,0,1};
        foreach(int candidateSource in new[]{-1,1}) foreach(int candidateReceiver in receivers) {
            bool Probe(double t) {
                if(preciseEndpoints) {
                    double midB=(bb.Lo+bb.Hi)/2;
                    double reverseRoot=candidateSource>0?aa.Lo-0.05:aa.Hi+0.05;
                    var opposite=na*reverseRoot+nb*midB+s*t;
                    if(Coordinates.Inside(b.Baseline??b.Body,Coordinates.Local(app,b,opposite)))return false;
                    bool positive=HasTransverseMaterial(app,a,na,nb,s,aa,bb.Hi+0.05,t);
                    bool negative=HasTransverseMaterial(app,a,na,nb,s,aa,bb.Lo-0.05,t);
                    int localReceiver=positive==negative?0:positive?1:-1;
                    if((!positive&&!negative)||localReceiver!=candidateReceiver)return false;
                }
                return HasContinuousRoot(app,a,b,na,nb,s,aa,bb,candidateSource,candidateReceiver,t);
            }
            var found=FindSegments(start,end,preciseEndpoints,Probe)
                .Where(x=>x.End-x.Start>minimumLength).ToList();
            if(found.Count>0)candidates.Add(new(candidateSource,candidateReceiver,found));
        }
        if(candidates.Count==0) {
            source=receiver=0;segments=[];return false;
        }
        var ordered=candidates.OrderByDescending(c=>c.TotalLength).ThenByDescending(c=>c.LongestLength).ToList();
        var best=ordered[0];
        var second=ordered.Skip(1).FirstOrDefault(candidate=>!preciseEndpoints||candidate.Source!=best.Source);
        if(second!=null) {
            double tolerance=Math.Max(0.5,best.TotalLength*0.02);
            if(Math.Abs(best.TotalLength-second.TotalLength)<=tolerance&&
                Math.Abs(best.LongestLength-second.LongestLength)<=tolerance) {
                source=receiver=0;segments=[];return false;
            }
        }
        source=best.Source;receiver=best.Receiver;
        if(preciseEndpoints) {
            // Keep each span's measured receiver side when later splitting and validating it.
            int side=source;
            segments=candidates.Where(c=>c.Source==side)
                .SelectMany(c=>c.Segments.Select(span=>new ContactSpan(span.Start,span.End){ReceiverSide=c.Receiver}))
                .OrderBy(span=>span.Start).ToList();
            receiver=0;
        }else segments=best.Segments.Select(span=>new ContactSpan(span.Start,span.End)).ToList();
        return true;
    }
    public static Plate? ResolveAnchor(List<Plate> plates,Options options)=>
        plates.FirstOrDefault(p=>options.IsJointAnchor(Session.PlateKey(p)));

    static string TriadKey(IEnumerable<Plate> trio)=>
        "tri:"+string.Join("|",trio.Select(Session.PlateKey).Order(StringComparer.Ordinal));

    static bool IsTrihedralCorner(IApp app,Plate[] trio,V3[] axes,List<V3>[] vertices,Bounds[] slabs) {
        for(int p=0;p<3;p++) {
            V3 probe=default;
            var edges=Edges(app,trio[p]);
            var ambiguous=new List<int>();
            for(int n=0;n<3;n++) {
                int other=3-p-n;
                var extent=n==p?slabs[p]:LocalRange(vertices[p],edges,axes[n],axes[other],slabs[other],0.1);
                if(extent.Lo>slabs[n].Hi+0.1||extent.Hi<slabs[n].Lo-0.1)return false;
                if(n!=p&&EndSide(extent,slabs[n])==0)ambiguous.Add(n);
                double inset=Math.Min(0.01,(extent.Hi-extent.Lo)/4);
                probe+=axes[n]*Math.Clamp((slabs[n].Lo+slabs[n].Hi)/2,extent.Lo+inset,extent.Hi-inset);
            }
            bool Inside(V3 point)=>Coordinates.Inside(trio[p].Baseline??trio[p].Body,Coordinates.Local(app,trio[p],point));
            if(!Inside(probe))return false;
            foreach(int n in ambiguous) {
                var origin=probe-axes[n]*probe.Dot(axes[n]);
                if(Inside(origin+axes[n]*(slabs[n].Lo-0.1))==Inside(origin+axes[n]*(slabs[n].Hi+0.1)))return false;
            }
        }
        return true;
    }

    internal static void UnifyThreeBoardGroups(IApp app,List<Plate> plates,List<RectCut> operations,List<string> notes) {
        for(int i=0;i<plates.Count;i++)for(int j=i+1;j<plates.Count;j++)for(int k=j+1;k<plates.Count;k++) {
            Plate[] trio=[plates[i],plates[j],plates[k]];
            var axes=trio.Select(p=>Normal(app,p)).ToArray();
            if(Math.Abs(axes[0].Dot(axes[1]))>1e-4||Math.Abs(axes[0].Dot(axes[2]))>1e-4||Math.Abs(axes[1].Dot(axes[2]))>1e-4)continue;
            var pairs=operations.Where(r=>r.JointId.Length>0&&trio.Contains(r.Plate)).GroupBy(r=>r.ConnectionId)
                .Select(group=>new {
                    Connection=group.Key,
                    Insert=group.Where(r=>r.Join).Select(r=>r.Plate).Distinct().SingleOrDefault(),
                    Receiver=group.Where(r=>!r.Join).Select(r=>r.Plate).Distinct().SingleOrDefault(),
                    JointIds=group.Where(r=>r.JointId.Length>0).Select(r=>r.JointId).Distinct().ToList()
                })
                .Where(pair=>pair.Insert!=null&&pair.Receiver!=null&&pair.JointIds.Count>0)
                .ToList();
            foreach(var insertGroup in pairs.GroupBy(pair=>pair.Insert!)) {
                var candidates=insertGroup.Where(pair=>pair.Receiver!=insertGroup.Key).ToList();
                if(candidates.Select(pair=>pair.Receiver).Distinct().Count()!=2)continue;
                if(candidates.Count!=2)continue;
                bool EndsAt(int side,int other)=>operations.Any(r=>r.ConnectionId==candidates[side].Connection&&
                    r.Plate==insertGroup.Key&&r.Shoulder?.Blocker==Session.PlateKey(candidates[other].Receiver!));
                if(!EndsAt(0,1)||!EndsAt(1,0)) {
                    var vertices=trio.Select(p=>Vertices(app,p)).ToArray();
                    var slabs=Enumerable.Range(0,3).Select(n=>Slab(app,trio[n],axes[n])).ToArray();
                    if(!IsTrihedralCorner(app,trio,axes,vertices,slabs))continue;
                }
                if(candidates.Select(pair=>pair.JointIds.Count).Distinct().Count()!=1) {
                    notes.Add(string.Join(" / ",trio.Select(p=>p.BodyName))+"：两侧连接可用榫头数量不同，未合并为联合三板榫卯。");
                    continue;
                }
                string triad=TriadKey(trio);
                for(int index=0;index<candidates[0].JointIds.Count;index++) {
                    string unifiedId=triad+":joint:"+index.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    foreach(var pair in candidates) {
                        string oldId=pair.JointIds[index];
                        for(int operationIndex=0;operationIndex<operations.Count;operationIndex++) {
                            var operation=operations[operationIndex];
                            if(operation.ConnectionId==pair.Connection&&operation.JointId==oldId)
                                operations[operationIndex]=operation with{JointId=unifiedId};
                        }
                    }
                }
                notes.Add(string.Join(" / ",trio.Select(p=>p.BodyName))+"：已将两侧接触合并为联合三板榫卯。");
            }
        }
    }

    sealed record TabRun(ContactSpan Span,Bounds ReceiverExtent,int Receiver,int RootReceiver,
        double StartMargin,double EndMargin,double MinimumWidth,bool OpenStart,bool OpenEnd);

    static double TabCutterReach(Options o) {
        if(!o.WithDogBones)return 0;
        double radius=o.Diameter/2+o.Extra;
        return (o.Style==ReliefStyle.Bisector?Layouts.BisectorProtrusion(radius):radius)+FeatureWriter.ReliefProfileOverlap;
    }

    static List<PlacedTab> PlaceTabSeam(Plate a,Plate b,Options o,List<(double Start,double End)> windows,
        Bounds seam,double minimumWidth,double minimumGap) {
        try {
            return Layouts.TabsAcrossWindows(windows,seam.Lo,seam.Hi,o.Count,o.Margin,o.Clearance,TabCutterReach(o),
                minimumWidth,minimumGap,o.UseMaxSegmentLength?o.MaxSegmentLength:null);
        }catch(ArgumentException e) {
            throw new ArgumentException($"{a.BodyName} / {b.BodyName}：{e.Message}",e);
        }
    }

    public static List<RectCut> Build(IApp app,List<Plate> plates,Options o,List<string> notes) =>
        Build(app,plates,o,notes,[],null);

    internal static List<RectCut> Build(IApp app,List<Plate> plates,Options o,List<string> notes,List<ThirdPlateCheckFailure> failures,Document? root=null,
        List<StockRepair>? repairs=null,IReadOnlyList<StockRepair>? removals=null) {
        var result=new List<RectCut>();
        var reservedSlots=new List<(RectCut Slot,int Side)>();
        bool splitTabs=o.Kind==JointKind.Tabs&&o.SplitTabSeams;
        bool wholeTabSeam=o.UseWholeTabSeam;
        var obstacles=CollectObstacles(plates,root,splitTabs&&!wholeTabSeam);
        if(root is PartDocument&&removals is {Count:>0})
            obstacles.RemoveAll(ob=>ob.Plate==null&&removals.Any(r=>r.Remove==ob.Name));
        var skinEdges=new Dictionary<Plate,List<SkinEdge>>();
        List<SkinEdge> EdgesFor(Plate plate) {
            if(!skinEdges.TryGetValue(plate,out var edges))skinEdges[plate]=edges=SkinEdges(app,plate);
            return edges;
        }
        var anchorIndices=Enumerable.Range(0,plates.Count).Where(i=>o.IsJointAnchor(Session.PlateKey(plates[i]))).ToArray();
        var pairs=anchorIndices.Length>0
            ? JointPairing.AnchorPairs(plates.Count,anchorIndices)
            : Enumerable.Range(0,plates.Count)
                .SelectMany(i=>Enumerable.Range(i+1,plates.Count-i-1).Select(j=>(Anchor:i,Other:j)))
                .ToList();
        foreach(var (i,j) in pairs) {
            var a=plates[i];var b=plates[j];
            if(a.Id==b.Id&&a.Instance==b.Instance)continue;
            if(o.Swap&&o.Kind==JointKind.Tabs)(a,b)=(b,a);
            var na=Normal(app,a);var nb=Normal(app,b);
            if(Math.Abs(na.Dot(nb))>1e-4) {
                if(o.ObliqueEnds&&na.Cross(nb).Length>=1e-6)
                    BuildObliquePair(app,a,b,na,nb,o,EdgesFor,obstacles,result,notes);
                continue;
            }
            var va=Vertices(app,a);var vb=Vertices(app,b);
            var ea=Edges(app,a);var eb=Edges(app,b);
            var aa=Slab(app,a,na);var bb=Slab(app,b,nb);
            var s=na.Cross(nb).Unit;
            var sa=Range(va,s);var sb=Range(vb,s);
            var overlap=new Bounds(Math.Max(sa.Lo,sb.Lo),Math.Min(sa.Hi,sb.Hi));
            if(!Finite(overlap)||overlap.Hi-overlap.Lo<=0.1)continue;
            // Ignore remote lugs and stepped-away portions while clipping crossing straight edges.
            var ba=LocalRange(vb,eb,na,s,overlap);var ab=LocalRange(va,ea,nb,s,overlap);
            int source=EndSide(ba,aa),receiver=EndSide(ab,bb);
            if(source==0&&receiver!=0&&!o.Swap) {
                (a,b)=(b,a);(na,nb)=(nb,na);(va,vb)=(vb,va);(ea,eb)=(eb,ea);(aa,bb)=(bb,aa);
                s=na.Cross(nb).Unit;sa=Range(va,s);sb=Range(vb,s);
                overlap=new Bounds(Math.Max(sa.Lo,sb.Lo),Math.Min(sa.Hi,sb.Hi));
                if(!Finite(overlap)||overlap.Hi-overlap.Lo<=0.1)continue;
                ba=LocalRange(vb,eb,na,s,overlap);ab=LocalRange(va,ea,nb,s,overlap);
                source=EndSide(ba,aa);receiver=EndSide(ab,bb);
            }
            List<ContactSpan> contactSegments;
            if(source==0) {
                if(o.Kind==JointKind.Fingers) {
                    notes.Add(a.Body.Name+" / "+b.Body.Name+"：指接不支持无法确定端部的 T 形连接，已跳过");
                    continue;
                }
                double minimumLength=wholeTabSeam?0.1:2*o.Margin+0.1;
                if(!TryInferDirection(app,a,b,na,nb,s,aa,bb,overlap.Lo,overlap.Hi,o.Kind,minimumLength,splitTabs,
                    out source,out receiver,out contactSegments)) {
                    notes.Add(a.Body.Name+" / "+b.Body.Name+"：端部方向无法唯一确定，已跳过");
                    continue;
                }
                notes.Add(a.Body.Name+" / "+b.Body.Name+$"：已推断局部端部方向 source={source}, receiver={receiver}");
            } else {
                if(o.Kind==JointKind.Fingers&&receiver==0) {
                    notes.Add(a.Body.Name+" / "+b.Body.Name+"：指接不支持 T 形连接，已跳过");
                    continue;
                }
                contactSegments=FindContactSegments(app,a,b,na,nb,s,aa,bb,source,receiver,overlap.Lo,overlap.Hi,splitTabs)
                    .Select(span=>new ContactSpan(span.Start,span.End)).ToList();
                if(splitTabs&&receiver==0) {
                    var edgeRuns=new List<ContactSpan>();
                    void CheckGap(double lo,double hi) {
                        if(hi-lo>0.1)edgeRuns.AddRange(AbuttingContact(app,a,b,na,nb,s,aa,bb,source,new(lo,hi),EdgesFor(a)));
                    }
                    double cursor=overlap.Lo;
                    foreach(var existing in contactSegments) {
                        CheckGap(cursor,existing.Start);
                        cursor=existing.End;
                    }
                    CheckGap(cursor,overlap.Hi);
                    if(edgeRuns.Count>0) {
                        contactSegments.AddRange(edgeRuns);
                        contactSegments.Sort((left,right)=>left.Start.CompareTo(right.Start));
                        notes.Add(a.BodyName+" / "+b.BodyName+"：已按凹口两侧板面的实际直边识别贴边连接。");
                    }
                }
            }
            if(contactSegments.Count==0) {
                notes.Add(a.Body.Name+" / "+b.Body.Name+"：未找到连续的实体接触段");
                continue;
            }
            var seam=new Bounds(contactSegments.Min(span=>span.Start),contactSegments.Max(span=>span.End));
            var blockerFaces=new List<BlockerFaces>();
            if(splitTabs) {
                contactSegments=SplitTabSegments(app,obstacles,a,b,na,nb,s,aa,bb,o.Clearance,contactSegments,notes,failures,blockerFaces,
                    root is PartDocument?repairs:null);
                if(contactSegments.Count==0&&!wholeTabSeam)continue;
            }
            bool staggered=false;
            if(splitTabs)foreach(var (slot,side) in reservedSlots) {
                if(!ReferenceEquals(slot.Plate,a)||side==source)continue;
                var slotPoints=slot.Points.Select(p=>Coordinates.World(app,a,a.Frame.World(p))).ToArray();
                var width=Range(slotPoints,nb);
                if(width.Hi<bb.Lo-o.Clearance||width.Lo>bb.Hi+o.Clearance)continue;
                var lengthwise=Range(slotPoints,s);
                if(!contactSegments.Any(span=>lengthwise.Hi>span.Start&&lengthwise.Lo<span.End))continue;
                contactSegments=JointIntegrity.SplitByBlocker(contactSegments,lengthwise.Lo,lengthwise.Hi,o.Clearance);
                staggered=true;
            }
            int pairStart=result.Count;
            var mixedRuns=new Dictionary<ContactSpan,List<ContactSpan>>();
            bool mixedSeam=false;
            if(contactSegments.Count==0)
                notes.Add(a.Body.Name+" / "+b.Body.Name+"：接触段被横板或对侧榫眼占用，已跳过");
            if(splitTabs) {
                var supported=new List<ContactSpan>();
                foreach(var span in contactSegments) {
                    int wallSide=span.ReceiverSide??(receiver!=0?receiver:EndSide(LocalRange(va,ea,nb,s,new(span.Start,span.End),0.2),bb));
                    if(wallSide!=0) {
                        supported.Add(span);
                        continue;
                    }
                    double requiredWeb=Math.Max(0.5,o.MinWall);
                    bool HasWeb(double t)=>HasTransverseMaterial(app,a,na,nb,s,aa,bb.Lo-o.Clearance-requiredWeb,t)
                        &&HasTransverseMaterial(app,a,na,nb,s,aa,bb.Hi+o.Clearance+requiredWeb,t);
                    var usableSpans=FindSegments(span.Start,span.End,true,HasWeb);
                    bool whole=usableSpans.Count==1&&usableSpans[0].Start<=span.Start+1e-6&&usableSpans[0].End>=span.End-1e-6;
                    if(!whole) {
                        var open=new List<ContactSpan>();
                        foreach(var edge in FlushReceiverRuns(EdgesFor(a),s,nb,bb,span)) {
                            double backing=edge.ReceiverSide>0?bb.Hi+o.Clearance+requiredWeb:bb.Lo-o.Clearance-requiredWeb;
                            foreach(var run in FindSegments(edge.Start,edge.End,true,t=>HasTransverseMaterial(app,a,na,nb,s,aa,backing,t)))
                                open.Add(Within(span,run.Start,run.End) with{ReceiverSide=edge.ReceiverSide});
                        }
                        if(open.Count>0) {
                            var runs=open.Concat(usableSpans.Select(r=>Within(span,r.Start,r.End) with{ReceiverSide=0})).OrderBy(r=>r.Start).ToList();
                            mixedSeam|=runs.Count>1;
                            if(wholeTabSeam||o.UseMaxSegmentLength||runs.Count==1)supported.AddRange(runs);
                            else {mixedRuns.Add(span,runs);supported.Add(span);}
                            notes.Add(a.BodyName+" / "+b.BodyName+"：已识别齐平开放边，按局部实体壁厚排布榫卯。");
                            continue;
                        }
                    }
                    foreach(var safe in usableSpans)
                        supported.Add(Within(span,safe.Start,safe.End));
                    if(!whole)
                        notes.Add(a.BodyName+" / "+b.Body.Name+$"：已避开净壁厚不足 {requiredWeb:F2} mm 的局部接触段");
                }
                contactSegments=supported;
            }
            double radius=o.WithDogBones?o.Diameter/2+o.Extra:0;
            double minBridge=splitTabs?Math.Max(0.5,o.MinWall):0;
            double bisectorRadius=o.Kind==JointKind.Tabs&&o.Style==ReliefStyle.Bisector?radius:0;
            double userReserve=wholeTabSeam?Layouts.MinimumTabEndReserve(o.Margin,o.Clearance,TabCutterReach(o)):0;
            TabRun MeasureRun(ContactSpan segment) {
                double start=segment.Start,end=segment.End,length=end-start;
                var segAb=LocalRange(va,ea,nb,s,new(start,end),0.2);
                int localReceiver=EndSide(segAb,bb);
                int effectiveReceiver=segment.ReceiverSide??(receiver!=0?receiver:localReceiver);
                int rootReceiver=segment.ReceiverSide??receiver;
                double startMargin=wholeTabSeam?Math.Max(0,seam.Lo+userReserve-start):o.Margin;
                double endMargin=wholeTabSeam?Math.Max(0,end-seam.Hi+userReserve):o.Margin;
                double minimumTabWidth=0;
                bool openStart=false,openEnd=false;
                if(splitTabs) {
                    minimumTabWidth=Math.Max(minBridge,2*radius);
                    // Two opposing semicircles can consume two cutter diameters
                    // along a shared locating edge. Keep the full wall beyond them.
                    if(o.WithDogBones&&o.Style==ReliefStyle.SideSemicircle&&o.AutoSide)
                        minimumTabWidth=Math.Max(minimumTabWidth,4*radius+minBridge);
                }
                if(o.Kind==JointKind.Tabs) {
                    // Closed slot ends and narrow parallel overhangs need solid bridges beyond the cutter sweep.
                    double stop=JointIntegrity.EndStopReserve(o.Clearance,o.MinWall,radius);
                    double edgeProbe=splitTabs?0.01:0.2;
                    bool sourceContinuesStart=splitTabs&&sb.Lo<start-0.5;
                    bool sourceContinuesEnd=splitTabs&&sb.Hi>end+0.5;
                    openStart=JointIntegrity.IsOpenBoardEnd(start<=sa.Lo+0.1,HasPlateMaterial(app,a,na,nb,s,aa,bb,start-edgeProbe),sourceContinuesStart);
                    openEnd=JointIntegrity.IsOpenBoardEnd(end>=sa.Hi-0.1,HasPlateMaterial(app,a,na,nb,s,aa,bb,end+edgeProbe),sourceContinuesEnd);
                    double cantileverLimit=Math.Max(2.5*Math.Max(0.5,a.Thickness),6.0);
                    double endSampleOffset=Math.Min(1.0,length*0.25);
                    bool narrowOverhangStart=splitTabs&&effectiveReceiver==0&&openStart&&(
                        !HasTransverseMaterial(app,a,na,nb,s,aa,bb.Lo-o.Clearance-cantileverLimit,start+endSampleOffset)||
                        !HasTransverseMaterial(app,a,na,nb,s,aa,bb.Hi+o.Clearance+cantileverLimit,start+endSampleOffset));
                    bool narrowOverhangEnd=splitTabs&&effectiveReceiver==0&&openEnd&&(
                        !HasTransverseMaterial(app,a,na,nb,s,aa,bb.Lo-o.Clearance-cantileverLimit,end-endSampleOffset)||
                        !HasTransverseMaterial(app,a,na,nb,s,aa,bb.Hi+o.Clearance+cantileverLimit,end-endSampleOffset));
                    if(!openStart||segment.CappedStart||narrowOverhangStart)startMargin=Math.Max(startMargin,stop);
                    if(!openEnd||segment.CappedEnd||narrowOverhangEnd)endMargin=Math.Max(endMargin,stop);
                    // A positive reserve leaves a closed strip even at a free edge.
                    // With reliefs enabled, that strip needs room for the cutter and wall.
                    if(splitTabs&&o.WithDogBones) {
                        var width=new Bounds(bb.Lo-o.Clearance,bb.Hi+o.Clearance);
                        if(!openStart||segment.CappedStart||narrowOverhangStart||Math.Abs(start-sb.Lo)>CoincidenceTolerance||
                            !HasThroughOpeningAt(EdgesFor(a),s,nb,width,start,-1))
                            startMargin=Math.Max(startMargin,stop);
                        if(!openEnd||segment.CappedEnd||narrowOverhangEnd||Math.Abs(end-sb.Hi)>CoincidenceTolerance||
                            !HasThroughOpeningAt(EdgesFor(a),s,nb,width,end,1))
                            endMargin=Math.Max(endMargin,stop);
                    }
                    if((narrowOverhangStart||narrowOverhangEnd)&&o.Style==ReliefStyle.SideSemicircle&&o.AutoSide&&o.WithDogBones) {
                        // The insert's return edge and the receiving rim can both
                        // need semicircles at the ends of a narrow T-joint.
                        double sharedEndStop=o.Clearance+4*radius+minBridge;
                        startMargin=Math.Max(startMargin,sharedEndStop);
                        endMargin=Math.Max(endMargin,sharedEndStop);
                    }
                    if(segment.CappedStart||segment.CappedEnd||narrowOverhangStart||narrowOverhangEnd) {
                        minimumTabWidth=Math.Max(minimumTabWidth,Math.Max(stop,2*o.Clearance+0.1));
                    }
                    if(!splitTabs)foreach(var third in plates.Where(p=>Session.PlateKey(p)!=Session.PlateKey(a)&&Session.PlateKey(p)!=Session.PlateKey(b))) {
                        var nt=Normal(app,third);
                        if(Math.Abs(nt.Dot(na))>1e-4||Math.Abs(nt.Dot(nb))>1e-4)continue;
                        var vt=Vertices(app,third);var st=Range(vt,s);
                        if(EndSide(Range(vt,na),aa)==0||EndSide(Range(vt,nb),bb)==0)continue;
                        if(!openStart&&st.Lo<=start+0.1&&st.Hi>=start-0.1)
                            startMargin=Math.Max(startMargin,Math.Max(0,st.Hi-start)+stop);
                        if(!openEnd&&st.Lo<=end+0.1&&st.Hi>=end-0.1)
                            endMargin=Math.Max(endMargin,Math.Max(0,end-st.Lo)+stop);
                    }
                    if(splitTabs&&o.WithDogBones&&o.Style==ReliefStyle.SideSemicircle&&o.AutoSide&&length>startMargin+endMargin) {
                        // Continuous contact can run past a step in the insert's
                        // original rim. The relief needs the actual straight
                        // wall left next to the tab, measured on both skins.
                        var rims=FlushReceiverRuns(EdgesFor(b),s,na,aa,new(sb.Lo,sb.Hi),abutting:true)
                            .Where(run=>run.ReceiverSide==source).ToArray();
                        double left=ReserveAtInsertRim(rims,start,startMargin,1,stop);
                        double right=ReserveAtInsertRim(rims,end,endMargin,-1,stop);
                        if(left>startMargin+StraightEdgeTolerance||right>endMargin+StraightEdgeTolerance) {
                            startMargin=left;endMargin=right;
                            notes.Add($"{a.BodyName} / {b.BodyName}：插板原有台阶限制水口位置，两端预留采用 {left:F2}/{right:F2} mm。");
                        }
                    }
                    if(!wholeTabSeam&&(narrowOverhangStart||narrowOverhangEnd)&&(startMargin>o.Margin+1e-6||endMargin>o.Margin+1e-6))
                        notes.Add(a.Body.Name+" / "+b.Body.Name+$"：近边窄悬挑保留封闭槽端桥接，两端预留采用 {startMargin:F2}/{endMargin:F2} mm（设置 {o.Margin:F2} mm）");
                    else if(!wholeTabSeam&&(startMargin>o.Margin+1e-6||endMargin>o.Margin+1e-6))
                        notes.Add(a.Body.Name+" / "+b.Body.Name+$"：为保留槽端定位面，两端预留采用 {startMargin:F2}/{endMargin:F2} mm（设置 {o.Margin:F2} mm）");
                }
                return new(segment,segAb,effectiveReceiver,rootReceiver,startMargin,endMargin,minimumTabWidth,openStart,openEnd);
            }

            double? MissingRoot(double start,double end,int rootReceiver) {
                for(int k=0;k<=32;k++) {
                    double t=start+(end-start)*(0.001+0.998*k/32);
                    if(!HasContinuousRoot(app,a,b,na,nb,s,aa,bb,source,rootReceiver,t))return t;
                }
                return null;
            }

            Dictionary<ContactSpan,(TabRun Run,List<Tab> Tabs)>? plannedRuns=null;
            if(wholeTabSeam) {
                var runs=contactSegments.Distinct().Select(MeasureRun).ToList();
                double minimumGap=Layouts.MinimumTabSpan(o.Clearance,minBridge,bisectorRadius);
                if(mixedSeam&&o.WithDogBones&&o.Style==ReliefStyle.SideSemicircle&&o.AutoSide)
                    minimumGap=Math.Max(minimumGap,4*(radius+FeatureWriter.ReliefProfileOverlap)+minBridge);
                while(true) {
                    var windows=runs.Select(run=>(run.Span.Start+run.StartMargin,run.Span.End-run.EndMargin)).ToList();
                    var tabs=PlaceTabSeam(a,b,o,windows,seam,runs.Select(r=>r.MinimumWidth).DefaultIfEmpty(0).Max(),minimumGap);
                    // Refine any hole missed by coarse contact probing, then lay out
                    // the full count again before emitting either side of the joint.
                    bool needsRefit=false;
                    foreach(var placed in tabs) {
                        var run=runs[placed.Window];
                        if(MissingRoot(placed.Tab.Start,placed.Tab.End,run.RootReceiver) is not double missing)continue;
                        var intact=FindSegments(run.Span.Start,run.Span.End,true,
                            t=>HasContinuousRoot(app,a,b,na,nb,s,aa,bb,source,run.RootReceiver,t),missing);
                        runs.RemoveAt(placed.Window);
                        runs.InsertRange(placed.Window,intact
                            .Where(r=>r.Start>run.Span.Start+StraightEdgeTolerance||r.End<run.Span.End-StraightEdgeTolerance)
                            .Select(r=>MeasureRun(Within(run.Span,r.Start,r.End))));
                        notes.Add(a.BodyName+" / "+b.BodyName+"：接缝上有榫根缺料，已避开并重新排布。");
                        needsRefit=true;
                        break;
                    }
                    if(needsRefit)continue;
                    plannedRuns=tabs.GroupBy(t=>t.Window).ToDictionary(g=>runs[g.Key].Span,g=> {
                        var run=runs[g.Key];
                        double start=run.Span.Start;
                        return (run,g.Select(t=>new Tab(t.Tab.Start-start,t.Tab.End-start,t.Tab.SlotStart-start,t.Tab.SlotEnd-start)).ToList());
                    });
                    double cutterReach=TabCutterReach(o);
                    double firstReserve=Math.Max(0,tabs[0].Tab.SlotStart-seam.Lo-cutterReach);
                    double lastReserve=Math.Max(0,seam.Hi-tabs[^1].Tab.SlotEnd-cutterReach);
                    if(firstReserve>o.Margin+CoincidenceTolerance||lastReserve>o.Margin+CoincidenceTolerance)
                        notes.Add(a.BodyName+" / "+b.BodyName+$"：两端预留采用至少 {firstReserve:F2}/{lastReserve:F2} mm（设置 {o.Margin:F2} mm）。");
                    if(o.UseMaxSegmentLength)
                        notes.Add(a.BodyName+" / "+b.BodyName+$"：整条接缝长 {seam.Hi-seam.Lo:F2} mm，共 {tabs.Count} 个榫头。");
                    break;
                }
            }
            var pending=new Queue<ContactSpan>(plannedRuns==null?contactSegments:plannedRuns.Keys.OrderBy(r=>r.Start));
            while(pending.TryDequeue(out var segment)) {
                double start=segment.Start,end=segment.End,length=end-start;
                bool capped=segment.CappedStart||segment.CappedEnd;
                if(!wholeTabSeam&&length<=2*o.Margin+0.1&&(!splitTabs||!capped))continue;
                var run=plannedRuns==null?MeasureRun(segment):plannedRuns[segment].Run;
                int effectiveReceiver=run.Receiver,rootReceiver=run.RootReceiver;
                var segAb=run.ReceiverExtent;
                var c=new Connection(length,aa.Lo,aa.Hi,bb.Lo,bb.Hi,source,effectiveReceiver);
                double startMargin=run.StartMargin,endMargin=run.EndMargin,minimumTabWidth=run.MinimumWidth;
                Tab? openEndTab=null;
                List<Tab>? fittedTabs;
                int count;
                mixedRuns.TryGetValue(segment,out var runsForLayout);
                if(plannedRuns!=null) {
                    fittedTabs=plannedRuns[segment].Tabs;
                    count=fittedTabs.Count;
                }else {
                    fittedTabs=null;
                    double usable=length-startMargin-endMargin;
                    if(usable<=Math.Max(0.1,minimumTabWidth)) {
                        // A cross plate can leave a short section between its face and
                        // the shared outer edge. An open mortise can fit in that section.
                        bool blockerAtStart=segment.CappedStart&&blockerFaces.Any(face=>Math.Abs(start-face.High)<=CoincidenceTolerance);
                        bool blockerAtEnd=segment.CappedEnd&&blockerFaces.Any(face=>Math.Abs(end-face.Low)<=CoincidenceTolerance);
                        bool atStart=run.OpenStart&&!segment.CappedStart&&blockerAtEnd&&
                            Math.Abs(start-sa.Lo)<=CoincidenceTolerance&&Math.Abs(start-sb.Lo)<=CoincidenceTolerance;
                        bool atEnd=run.OpenEnd&&!segment.CappedEnd&&blockerAtStart&&
                            Math.Abs(end-sa.Hi)<=CoincidenceTolerance&&Math.Abs(end-sb.Hi)<=CoincidenceTolerance;
                        if(splitTabs&&effectiveReceiver!=0&&(atStart||atEnd)&&
                            (!o.WithDogBones||(o.Style==ReliefStyle.SideSemicircle&&o.AutoSide))) {
                            double cuttingRadius=radius>0?radius+FeatureWriter.ReliefProfileOverlap:0;
                            openEndTab=JointIntegrity.OpenEndTab(length,atStart,o.Clearance,minBridge,cuttingRadius);
                            if(openEndTab!=null&&o.UseMaxSegmentLength&&
                                Math.Max(openEndTab.End-openEndTab.Start,Math.Max(openEndTab.Start,length-openEndTab.End))>o.MaxSegmentLength+1e-8)
                                openEndTab=null;
                        }
                        if(openEndTab==null) {
                            if(blockerAtStart||blockerAtEnd)
                                notes.Add($"{a.BodyName} / {b.BodyName}：横板旁短段长 {length:F2} mm，当前参数放不下榫头和定位面。");
                            else if(minimumTabWidth>0)notes.Add(a.Body.Name+" / "+b.Body.Name+"：受阻或悬挑保护后的剩余接触段过短，已跳过");
                            continue;
                        }
                        fittedTabs=[openEndTab];
                        startMargin=openEndTab.Start;
                        endMargin=length-openEndTab.End;
                        count=1;
                    }else {
                        count=o.UseMaxSegmentLength?Joints.CountForMaximum(o.Kind,length,startMargin,endMargin,o.MaxSegmentLength):o.Count;
                    }
                    if(openEndTab==null&&o.Kind==JointKind.Tabs&&splitTabs) {
                        int fittingCount=Layouts.MaxFittingTabCount(usable,o.Clearance,Math.Max(minimumTabWidth,2*o.Clearance+0.1),minBridge,bisectorRadius);
                        if(fittingCount<1) {
                            notes.Add(a.Body.Name+" / "+b.Body.Name+"：剩余有效连接长度不足以容纳安全榫宽与隔梁，已跳过");
                            continue;
                        }
                        if(o.UseMaxSegmentLength&&count>fittingCount) {
                            notes.Add(a.Body.Name+" / "+b.Body.Name+"：无法同时满足最大段长、最小榫宽与齿间隔梁，已跳过该段");
                            continue;
                        }
                        if(count>fittingCount) {
                            count=fittingCount;
                            notes.Add(a.BodyName+" / "+b.BodyName+$"：为保留最小榫宽及隔梁，当前接触段采用 {count} 个榫头");
                        }
                    }
                    if(openEndTab==null&&runsForLayout!=null) {
                        var nominal=Layouts.Tabs(length,count,startMargin,endMargin,o.Clearance,minBridge,bisectorRadius);
                        double stop=JointIntegrity.EndStopReserve(o.Clearance,o.MinWall,radius);
                        var windows=runsForLayout.Select(r=>(
                            Start:r.Start-start+(r.Start>start+CoincidenceTolerance?stop:0),
                            End:r.End-start-(r.End<end-CoincidenceTolerance?stop:0))).ToList();
                        double minimumGap=o.WithDogBones&&o.Style==ReliefStyle.SideSemicircle&&o.AutoSide
                            ?4*(radius+FeatureWriter.ReliefProfileOverlap)+minBridge:0;
                        fittedTabs=Layouts.FitTabsToWindows(nominal,windows,o.Clearance,minimumTabWidth,minBridge,bisectorRadius,minimumGap);
                        if(fittedTabs.Count<count)notes.Add(a.BodyName+" / "+b.BodyName+$"：开放边过渡处的有效长度可容纳 {fittedTabs.Count} 个榫头。");
                        count=fittedTabs.Count;
                        if(count==0)continue;
                    }
                }
                var regions=Joints.Build(c,o.Kind,count,startMargin,o.Clearance,o.Swap&&o.Kind==JointKind.Fingers,startMargin,endMargin,minBridge,bisectorRadius,fittedTabs);
                if(o.Kind==JointKind.Fingers) {
                    // Independent pair phases can form a cycle at a three-board corner.
                    bool? phase=null;
                    foreach(var third in plates.Where(p=>p.Id!=a.Id&&p.Id!=b.Id)) {
                        var nt=Normal(app,third);
                        if(Math.Abs(nt.Dot(na))>1e-4||Math.Abs(nt.Dot(nb))>1e-4)continue;
                        var st=Range(Vertices(app,third),s);
                        double lo=Math.Max(start,st.Lo),hi=Math.Min(end,st.Hi);
                        if(hi-lo<1e-5)continue;
                        var center=na*((aa.Lo+aa.Hi)/2)+nb*((bb.Lo+bb.Hi)/2)+s*((lo+hi)/2);
                        if(!new[]{a,b,third}.All(p=>Coordinates.Inside(p.Baseline??p.Body,Coordinates.Local(app,p,center))))continue;
                        var priority=new[]{a,b,third}.OrderBy(p=>p.Id+"@"+p.Instance,StringComparer.Ordinal).ToArray();
                        var owner=o.Swap?priority[^1]:priority[0];
                        if(ReferenceEquals(owner,third))continue;
                        var span=regions.FirstOrDefault(r=>r.Join&&r.Start<=lo-start+1e-6&&r.End>=hi-start-1e-6);
                        if(span==null)throw new ArgumentException("三板交汇区跨越多个齿段，请增大齿段长度或调整两端预留。");
                        bool required=o.Swap^(span.Plate!=(ReferenceEquals(owner,a)?0:1));
                        if(phase.HasValue&&phase.Value!=required)throw new ArgumentException("同一连接两端的三板交汇需要不同首齿归属，请调整总齿段数或分别生成连接。");
                        phase=required;
                    }
                    if(phase.HasValue&&phase.Value!=o.Swap) {
                        regions=Joints.Build(c,o.Kind,count,startMargin,o.Clearance,phase.Value,startMargin,endMargin);
                        notes.Add(a.Body.Name+" / "+b.Body.Name+"：已协调三板交汇的首齿归属");
                    }
                }
                // This validation now runs on a segment that was already found
                // to be materially continuous, so an isolated hole cannot reject
                // its neighbouring usable segments.
                double? missingRoot=null;
                if(!wholeTabSeam)foreach(var span in regions.Where(r=>r.Join)) {
                    double rootStart=o.Kind==JointKind.Fingers?Math.Max(span.Start,startMargin):span.Start;
                    double rootEnd=o.Kind==JointKind.Fingers?Math.Min(span.End,length-endMargin):span.End;
                    for(int k=0;k<=32;k++) {
                        double t=start+rootStart+(rootEnd-rootStart)*(0.001+0.998*k/32);
                        if(HasContinuousRoot(app,a,b,na,nb,s,aa,bb,source,rootReceiver,t))continue;
                        missingRoot=t;
                        break;
                    }
                    if(missingRoot.HasValue)break;
                }
                if(missingRoot is double missing) {
                    if(splitTabs) {
                        var intact=FindSegments(start,end,true,t=>HasContinuousRoot(app,a,b,na,nb,s,aa,bb,source,rootReceiver,t),missing);
                        foreach(var span in intact)
                            if(span.Start>start+1e-6||span.End<end-1e-6) {
                                var shorter=Within(segment,span.Start,span.End);
                                if(runsForLayout!=null)mixedRuns[shorter]=runsForLayout;
                                pending.Enqueue(shorter);
                            }
                        notes.Add(a.BodyName+" / "+b.BodyName+"：该接触段根部不连续，已在缺料处断开并重新排布。");
                    }else notes.Add(a.BodyName+" / "+b.BodyName+"：该接触段根部不连续，已跳过");
                    continue;
                }
                if(openEndTab!=null)
                    notes.Add($"{a.BodyName} / {b.BodyName}：横板旁 {length:F2} mm 短段已贴自由边排 1 个榫头，实际预留 {startMargin:F2}/{endMargin:F2} mm。");
                if(o.Kind==JointKind.Tabs&&effectiveReceiver!=0) {
                    // The mating allowance can create a nominal rim only a fraction of a
                    // millimetre wide. Do not add a new locating strip of that size.
                    double minRim=splitTabs?Math.Max(0.5,o.MinWall):1e-6;
                    double rimEdge=segment.ReceiverEdge??(effectiveReceiver>0?segAb.Lo:segAb.Hi);
                    if(effectiveReceiver>0&&rimEdge>=bb.Lo+minRim)
                        regions.Add(new(0,true,0,length,bb.Lo,Math.Min(rimEdge,bb.Hi)+0.02));
                    else if(effectiveReceiver<0&&rimEdge<=bb.Hi-minRim)
                        regions.Add(new(0,true,0,length,Math.Max(rimEdge,bb.Lo)-0.02,bb.Hi));
                }
                if(o.UseMaxSegmentLength&&!wholeTabSeam)notes.Add(a.Body.Name+" / "+b.Body.Name+$"：连接长 {length:F2} mm，"+(o.Kind==JointKind.Tabs?$"{count} 个榫头":$"共 {count} 个齿段"));
                // Build the identity from the two source plates and the segment's
                // world-space endpoints.  The local connection axis reverses when
                // the plates are swapped or enumerated in another order, so local
                // start/end coordinates cannot identify the same physical joint.
                V3 At(double t)=>na*((aa.Lo+aa.Hi)/2)+nb*((bb.Lo+bb.Hi)/2)+s*t;
                var endpointKeys=new[]{At(wholeTabSeam?seam.Lo:start),At(wholeTabSeam?seam.Hi:end)}
                    .Select(SpatialKey).Order(StringComparer.Ordinal).ToArray();
                string connection=o.Kind+":"+string.Join("|",new[]{a.Id+"@"+a.Instance,b.Id+"@"+b.Instance}.Order(StringComparer.Ordinal))+":"+string.Join(";",endpointKeys);
                var ids=regions.Where(r=>r.Join&&r.JointIndex>=0).ToDictionary(r=>r.JointIndex,r=> {
                    var center=At(start+(r.Start+r.End)/2);
                    return connection+":"+SpatialKey(center);
                });
                double physicalStart=start,physicalEnd=end;
                if(o.Kind==JointKind.Fingers) {
                    // The sampled contact endpoint can be just inside an existing
                    // step. Move the physical end of both contours to that step.
                    // Keep the sampled endpoints for the saved joint identity.
                    double MeasuredEnd(JointRegion owner,double t,int outward) {
                        bool first=owner.Plate==0;
                        int side=first?effectiveReceiver:source;
                        var partner=first?bb:aa;
                        var root=side>0?new Bounds(partner.Hi,partner.Hi+0.02):new Bounds(partner.Lo-0.02,partner.Lo);
                        return FlushCutEnd(EdgesFor(first?a:b),s,first?nb:na,root,t,outward,0.02);
                    }
                    var fingers=regions.Where(r=>r.Join).ToArray();
                    physicalStart=MeasuredEnd(fingers[0],start,-1);
                    physicalEnd=MeasuredEnd(fingers[^1],end,1);
                }
                foreach(var r in regions) {
                    var p=r.Plate==0?a:b;var normal=r.Plate==0?na:nb;var across=r.Plate==0?nb:na;
                    double depth=r.Plate==0?(aa.Lo+aa.Hi)/2:(bb.Lo+bb.Hi)/2;
                    double cutStart=start+r.Start,cutEnd=start+r.End;
                    if(o.Kind==JointKind.Fingers) {
                        if(r.Start<=StraightEdgeTolerance)cutStart=physicalStart;
                        if(length-r.End<=StraightEdgeTolerance)cutEnd=physicalEnd;
                    }
                    V2 Q(double along,double transverse)=>p.Frame.Project(Coordinates.Local(app,p,normal*depth+s*along+across*transverse));
                    BlockedShoulder? shoulder=null;
                    if(splitTabs&&!r.Join) {
                        var width=new Bounds(r.AcrossStart,r.AcrossEnd);
                        double CutEnd(double t,bool first,bool capped) {
                            if(!capped)return FlushCutEnd(EdgesFor(p),s,across,width,t,first?-1:1);
                            var face=blockerFaces.MinBy(f=>Math.Abs((first?f.High:f.Low)-t));
                            if(face==null)return t;
                            double near=first?face.High:face.Low,far=first?face.Low:face.High;
                            if(Math.Abs(near-t)>CoincidenceTolerance)return t; // retain an actual fit clearance
                            if(r.Plate==1&&r.JointIndex<0)
                                shoulder=new(Session.PlateKey(a),face.Key,first?3:1,Q(far,0)-Q(near,0),(Q(t,source)-Q(t,0)).Unit);
                            return near;
                        }
                        if(Math.Abs(r.Start)<=StraightEdgeTolerance)cutStart=CutEnd(cutStart,true,segment.CappedStart);
                        if(Math.Abs(r.End-length)<=StraightEdgeTolerance)cutEnd=CutEnd(cutEnd,false,segment.CappedEnd);
                    }
                    V2[] polygon=[Q(cutStart,r.AcrossStart),Q(cutEnd,r.AcrossStart),Q(cutEnd,r.AcrossEnd),Q(cutStart,r.AcrossEnd)];
                    if((polygon[1]-polygon[0]).Cross(polygon[3]-polygon[0])<0)Array.Reverse(polygon);
                    var operation=new RectCut(p,r.Join,polygon){ConnectionId=connection,JointId=r.JointIndex<0?"":ids[r.JointIndex],
                        Shoulder=shoulder,OpenEndTab=openEndTab!=null&&r.JointIndex>=0};
                    result.Add(operation);
                    if(splitTabs&&r.Plate==0&&!r.Join&&r.JointIndex>=0)reservedSlots.Add((operation,source));
                }
            }
            if(staggered) {
                if(result.Count==pairStart)
                    throw new ArgumentException(a.BodyName+" / "+b.BodyName+"：对侧榫眼占用了可用长度，无法错开布置。请调整榫头数量、端部预留或插板位置。");
                notes.Add(a.BodyName+" / "+b.BodyName+"：已沿接缝错开对侧榫眼");
            }
        }
        AlignCoincidentCutEnds(result);
        // Instances sharing a source file must request exactly the same local modification.
        foreach(var group in plates.GroupBy(p=>p.Id)) {
            var signatures=group.Select(p=>string.Join(";",result.Where(r=>ReferenceEquals(r.Plate,p)).Select(Signature).Order())).Distinct().ToList();
            if(signatures.Count>1)throw new ArgumentException("共享零件的多个实例需要不同榫卯，无法同时写回同一源零件："+group.Key);
        }
        return result;
    }

    // Contact probing and Inventor's BRep edges can differ by a few ten-thousandths
    // of a millimetre at a stepped corner.  If two cuts on the same board end at
    // that point, leaving their independently sampled coordinates creates a thin
    // sliver between them.  Treat coincident cut corners as one geometric point.
    internal static void AlignCoincidentCutEnds(List<RectCut> operations) {
        var points=operations.SelectMany((operation,operationIndex)=>
            operation.Points.Select((point,pointIndex)=>(operationIndex,pointIndex,point))).ToList();
        var parent=Enumerable.Range(0,points.Count).ToArray();
        int Find(int index) {
            while(parent[index]!=index) {
                parent[index]=parent[parent[index]];
                index=parent[index];
            }
            return index;
        }
        void Union(int first,int second) {
            first=Find(first);second=Find(second);
            if(first!=second)parent[second]=first;
        }
        for(int i=0;i<points.Count;i++)for(int j=i+1;j<points.Count;j++) {
            if(points[i].operationIndex==points[j].operationIndex)continue;
            // Points are expressed in each plate's local frame.  Comparing
            // different plates can move unrelated cut ends when their local
            // coordinates happen to be close.
            if(!ReferenceEquals(operations[points[i].operationIndex].Plate,
                operations[points[j].operationIndex].Plate))continue;
            if((points[i].point-points[j].point).Length<=CoincidenceTolerance)Union(i,j);
        }
        foreach(var group in Enumerable.Range(0,points.Count).GroupBy(Find)) {
            if(group.Count()<2)continue;
            // A measured blocker face takes precedence over a sampled contact endpoint.
            int exact=group.FirstOrDefault(index=>{
                var (op,vertex,_)=points[index];
                return operations[op].Shoulder is {} cap&&(vertex==cap.EndEdge||vertex==(cap.EndEdge+1)%4);
            },-1);
            var target=exact>=0?points[exact].point:
                new V2(group.Average(index=>points[index].point.X),group.Average(index=>points[index].point.Y));
            foreach(var index in group)operations[points[index].operationIndex].Points[points[index].pointIndex]=target;
        }
    }
    static ContactSpan Within(ContactSpan span,double start,double end)=>span with {
        Start=start,End=end,CappedStart=span.CappedStart||start>span.Start+1e-6,CappedEnd=span.CappedEnd||end<span.End-1e-6
    };
    static string SpatialKey(V3 point)=>FormattableString.Invariant($"{point.X:F4},{point.Y:F4},{point.Z:F4}");
    static void CompleteInsertCorners(IApp app,List<Plate> plates,List<RectCut> operations,List<string> notes) {
        var ends=operations.Where(op=>op.Shoulder!=null).Select(op=>{
            var cap=op.Shoulder!;
            var a=op.Points[cap.EndEdge];
            var b=op.Points[(cap.EndEdge+1)%4];
            return (Cut:op,Cap:cap,A:a,B:b,Center:(a+b+cap.ThroughBlocker)*0.5);
        }).ToList();
        var selected=plates.Select(Session.PlateKey).ToHashSet(StringComparer.Ordinal);
        foreach(var end in ends) {
            var (cut,cap,a,b,center)=end;
            var mate=ends.FirstOrDefault(other=>other.Cut.Plate==cut.Plate&&cap.Blocker==other.Cap.Receiver&&
                cap.Receiver==other.Cap.Blocker&&(other.Center-center).Length<=CoincidenceTolerance);
            if(mate.Cut!=null) {
                // Both terminal gaps describe the same cell. Extend exactly one of them.
                if(string.CompareOrdinal(cap.Receiver,cap.Blocker)>0)continue;
            } else {
                if(selected.Contains(cap.Blocker))continue;
                // On a later batch the perpendicular gap is already in the native insert.
                // Check the entire face on its material side before extending this shoulder.
                var root=a.Dot(cap.IntoInsert)>b.Dot(cap.IntoInsert)?a:b;
                var strip=cap.IntoInsert*0.05;
                var step=cap.ThroughBlocker;
                V2[] witness=[root,root+step,root+step+strip,root+strip];
                var stock=app.TransientBRep.Copy(cut.Plate.Baseline??cut.Plate.Body);
                app.TransientBRep.DoBoolean(stock,SolidOps.Tool(app,new(cut.Plate,false,witness)),BooleanTypeEnum.kBooleanTypeIntersect);
                if(stock.Faces.Count>0&&stock.Volume[1e-6]*1000>1e-8)continue;
            }
            cut.Points[cap.EndEdge]=a+cap.ThroughBlocker;
            cut.Points[(cap.EndEdge+1)%4]=b+cap.ThroughBlocker;
            notes.Add(cut.Plate.BodyName+"：已将正交端部退让接通至公共角块。");
        }
    }
    public static void CoordinateTabCorners(IApp app,List<Plate> plates,List<RectCut> operations,List<string> notes,Plate? anchor=null) =>
        CoordinateTabCorners(app,plates,operations,notes,anchor==null?[]:[anchor],[]);

    internal static void CoordinateTabCorners(IApp app,List<Plate> plates,List<RectCut> operations,List<string> notes,
        IReadOnlyCollection<Plate> anchors,List<ThirdPlateCheckFailure> failures) {
        CompleteInsertCorners(app,plates,operations,notes);
        for(int i=0;i<plates.Count;i++)for(int j=i+1;j<plates.Count;j++)for(int k=j+1;k<plates.Count;k++) {
            Plate[] trio=[plates[i],plates[j],plates[k]];
            if(trio.Select(Session.PlateKey).Distinct().Count()!=3)continue;
            if(anchors.Count>0&&!trio.Any(anchors.Contains))continue;
            if(failures.Any(f=>trio.Contains(f.First)&&trio.Contains(f.Second)&&trio.Contains(f.Blocker)))continue;
            var links=operations.Where(r=>r.Join&&r.JointId.Length>0&&trio.Contains(r.Plate)).Select(r=>r.ConnectionId).Distinct()
                .Where(id=>trio.Count(p=>operations.Any(r=>r.ConnectionId==id&&ReferenceEquals(r.Plate,p)))==2).ToArray();
            if(links.Length<2)continue;
            int ReceivedLinks(Plate p)=>operations.Where(r=>ReferenceEquals(r.Plate,p)&&!r.Join&&r.JointId.Length>0&&links.Contains(r.ConnectionId)&&operations.Any(x=>x.Join&&x.ConnectionId==r.ConnectionId&&x.JointId==r.JointId)).Select(r=>r.ConnectionId).Distinct().Count();
            // A shared receiver may also need a locating rim on the other two boards.
            var owner=trio.OrderByDescending(ReceivedLinks)
                .ThenBy(p=>p.Id+"@"+p.Instance,StringComparer.Ordinal).First();
            if(ReceivedLinks(owner)<2)continue;
            var axes=trio.Select(p=>Normal(app,p)).ToArray();
            if(Math.Abs(axes[0].Dot(axes[1]))>1e-4||Math.Abs(axes[0].Dot(axes[2]))>1e-4||Math.Abs(axes[1].Dot(axes[2]))>1e-4)continue;
            var vertices=trio.Select(p=>Vertices(app,p)).ToArray();
            var slabs=Enumerable.Range(0,3).Select(n=>Slab(app,trio[n],axes[n])).ToArray();
            if(!IsTrihedralCorner(app,trio,axes,vertices,slabs))continue;
            for(int p=0;p<3;p++) {
                bool join=ReferenceEquals(trio[p],owner);var across=Enumerable.Range(0,3).Where(n=>n!=p).ToArray();
                var edges=join?Edges(app,trio[p]):[];
                Bounds Rim(int n) {
                    var slab=slabs[n];
                    if(!join)return slab;
                    int other=3-p-n;
                    var extent=LocalRange(vertices[p],edges,axes[n],axes[other],slabs[other],0.1);
                    if(extent.Lo>=slab.Hi-0.1)return slab with{Hi=slab.Hi+0.02};
                    if(extent.Hi<=slab.Lo+0.1)return slab with{Lo=slab.Lo-0.02};
                    return slab;
                }
                var u=Rim(across[0]);var v=Rim(across[1]);
                V2 Q(double x,double y)=>trio[p].Frame.Project(Coordinates.Local(app,trio[p],axes[p]*((slabs[p].Lo+slabs[p].Hi)/2)+axes[across[0]]*x+axes[across[1]]*y));
                V2[] polygon=[Q(u.Lo,v.Lo),Q(u.Hi,v.Lo),Q(u.Hi,v.Hi),Q(u.Lo,v.Hi)];
                if((polygon[1]-polygon[0]).Cross(polygon[3]-polygon[0])<0)Array.Reverse(polygon);
                if(join) {
                    // The owner already contains the common corner in its
                    // baseline body.  Restore a corner cell only when an
                    // existing receiving cut actually removes that cell.
                    // Otherwise the extra rectangle becomes a detached small
                    // tab at the three-board intersection.
                    bool Overlaps(RectCut cut,V2 axis)=>Math.Min(polygon.Max(q=>q.Dot(axis)),cut.Points.Max(q=>q.Dot(axis)))>
                        Math.Max(polygon.Min(q=>q.Dot(axis)),cut.Points.Min(q=>q.Dot(axis)))+CoincidenceTolerance;
                    bool cutConsumesCell=operations.Any(cut=>cut.Plate==trio[p]&&!cut.Join&&
                        Overlaps(cut,(polygon[1]-polygon[0]).Unit)&&Overlaps(cut,(polygon[3]-polygon[0]).Unit));
                    if(!cutConsumesCell)continue;
                }
                operations.Add(new(trio[p],join,polygon));
            }
            notes.Add(string.Join(" / ",trio.Select(p=>p.BodyName))+"：已协调三板交汇端部，保留连续定位边");
        }
    }
    public static string Signature(RectCut r)=>r.Join+":"+string.Join("/",r.Points.Select(p=>FormattableString.Invariant($"{p.X:F4},{p.Y:F4}")));
}
