using System.Text.Json.Serialization;
namespace DogBone.Core;

public readonly record struct V2(double X,double Y) {
    public static V2 operator +(V2 a,V2 b)=>new(a.X+b.X,a.Y+b.Y);
    public static V2 operator -(V2 a,V2 b)=>new(a.X-b.X,a.Y-b.Y);
    public static V2 operator *(V2 a,double s)=>new(a.X*s,a.Y*s);
    [JsonIgnore] public double Length=>Math.Sqrt(X*X+Y*Y);
    [JsonIgnore] public V2 Unit {
        get {
            double length=Length;
            if(!double.IsFinite(length)||length<1e-12)throw new InvalidOperationException("零长度或非有限向量无法归一化。");
            return this*(1/length);
        }
    }
    public double Dot(V2 b)=>X*b.X+Y*b.Y;
    public double Cross(V2 b)=>X*b.Y-Y*b.X;
    public override string ToString()=>FormattableString.Invariant($"({X:G}, {Y:G})");
}
public readonly record struct V3(double X,double Y,double Z) {
    public static V3 operator +(V3 a,V3 b)=>new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
    public static V3 operator -(V3 a,V3 b)=>new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
    public static V3 operator *(V3 a,double s)=>new(a.X*s,a.Y*s,a.Z*s);
    [JsonIgnore] public double Length=>Math.Sqrt(Dot(this));
    [JsonIgnore] public V3 Unit {
        get {
            double length=Length;
            if(!double.IsFinite(length)||length<1e-12)throw new InvalidOperationException("零长度或非有限向量无法归一化。");
            return this*(1/length);
        }
    }
    public double Dot(V3 b)=>X*b.X+Y*b.Y+Z*b.Z;
    public V3 Cross(V3 b)=>new(Y*b.Z-Z*b.Y,Z*b.X-X*b.Z,X*b.Y-Y*b.X);
    public override string ToString()=>FormattableString.Invariant($"({X:G}, {Y:G}, {Z:G})");
}
public record Corner(V2 Point,V2 A,V2 B,double SpanA,double SpanB);
public enum ReliefStyle { Bisector, SideSemicircle }
public record Relief(V2 Center,double Radius);
public static class Geometry {
    public static List<Corner> Corners(IReadOnlyList<V2> p,bool hole) {
        double area=Enumerable.Range(0,p.Count).Sum(i=>p[i].Cross(p[(i+1)%p.Count]));
        var found=new List<Corner>();
        for(int i=0;i<p.Count;i++) {
            var a=p[(i+p.Count-1)%p.Count]-p[i]; var b=p[(i+1)%p.Count]-p[i];
            if(a.Length<1e-6||b.Length<1e-6||Math.Abs(a.Unit.Dot(b.Unit))>1e-4) continue;
            bool convex=(-a.Cross(b))*area>0;
            if(convex==hole) found.Add(new(p[i],a.Unit,b.Unit,a.Length,b.Length));
        }
        return found;
    }
    public static Relief ReliefShape(Corner c,double diameter,double extra,ReliefStyle style,bool reverse=false) {
        if(diameter<=0||extra<0||!double.IsFinite(diameter+extra)) throw new ArgumentException("刀具直径须大于零，余量须非负。");
        double r=diameter/2+extra;
        var dir=style==ReliefStyle.Bisector?(c.A+c.B).Unit:reverse?c.B:c.A;
        return new(c.Point+dir*r,r);
    }
    public static Relief Relief(Corner c,double diameter,double extra,ReliefStyle style,bool reverse=false) {
        var shape=ReliefShape(c,diameter,extra,style,reverse);
        double r=shape.Radius;var dir=(shape.Center-c.Point)*(1/r);
        // Check the circle's projected reach along each wall, not its full diameter
        // against both spans. A bisector relief fits a shallow shoulder more closely.
        if(r*(1+dir.Dot(c.A))>c.SpanA+1e-6||r*(1+dir.Dot(c.B))>c.SpanB+1e-6)
            throw new ArgumentException("水口超出局部边长，请调整刀具或半圆方向。");
        return shape;
    }
    public static bool HasFittingDirection(Corner c,double diameter,double extra,ReliefStyle style) {
        static bool Fits(Corner corner,double toolDiameter,double allowance,ReliefStyle reliefStyle,bool reverse) {
            try { Relief(corner,toolDiameter,allowance,reliefStyle,reverse); return true; }
            catch(ArgumentException) { return false; }
        }
        return Fits(c,diameter,extra,style,false)
            || (style==ReliefStyle.SideSemicircle&&Fits(c,diameter,extra,style,true));
    }
    public static Relief? OpenEndRelief(Corner corner,double radius,double profileOverlap,double minWall,bool reverse) {
        double along=reverse?corner.SpanB:corner.SpanA;
        double across=reverse?corner.SpanA:corner.SpanB;
        double cuttingRadius=radius+profileOverlap;
        double distance=Math.Min(radius,along-minWall-cuttingRadius-0.001);
        if(distance<=0)return null;
        // Keep the same tool radius and let its circle extend slightly past the
        // corner when necessary. Check the remaining straight wall in both axes.
        double reach=Math.Sqrt(Math.Max(0,cuttingRadius*cuttingRadius-distance*distance));
        if(across-reach<minWall)return null;
        return new(corner.Point+(reverse?corner.B:corner.A)*distance,radius);
    }
    public static V2? LineIntersection(V2 p,V2 a,V2 q,V2 b) {
        double d=a.Cross(b); return Math.Abs(d)<1e-9?null:p+a*((q-p).Cross(b)/d);
    }
    // Compute transverse [Lo, Hi] along 'axis' for vertices and straight edges crossing [spanLo, spanHi] along 'along'.
    // A long straight board edge whose endpoints lie outside [spanLo, spanHi] has no interior vertices,
    // so clipping edge segments prevents interior window holes from masquerading as the board's outer boundary.
    public static (double Lo,double Hi) ClippedRange(IEnumerable<V3> vertices,IEnumerable<(V3 Start,V3 End)> edges,
        V3 axis,V3 along,double spanLo,double spanHi,double tolerance=1.0) {
        double minAlong=spanLo-tolerance,maxAlong=spanHi+tolerance;
        double lo=double.PositiveInfinity,hi=double.NegativeInfinity;
        void Include(V3 p){double v=p.Dot(axis);if(v<lo)lo=v;if(v>hi)hi=v;}
        foreach(var v in vertices) {
            double s=v.Dot(along);
            if(s>=minAlong&&s<=maxAlong)Include(v);
        }
        foreach(var (a,b) in edges) {
            double sa=a.Dot(along),sb=b.Dot(along);
            if((sa<minAlong&&sb<minAlong)||(sa>maxAlong&&sb>maxAlong))continue;
            double ds=sb-sa;
            if(Math.Abs(ds)<1e-9){Include(a);Include(b);continue;}
            double t0=Math.Clamp((minAlong-sa)/ds,0,1),t1=Math.Clamp((maxAlong-sa)/ds,0,1);
            Include(a+(b-a)*t0);
            Include(a+(b-a)*t1);
        }
        if(lo<=hi)return (lo,hi);
        foreach(var v in vertices)Include(v);
        return (lo,hi);
    }
    // Longest continuous part of a straight mating wall left after all circular cuts.
    // Tangent circles touch a corner but do not remove a finite wall interval.
    public static double RemainingWallLength(V2 start,V2 end,IEnumerable<Relief> reliefs) {
        double length=(end-start).Length;if(length<1e-9)return 0;
        var direction=(end-start).Unit;var cuts=new List<(double Start,double End)>();
        foreach(var r in reliefs) {
            var delta=r.Center-start;double along=delta.Dot(direction),across=delta.Cross(direction);
            double square=r.Radius*r.Radius-across*across;
            if(square<=1e-10)continue;
            double half=Math.Sqrt(square),lo=Math.Max(0,along-half),hi=Math.Min(length,along+half);
            if(hi>lo+1e-8)cuts.Add((lo,hi));
        }
        double cursor=0,longest=0;
        foreach(var cut in cuts.OrderBy(c=>c.Start)) {
            longest=Math.Max(longest,cut.Start-cursor);cursor=Math.Max(cursor,cut.End);
        }
        return Math.Max(longest,length-cursor);
    }
}
public record Tab(double Start,double End,double SlotStart,double SlotEnd);
public record Finger(double Start,double End,int Owner);
public static partial class Layouts {
    static double Validate(double length,int count,double startMargin,double endMargin,double clearance) {
        if(!double.IsFinite(length+startMargin+endMargin+clearance)||count<1||startMargin<0||endMargin<0||clearance<0||length<=startMargin+endMargin) throw new ArgumentException("连接长度、数量、端部余量或间隙无效。");
        return length-startMargin-endMargin;
    }
    public static double BisectorProtrusion(double radius)=>radius<=0?0:radius*(1-Math.Sqrt(0.5));
    public static double MinimumTabSpan(double clearance,double minBridge,double bisectorRadius=0) {
        double bridge=Math.Max(0,minBridge);
        return 2*clearance+2*BisectorProtrusion(bisectorRadius)+bridge;
    }
    public static int MaxFittingTabCount(double usableLength,double clearance,double minTabWidth,double minBridge,double bisectorRadius=0) {
        if(!double.IsFinite(usableLength)||usableLength<=0)return 0;
        double singleMin=Math.Max(2*clearance+0.1,minTabWidth);
        if(usableLength<=singleMin)return 0;
        double multiSpanMin=Math.Max(singleMin,MinimumTabSpan(clearance,minBridge,bisectorRadius));
        if(usableLength<3*multiSpanMin)return 1;
        return Math.Max(1,(int)Math.Floor((usableLength/multiSpanMin+1)/2+1e-9));
    }
    public static List<Tab> Tabs(double length,int count,double margin,double clearance)=>Tabs(length,count,margin,margin,clearance);
    public static List<Tab> Tabs(double length,int count,double startMargin,double endMargin,double clearance,double minBridge=0,double bisectorRadius=0) {
        var w=Validate(length,count,startMargin,endMargin,clearance)/(2*count-1);
        if(w<=2*clearance+0.1) throw new ArgumentException("榫宽过小。");
        if(count>1&&minBridge>0&&w+1e-9<MinimumTabSpan(clearance,minBridge,bisectorRadius))
            throw new ArgumentException("相邻榫眼间隔梁过窄，请减少榫头数量、减小刀具或增大连接长度。");
        return Enumerable.Range(0,count).Select(i=>new Tab(startMargin+2*i*w,startMargin+(2*i+1)*w,startMargin+2*i*w-clearance,startMargin+(2*i+1)*w+clearance)).ToList();
    }
    public static List<Tab> FitTabsToWindows(IReadOnlyList<Tab> nominal,IReadOnlyList<(double Start,double End)> windows,
        double clearance,double minWidth,double minBridge,double bisectorRadius)=>
        FitTabsToWindows(nominal,windows,clearance,minWidth,minBridge,bisectorRadius,0);
    public static List<Tab> FitTabsToWindows(IReadOnlyList<Tab> nominal,IReadOnlyList<(double Start,double End)> windows,
        double clearance,double minWidth,double minBridge,double bisectorRadius,double minGap) {
        var result=new List<Tab>();
        double halfGap=Math.Max(minGap,MinimumTabSpan(clearance,minBridge,bisectorRadius))/2;
        for(int i=0;i<nominal.Count;i++) {
            var tab=nominal[i];
            double center=(tab.Start+tab.End)/2;
            double left=i==0?tab.Start:(nominal[i-1].End+tab.Start)/2+halfGap;
            double right=i==nominal.Count-1?tab.End:(tab.End+nominal[i+1].Start)/2-halfGap;
            Tab? best=null;double nearest=double.PositiveInfinity;
            foreach(var window in windows) {
                double lo=Math.Max(left,window.Start),hi=Math.Min(right,window.End);
                double width=Math.Min(tab.End-tab.Start,hi-lo);
                if(width<=2*clearance+0.1||width+1e-9<minWidth)continue;
                double start=Math.Clamp(center-width/2,lo,Math.Max(lo,hi-width));
                double distance=Math.Abs(start+width/2-center);
                if(distance>=nearest)continue;
                nearest=distance;best=new Tab(start,start+width,start-clearance,start+width+clearance);
            }
            if(best!=null)result.Add(best);
        }
        return result;
    }
    public static List<Finger> Fingers(double length,int count,double margin,double clearance)=>Fingers(length,count,margin,margin,clearance);
    public static List<Finger> Fingers(double length,int count,double startMargin,double endMargin,double clearance) {
        var w=Validate(length,count,startMargin,endMargin,clearance)/count;
        if(count<2||w<=2*clearance+0.1) throw new ArgumentException("齿宽过小或分段不足。");
        return Enumerable.Range(0,count).Select(i=>new Finger(startMargin+i*w,startMargin+(i+1)*w,i%2)).ToList();
    }
}
public class SelectionState {
    public HashSet<string> Automatic {get;set;}=[];
    public HashSet<string> Added {get;set;}=[];
    public HashSet<string> Excluded {get;set;}=[];
    public void Refresh(IEnumerable<string> automaticIds,IEnumerable<string>? manualIds=null) {
        Automatic=automaticIds.ToHashSet();
        var available=manualIds==null?Automatic:Automatic.Union(manualIds).ToHashSet();
        Added.IntersectWith(available);
        Excluded.IntersectWith(available);
    }
    public void Click(string id,bool ctrl) {
        if(ctrl){Excluded.Add(id);Added.Remove(id);} else {Excluded.Remove(id);Added.Add(id);}
    }
    public bool Enabled(string id)=>!Excluded.Contains(id)&&(Automatic.Contains(id)||Added.Contains(id));
    [JsonIgnore] public IEnumerable<string> EnabledIds=>Automatic.Union(Added).Where(Enabled);
}
public record Frame(V3 Origin,V3 U,V3 V,V3 N) {
    public static Frame Create(V3 origin,V3 normal) {
        var n=normal.Unit; var reference=Math.Abs(n.X)<0.8?new V3(1,0,0):new V3(0,1,0);
        var u=(reference-n*n.Dot(reference)).Unit;
        return new(origin,u,n.Cross(u),n);
    }
    public V3 World(V2 p,double z=0)=>Origin+U*p.X+V*p.Y+N*z;
    public V2 Project(V3 p)=>new((p-Origin).Dot(U),(p-Origin).Dot(V));
    public double Depth(V3 p)=>(p-Origin).Dot(N);
}
