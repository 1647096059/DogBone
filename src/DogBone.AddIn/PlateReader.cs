using System.Globalization;
using System.Runtime.InteropServices;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
using Point=Inventor.Point;
namespace DogBone.AddIn;

public static class Coordinates {
    public static V3 Mm(Point p)=>new(p.X*10,p.Y*10,p.Z*10);
    public static V3 Direction(UnitVector v)=>new(v.X,v.Y,v.Z);
    public static Point Point(IApp app,V3 p)=>app.TransientGeometry.CreatePoint(p.X/10,p.Y/10,p.Z/10);
    public static UnitVector Unit(IApp app,V3 v)=>app.TransientGeometry.CreateUnitVector(v.X,v.Y,v.Z);
    public static V3 Transform(IApp app,V3 p,Matrix? m) {if(m==null)return p;var q=Point(app,p);q.TransformBy(m);return Mm(q);}
    public static V3 World(IApp app,Plate plate,V3 p)=>Transform(app,p,plate.Placement);
    public static V3 Local(IApp app,Plate plate,V3 p) {if(plate.Placement==null)return p;var m=plate.Placement.Copy();m.Invert();return Transform(app,p,m);}
    public static bool Inside(SurfaceBody body,V3 p) =>
        InsideOrUnknown(body,p)??throw new InvalidOperationException("实体包含性判断失败。");

    internal static bool? InsideOrUnknown(SurfaceBody body,V3 p) {
        double[] values=[p.X/10,p.Y/10,p.Z/10];
        var c=body.IsPointInside[ref values,false];
        if(c==ContainmentEnum.kUnknownContainment)return null;
        return c is ContainmentEnum.kInsideContainment or ContainmentEnum.kOnContainment;
    }
}
public static class PlateReader {
    const string UnknownContainment="无法确定该内角的实体范围，请排除该位置后继续。";

    static string CornerId(Plate plate,V2 p) =>
        plate.Id+"/"+p.X.ToString("F3",CultureInfo.InvariantCulture)+","+p.Y.ToString("F3",CultureInfo.InvariantCulture);

    static Candidate FailedCorner(Plate plate,Corner corner,string id,COMException error,Relief? attempted=null) {
        string reason="Inventor 无法检查该内角，请排除该位置后继续。";
        Log.Error(new InvalidOperationException(id+"："+reason,error));
        return new(id,plate,corner,null,reason){Attempted=attempted};
    }
    public static Plate Read(IApp app,PartDocument doc,SurfaceBody body,Matrix? placement=null,string instance="") {
        if(!body.IsSolid)throw new ArgumentException("只能处理实心板件。");
        var faces=body.Faces.Cast<Face>().Where(x=>x.SurfaceType==SurfaceTypeEnum.kPlaneSurface).OrderByDescending(x=>x.Evaluator.Area).ToList();
        if(faces.Count<2)throw new ArgumentException("没有可识别的平行板面。");
        var f=faces[0]; var plane=(Plane)f.Geometry; var n=Coordinates.Direction(plane.Normal);
        // A stable normal sign makes corner IDs independent of which plate face is returned first.
        double main=Math.Abs(n.X)>Math.Abs(n.Y)?n.X:n.Y; if(Math.Abs(n.Z)>Math.Abs(main))main=n.Z;if(main<0)n=n*-1;
        var frame=Frame.Create(default,n);
        var vertices=body.Vertices.Cast<Vertex>().Select(v=>Coordinates.Mm(v.Point)).ToList();
        double lo=vertices.Min(frame.Depth),hi=vertices.Max(frame.Depth),t=hi-lo;
        var opposite=faces.Any(x=>Math.Abs(Coordinates.Direction(((Plane)x.Geometry).Normal).Dot(n))>0.9999&&Math.Abs(frame.Depth(Coordinates.Mm(x.PointOnFace))-frame.Depth(Coordinates.Mm(f.PointOnFace)))>t*0.8);
        if(!opposite||t<0.01)throw new ArgumentException("未找到贯穿板厚的平行主板面。");
        double w=vertices.Max(x=>frame.Project(x).X)-vertices.Min(x=>frame.Project(x).X);
        double h=vertices.Max(x=>frame.Project(x).Y)-vertices.Min(x=>frame.Project(x).Y);
        if(t>=Math.Min(w,h)*0.65)throw new ArgumentException("该实体不像等厚板件；请检查板面方向。");
        return new(){Document=doc,Body=body,BodyName=body.Name,InputFingerprint=History.Fingerprint(body),BaselineSnapshot=History.SaveBody(app,body),Frame=frame,Bottom=lo,Top=hi,Placement=placement,Instance=instance};
    }
    record Segment(V2 Start,V2 End) {public V2 Dir=>(End-Start).Unit;public double Length=>(End-Start).Length;}
    public static List<Candidate> Scan(IApp app,Plate plate,Options options)=>Scan(app,plate,options,null);
    internal static List<Candidate> Scan(IApp app,Plate plate,Options options,Func<Corner,V2?>? preferWall,Func<Corner,V2?>? openEndWall=null) {
        var body=plate.PreviewBody??plate.Baseline??plate.Body;var frame=plate.Frame;double mid=(plate.Bottom+plate.Top)/2;
        var plane=app.TransientGeometry.CreatePlane(Coordinates.Point(app,frame.World(default,mid)),Coordinates.Unit(app,frame.N).AsVector());
        var section=app.TransientBRep.CreateIntersectionWithPlane(body,plane);
        var result=new List<Candidate>();
        if(section==null)return result;
        foreach(Wire wire in section.Wires) {
            var lines=new List<Segment?>();
            foreach(EdgeUse use in wire.EdgeUses) {
                var edge=use.Edge;
                // Preserve the break in the wire: straight walls separated by a fillet never meet.
                if(edge.GeometryType!=CurveTypeEnum.kLineSegmentCurve||edge.StartVertex==null||edge.StopVertex==null) {
                    lines.Add(null);
                    continue;
                }
                var a=frame.Project(Coordinates.Mm(edge.StartVertex.Point));var b=frame.Project(Coordinates.Mm(edge.StopVertex.Point));
                if(use.IsOpposedToEdge)(a,b)=(b,a);
                if((b-a).Length>1e-5)lines.Add(new(a,b));
            }
            if(lines.Count<2)continue;
            // Suppress short diagonal chamfer spans only when both original straight walls are unambiguous.
            for(int j=lines.Count-1;j>=0&&lines.Count>3;j--) {
                var prev=lines[(j+lines.Count-1)%lines.Count];var next=lines[(j+1)%lines.Count];var current=lines[j];
                if(prev==null||current==null||next==null)continue;
                if(current.Length<=plate.Thickness&&Math.Abs(prev.Dir.Dot(next.Dir))<1e-4&&Math.Abs(prev.Dir.Dot(current.Dir))>0.1&&Math.Abs(prev.Dir.Dot(current.Dir))<0.99)lines.RemoveAt(j);
            }
            for(int i=0;i<lines.Count;i++) {
                var a=lines[i];var b=lines[(i+1)%lines.Count];
                if(a==null||b==null||Math.Abs(a.Dir.Dot(b.Dir))>1e-4)continue;
                var intersection=Geometry.LineIntersection(a.Start,a.Dir,b.Start,b.Dir);
                if(intersection==null)continue; var p=intersection.Value;
                double bridge=Math.Min((p-a.Start).Length,(p-a.End).Length)+Math.Min((p-b.Start).Length,(p-b.End).Length);
                if(bridge>2*plate.Thickness)continue;
                // Inventor can leave a sub-tolerance seam after a boolean cut.
                // Keep the residual corner long enough to apply the normal root
                // and locating-wall checks.  The opposite endpoint is rejected
                // by the root probe below when it is only a seam artifact.
                // Use the longer ray away from the nominal corner. Orientation of wires is irrelevant.
                var ra=((a.Start-p).Length>(a.End-p).Length?a.Start-p:a.End-p);
                var rb=((b.Start-p).Length>(b.End-p).Length?b.Start-p:b.End-p);
                if(ra.Length<1e-4||rb.Length<1e-4||Math.Abs(ra.Unit.Dot(rb.Unit))>1e-4)continue;
                var bis=(ra.Unit+rb.Unit).Unit;
                double probe=Math.Max(0.05,bridge+0.05);
                double spanA=ra.Length<=0.02?ResidualSeamSpan(lines,i,true,ra.Length):ra.Length;
                double spanB=rb.Length<=0.02?ResidualSeamSpan(lines,i,false,rb.Length):rb.Length;
                if(probe>Math.Min(spanA,spanB)*0.45)continue;
                var corner=new Corner(p,ra.Unit,rb.Unit,spanA,spanB);
                // A transient joint can leave a tiny right-angle remnant at its
                // endpoint.  It is not a usable automatic dogbone position when
                // neither possible relief direction fits the local walls.  Keep
                // explicit mouse selections available through Session.Manual,
                // where Validate still reports the precise size error.
                // Automatic side reliefs keep a candidate when neither direction fits so
                // that the preview can report the local edge-length error.  This is
                // especially important for a retained joint-end remnant.  Bisectors
                // continue to suppress corners that cannot produce a usable relief.
                if(!Geometry.HasFittingDirection(corner,options.Diameter,options.Extra,options.Style)
                    && !(options.Style==ReliefStyle.SideSemicircle&&options.AutoSide))continue;
                string id=CornerId(plate,p);
                if(result.Any(x=>x.Id==id))continue;
                try {
                    bool? insideOpening=Coordinates.InsideOrUnknown(body,frame.World(p+bis*probe,mid));
                    if(insideOpening==true)continue;
                    bool? insideRoot=Coordinates.InsideOrUnknown(body,frame.World(p-bis*probe,mid));
                    if(insideRoot==false)continue;
                    if(insideOpening==null||insideRoot==null)continue;
                    // Check completed cuts before wall validation can offer the opposite side.
                    if(!HasReliefMaterial(app,plate,body,corner,options,options.SideFor(id)))continue;
                    if(options.Style==ReliefStyle.SideSemicircle&&options.AutoSide&&!options.SideOverrides.ContainsKey(id)
                        && !HasReliefMaterial(app,plate,body,corner,options,!options.SideFor(id)))continue;
                    var candidate=Validate(plate,corner,options,probe,a.Length<=0.02||b.Length<=0.02,
                        preferWall?.Invoke(corner),openEndWall?.Invoke(corner));
                    if(candidate.Invalid!=UnknownContainment)result.Add(candidate);
                }catch(COMException e) {
                    result.Add(FailedCorner(plate,corner,id,e));
                }
            }
        }
        return result;
    }
    static double ResidualSeamSpan(List<Segment?> lines,int index,bool first,double fallback) {
        const double tolerance=0.02;
        var edgeIndex=first?index:(index+1)%lines.Count;
        var current=lines[edgeIndex];
        if(current==null||current.Length>tolerance)return fallback;
        var neighbor=first?lines[(edgeIndex+lines.Count-1)%lines.Count]:lines[(edgeIndex+1)%lines.Count];
        if(neighbor==null||Math.Abs(neighbor.Dir.Dot(current.Dir))>1e-4)return fallback;
        // Joint cuts extend their mating edge by 0.02 mm.  A residual seam
        // therefore leaves the neighboring locating wall that much shorter
        // than the nominal section edge.
        return Math.Max(0,neighbor.Length-0.02);
    }
    static bool HasReliefMaterial(IApp app,Plate plate,SurfaceBody body,Corner corner,Options options,bool reverse) {
        Relief relief;
        try{relief=Geometry.Relief(corner,options.Diameter,options.Extra,options.Style,reverse);}
        catch(ArgumentException){return true;} // Keep invalid sizes visible for correction.
        var tool=app.TransientBRep.CreateSolidCylinderCone(Coordinates.Point(app,plate.Frame.World(relief.Center,plate.Bottom)),Coordinates.Point(app,plate.Frame.World(relief.Center,plate.Top)),relief.Radius/10,relief.Radius/10,relief.Radius/10);
        app.TransientBRep.DoBoolean(tool,app.TransientBRep.Copy(body),BooleanTypeEnum.kBooleanTypeIntersect);
        return tool.Faces.Count>0&&tool.Volume[0.001]>1e-10;
    }
    static double[] WallSampleDistances(double minWall) {
        double target=Math.Max(0.005,minWall);
        int steps=Math.Max(2,(int)Math.Ceiling(target/0.15));
        var list=new List<double>(steps+2){0.005};
        for(int s=1;s<=steps;s++)list.Add(target*s/steps);
        return list.Distinct().OrderBy(x=>x).ToArray();
    }
    public static Candidate Validate(Plate plate,Corner corner,Options options,double probe=0.05,bool residualSeam=false)=>
        Validate(plate,corner,options,probe,residualSeam,null);
    static Candidate Validate(Plate plate,Corner corner,Options options,double probe,bool residualSeam,V2? preferredWall,V2? openEndWall=null) {
        string id=CornerId(plate,corner.Point);
        bool autoSide=options.Style==ReliefStyle.SideSemicircle&&options.AutoSide&&!options.SideOverrides.ContainsKey(id);
        bool reverse=options.SideFor(id);
        if(autoSide&&openEndWall is {} openAxis) {
            bool useB=Math.Abs(corner.B.Dot(openAxis))>Math.Abs(corner.A.Dot(openAxis));
            double radius=options.Diameter/2+options.Extra;
            if(Geometry.OpenEndRelief(corner,radius,FeatureWriter.ReliefProfileOverlap,Math.Max(0.005,options.MinWall),useB) is {} shape) {
                var openEnd=ValidateDirection(plate,corner,options,useB,probe,id,residualSeam,out _,shape);
                if(openEnd.Invalid==null)return openEnd;
            }
        }
        if(autoSide&&preferredWall is {} axis) {
            bool useB=Math.Abs(corner.B.Dot(axis))>Math.Abs(corner.A.Dot(axis));
            var preferred=ValidateDirection(plate,corner,options,useB,probe,id,residualSeam,out _);
            if(preferred.Invalid==null)return preferred;
        }
        // Put the semicircle along the longer wall first, retaining the short end stop.
        // Explicit batch/per-corner choices keep their requested direction.
        if(autoSide)reverse=corner.SpanB>corner.SpanA;
        var candidate=ValidateDirection(plate,corner,options,reverse,probe,id,residualSeam,out double extraWall);
        if(autoSide) {
            if(candidate.Invalid!=null) {
                var alternative=ValidateDirection(plate,corner,options,!reverse,probe,id,residualSeam,out _);
                if(alternative.Invalid==null)return alternative;
            } else if(extraWall<options.Diameter*0.5) {
                // When bulging perpendicular to the long wall leaves a very thin outer overhang,
                // prefer the adjacent wall if it still retains a solid locating stop and much thicker outer material.
                double altSpan=reverse?corner.SpanA:corner.SpanB;
                double radius=options.Diameter/2+options.Extra;
                if(altSpan-2*radius>=Math.Max(options.MinWall*2,1.0)) {
                    var alternative=ValidateDirection(plate,corner,options,!reverse,probe,id,residualSeam,out double altExtraWall);
                    if(alternative.Invalid==null&&altExtraWall>extraWall+0.5)return alternative;
                }
            }
        }
        return candidate;
    }
    static Candidate ValidateDirection(Plate plate,Corner corner,Options options,bool reverse,double probe,string id,bool residualSeam,
        out double extraWallMargin,Relief? fittedRelief=null) {
        extraWallMargin=0;
        var body=plate.PreviewBody??plate.Baseline??plate.Body;var frame=plate.Frame;
        var p=corner.Point;var bis=(corner.A+corner.B).Unit;double mid=(plate.Bottom+plate.Top)/2;
        Relief? attempted=null;
        bool? Inside(V3 point)=>Coordinates.InsideOrUnknown(body,point);
        try {
            attempted=fittedRelief??Geometry.ReliefShape(corner,options.Diameter,options.Extra,options.Style,reverse);
            bool? opening=Inside(frame.World(p+bis*probe,mid)),root=Inside(frame.World(p-bis*probe,mid));
            if(opening==true||root==false)
                throw new ArgumentException("该位置已不是有效内角，请重新补选。");
            if(opening==null||root==null)throw new ArgumentException(UnknownContainment);
            if(residualSeam&&options.Style==ReliefStyle.SideSemicircle
                &&options.Diameter>Math.Min(corner.SpanA,corner.SpanB)+1e-6)
                throw new ArgumentException("水口超出局部边长，请调整刀具或半圆方向。");
            var relief=fittedRelief??Geometry.Relief(corner,options.Diameter,options.Extra,options.Style,reverse);
            double cutRadius=relief.Radius+(fittedRelief!=null?FeatureWriter.ReliefProfileOverlap:0);
            double testDistance=Math.Max(probe,Math.Min(corner.SpanA,corner.SpanB)*0.2);
            var distances=WallSampleDistances(options.MinWall);
            double minExtra=options.Diameter;
            bool hasKnownWallSample=false;
            foreach(double z in new[]{plate.Bottom+plate.Thickness*0.01,mid,plate.Top-plate.Thickness*0.01}) {
                if(Inside(frame.World(p+bis*testDistance,z))==true)throw new ArgumentException("此处不是贯穿槽，或板厚方向存在阻挡。");
                // A semicircle can fit along a solid edge while the perpendicular stop is only foil.
                foreach(var (ray,other,span) in new[]{(corner.A,corner.B,corner.SpanA),(corner.B,corner.A,corner.SpanB)}) {
                    double along=Math.Min(span*0.5,Math.Max(probe,cutRadius));
                    var wall=p+ray*along;
                    foreach(double distance in distances) {
                        bool? supported=Inside(frame.World(wall-other*distance,z));
                        if(supported==null)throw new ArgumentException(UnknownContainment);
                        if(supported==false)throw new ArgumentException("内角定位边背后的实体厚度不足。");
                    }
                }
                // Sample the material side of the relief rim densely up to MinWall.
                for(int i=0;i<96;i++) {
                    double angle=i*2*Math.PI/96;var direction=new V2(Math.Cos(angle),Math.Sin(angle));
                    var rim=relief.Center+direction*cutRadius;var offset=rim-p;
                    if(offset.Dot(corner.A)>=-0.005&&offset.Dot(corner.B)>=-0.005)continue;
                    foreach(double distance in distances) {
                        var candidatePoint=rim+direction*distance;
                        if(distance>0.01) {
                            var delta=candidatePoint-p;
                            if((offset.Dot(corner.B)<-0.005&&delta.Dot(corner.A)>corner.SpanA-0.02)||
                               (offset.Dot(corner.A)<-0.005&&delta.Dot(corner.B)>corner.SpanB-0.02))continue;
                        }
                        var wallPoint=frame.World(candidatePoint,z);
                        bool? inside=Inside(wallPoint);
                        if(inside==null)continue;
                        hasKnownWallSample=true;
                        if(inside==false) {
                            throw new ArgumentException("水口附近剩余壁厚不足，或板厚方向存在阻挡。");
                        }
                    }
                    if(z==mid) {
                        double cleared=0;
                        foreach(double extra in new[]{0.25,0.5,1.0,options.Diameter}) {
                            var probePoint=rim+direction*(Math.Max(0.005,options.MinWall)+extra);
                            var delta=probePoint-p;
                            if((offset.Dot(corner.B)<-0.005&&delta.Dot(corner.A)>corner.SpanA-0.02)||
                               (offset.Dot(corner.A)<-0.005&&delta.Dot(corner.B)>corner.SpanB-0.02)) {
                                cleared=options.Diameter;break;
                            }
                            if(Inside(frame.World(probePoint,mid))==false)break;
                            cleared=extra;
                        }
                        minExtra=Math.Min(minExtra,cleared);
                    }
                }
            }
            if(!hasKnownWallSample)throw new ArgumentException(UnknownContainment);
            extraWallMargin=minExtra;
            return new(id,plate,corner,relief){Attempted=attempted};
        }catch(COMException e){
            return FailedCorner(plate,corner,id,e,attempted);
        }catch(ArgumentException e){
            return new(id,plate,corner,null,e.Message){Attempted=attempted};
        }
    }
}
