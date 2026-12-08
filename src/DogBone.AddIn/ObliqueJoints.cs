using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;

namespace DogBone.AddIn;

public static partial class JointPlanner {
    sealed record ObliqueEnd(Plate Plate,V3 Across,int Root,double End,double Half,double Start,double Stop) {
        public double Tip=>Root*End; // measured in the direction into the remaining stock
        public V2[] Profile(IApp app,ObliqueSection seam,double start,double stop,double low,double high) {
            V2 At(double t,double q)=>Plate.Frame.Project(Coordinates.Local(app,Plate,seam.Origin+seam.Along*t+Across*(Root*q)));
            V2[] points=[At(start,low),At(stop,low),At(stop,high),At(start,high)];
            if((points[1]-points[0]).Cross(points[3]-points[0])<0)Array.Reverse(points);
            return points;
        }
    }

    static List<ObliqueEnd> ObliqueEnds(Plate plate,List<SkinEdge> edges,ObliqueSection seam,V3 across,double half) {
        var walls=new List<ObliqueEnd>();
        // Allow a protruding tip within one full engagement width beyond the far skin.
        // A longer continuation through the intersection is not a local end to cut off.
        var faces=edges.Where(e=>e.Outer&&Math.Abs(e.Outward.Dot(across))>1-1e-8)
            .Select(e=>(e.Top,Root:e.Outward.Dot(across)>0?-1:1,End:(e.Start-seam.Origin).Dot(across),
                EndAtStop:(e.End-seam.Origin).Dot(across),A:e.Start.Dot(seam.Along),B:e.End.Dot(seam.Along)))
            .Where(e=>Math.Abs(e.End-e.EndAtStop)<=StraightEdgeTolerance&&e.Root*e.End<=half+CoincidenceTolerance&&
                e.Root*e.End>=-3*half-CoincidenceTolerance).ToList();
        foreach(var top in faces.Where(e=>e.Top))foreach(var bottom in faces.Where(e=>!e.Top)) {
            if(top.Root!=bottom.Root||Math.Abs(top.End-bottom.End)>StraightEdgeTolerance)continue;
            double lo=Math.Max(Math.Min(top.A,top.B),Math.Min(bottom.A,bottom.B));
            double hi=Math.Min(Math.Max(top.A,top.B),Math.Max(bottom.A,bottom.B));
            if(hi-lo>0.1)walls.Add(new(plate,across,top.Root,top.End,half,lo,hi));
        }
        var merged=new List<ObliqueEnd>();
        foreach(var wall in walls.OrderBy(e=>e.Root).ThenBy(e=>Math.Round(e.End,6)).ThenBy(e=>e.Start)) {
            var prev=merged.LastOrDefault();
            if(prev!=null&&prev.Root==wall.Root&&Math.Abs(prev.End-wall.End)<=StraightEdgeTolerance&&wall.Start<=prev.Stop+StraightEdgeTolerance)
                merged[^1]=prev with{Stop=Math.Max(prev.Stop,wall.Stop)};
            else merged.Add(wall);
        }
        return merged;
    }

    static void BuildObliquePair(IApp app,Plate a,Plate b,V3 na,V3 nb,Options o,Func<Plate,List<SkinEdge>> edgesFor,
        List<ObstacleBody> obstacles,List<RectCut> result,List<string> notes) {
        if(a.Placement==null&&b.Placement==null) {
            var boxA=(a.Baseline??a.Body).RangeBox.Copy();
            boxA.Expand(CoincidenceTolerance/10);
            if(boxA.IsDisjoint((b.Baseline??b.Body).RangeBox))return;
        }
        V3 Mid(Plate p)=>Coordinates.World(app,p,p.Frame.World(default,(p.Bottom+p.Top)/2));
        var seam=new ObliqueSection(Mid(a),na,a.Thickness,Mid(b),nb,b.Thickness);
        var endsA=ObliqueEnds(a,edgesFor(a),seam,seam.AcrossA,seam.HalfA);
        if(endsA.Count==0)return;
        var endsB=ObliqueEnds(b,edgesFor(b),seam,seam.AcrossB,seam.HalfB);
        var contacts=new List<(ObliqueEnd A,ObliqueEnd B,ContactSpan Span)>();
        bool Inside(Plate p,V3 world)=>Coordinates.Inside(p.Baseline??p.Body,Coordinates.Local(app,p,world));
        foreach(var ea in endsA)foreach(var eb in endsB) {
            var start=Math.Max(ea.Start,eb.Start);var stop=Math.Min(ea.Stop,eb.Stop);
            if(stop-start<=0.1)continue;
            if(seam.ContactPoint(ea.End,ea.Root,eb.End,eb.Root) is not {} witness)continue;
            bool Supported(double t) {
                var shift=seam.Along*t;
                var p=witness+shift;
                if(!Inside(a,p)||!Inside(b,p))return false;
                var basePoint=seam.Origin+shift;
                return Inside(a,basePoint+ea.Across*(ea.Root*(ea.Half+0.02)))&&
                       Inside(b,basePoint+eb.Across*(eb.Root*(eb.Half+0.02)));
            }
            foreach(var interval in FindSegments(start,stop,true,Supported))
                contacts.Add((ea,eb,new(interval.Start,interval.End)));
        }
        var usableContacts=new List<(ObliqueEnd A,ObliqueEnd B,ContactSpan Span)>();
        foreach(var contact in contacts) {
            if(contacts.Any(other=>(other.A.Root!=contact.A.Root||other.B.Root!=contact.B.Root||
                Math.Abs(other.A.End-contact.A.End)>CoincidenceTolerance||Math.Abs(other.B.End-contact.B.End)>CoincidenceTolerance)&&
                Math.Min(other.Span.End,contact.Span.End)>Math.Max(other.Span.Start,contact.Span.Start)+CoincidenceTolerance)) {
                notes.Add(a.BodyName+" / "+b.BodyName+"：斜交处有多个可能的板端，无法确定保留方向。");
                continue;
            }
            usableContacts.Add(contact);
        }
        if(o.UseWholeTabSeam&&usableContacts.Count>0) {
            var bounds=new Bounds(usableContacts.Min(c=>c.Span.Start),usableContacts.Max(c=>c.Span.End));
            double radius=o.WithDogBones?o.Diameter/2+o.Extra:0;
            double web=Math.Max(0.05,o.MinWall);
            double stop=JointIntegrity.EndStopReserve(o.Clearance,web,radius);
            double shoulder=o.Margin==0&&!o.UseMaxSegmentLength&&o.Count is >=1 and <=100?(bounds.Hi-bounds.Lo)/(2*o.Count+1):0;
            var spans=usableContacts.SelectMany((c,index)=>ClearObliqueSpans(app,seam,c.A,c.B,c.Span,obstacles,o.Clearance,notes)
                .Select(span=>(Contact:index,Span:span))).ToList();
            var windows=spans.Select(s=>(Math.Max(s.Span.Start+stop,bounds.Lo+shoulder),Math.Min(s.Span.End-stop,bounds.Hi-shoulder))).ToList();
            double gap=Layouts.MinimumTabSpan(o.Clearance,web,o.Style==ReliefStyle.Bisector?radius:0);
            var placed=PlaceTabSeam(a,b,o,windows,bounds,Math.Max(2*radius,gap),gap);
            var tabsByContact=placed.ToLookup(t=>spans[t.Window].Contact,t=>t.Tab);
            for(int index=0;index<usableContacts.Count;index++) {
                var contact=usableContacts[index];
                double start=contact.Span.Start;
                var tabs=tabsByContact[index].Select(t=>new Tab(t.Start-start,t.End-start,t.SlotStart-start,t.SlotEnd-start)).ToList();
                AddObliqueLayout(app,seam,contact.A,contact.B,contact.Span,o,result,notes,tabs,bounds);
            }
            notes.Add(a.BodyName+" / "+b.BodyName+$"：整条斜交接缝共 {placed.Count} 个榫头。");
        }else foreach(var contact in usableContacts) {
            var spans=ClearObliqueSpans(app,seam,contact.A,contact.B,contact.Span,obstacles,o.Clearance,notes);
            foreach(var span in spans)AddObliqueLayout(app,seam,contact.A,contact.B,span,o,result,notes);
        }
    }

    static List<ContactSpan> ClearObliqueSpans(IApp app,ObliqueSection seam,ObliqueEnd a,ObliqueEnd b,
        ContactSpan span,List<ObstacleBody> obstacles,double clearance,List<string> notes) {
        var spans=new List<ContactSpan>{span};
        string keyA=Session.PlateKey(a.Plate),keyB=Session.PlateKey(b.Plate);
        var others=obstacles.Where(x=>x.Key!=keyA&&x.Key!=keyB).ToList();
        if(others.Count==0)return spans;
        var brep=app.TransientBRep;var tg=app.TransientGeometry;
        var frame=tg.CreateMatrix();
        frame.SetCoordinateSystem(tg.CreatePoint(),Coordinates.Unit(app,seam.AcrossA).AsVector(),
            Coordinates.Unit(app,seam.Along.Cross(seam.AcrossA)).AsVector(),Coordinates.Unit(app,seam.Along).AsVector());
        frame.Invert();
        foreach(var end in new[]{a,b}) {
            var footprint=end.Profile(app,seam,span.Start,span.End,Math.Min(-end.Half,end.Tip),end.Half+clearance/seam.Sine);
            var tool=SolidOps.Tool(app,new(end.Plate,false,footprint));
            if(end.Plate.Placement!=null)brep.Transform(tool,end.Plate.Placement);
            foreach(var other in others) {
                if(other.Body.Faces.Count==0)continue;
                if(other.Placement==null&&other.Body.RangeBox.IsDisjoint(tool.RangeBox))continue;
                var stock=brep.Copy(other.Body);
                if(other.Placement!=null) {
                    brep.Transform(stock,other.Placement);
                    if(stock.RangeBox.IsDisjoint(tool.RangeBox))continue;
                }
                brep.DoBoolean(stock,brep.Copy(tool),BooleanTypeEnum.kBooleanTypeIntersect);
                if(stock.Faces.Count==0||stock.Volume[0.001]<1e-10)continue;
                brep.Transform(stock,frame);
                var shells=stock.FaceShells.Cast<FaceShell>().Where(s=>!s.IsVoid).ToArray();
                foreach(var shell in shells) {
                    var box=shells.Length==1?stock.PreciseRangeBox:shell.RangeBox;
                    var remaining=JointIntegrity.SplitByBlocker(spans,box.MinPoint.Z*10,box.MaxPoint.Z*10,clearance);
                    if(!spans.SequenceEqual(remaining))notes.Add(a.Plate.BodyName+" / "+b.Plate.BodyName+"：邻板 "+other.Name+" 占用部分接缝。");
                    spans=remaining;
                    if(spans.Count==0)return spans;
                }
            }
        }
        return spans;
    }

    static void AddObliqueLayout(IApp app,ObliqueSection seam,ObliqueEnd a,ObliqueEnd b,ContactSpan span,
        Options o,List<RectCut> result,List<string> notes,IReadOnlyList<Tab>? fittedTabs=null,Bounds? wholeSeam=null) {
        double length=span.End-span.Start;
        int count=fittedTabs?.Count??0;double margin=0;
        if(fittedTabs==null) {
            double radius=o.WithDogBones?o.Diameter/2+o.Extra:0;
            double web=Math.Max(0.05,o.MinWall);
            var quantities=o.UseMaxSegmentLength?Enumerable.Range(1,100):Enumerable.Range(1,o.Count).Reverse();
            foreach(int n in quantities) {
                if(o.Kind==JointKind.Fingers&&n<2)continue;
                double m=o.Margin;
                if(o.Kind==JointKind.Tabs) {
                    double shoulder=m>0?m:length/(2*n+1);
                    m=Math.Max(shoulder,JointIntegrity.EndStopReserve(o.Clearance,web,radius));
                }
                double w=(length-2*m)/(o.Kind==JointKind.Tabs?2*n-1:n);
                double retained=Math.Max(2*radius,Layouts.MinimumTabSpan(o.Clearance,web,o.Style==ReliefStyle.Bisector?radius:0));
                if(w<=2*o.Clearance+0.1||w+1e-8<retained)continue;
                if(o.UseMaxSegmentLength&&w+(o.Kind==JointKind.Fingers?m:0)>o.MaxSegmentLength+1e-8)continue;
                count=n;margin=m;break;
            }
            if(count==0) {
                notes.Add(a.Plate.BodyName+" / "+b.Plate.BodyName+"：斜交接缝的可用长度不足，请调整刀具、数量或端部预留。");
                return;
            }
        }
        var c=new Connection(length,-b.Half,b.Half,-a.Half,a.Half,1,1);
        var regions=Joints.Build(c,o.Kind,count,margin,o.Clearance,o.Kind==JointKind.Fingers&&o.Swap,null,null,0,0,fittedTabs);
        V3 At(double t)=>seam.Origin+seam.Along*t;
        var pair=new[]{Session.PlateKey(a.Plate),Session.PlateKey(b.Plate)}.Order(StringComparer.Ordinal);
        string connection=o.Kind+":oblique:"+string.Join("|",pair)+":"+SpatialKey(At(wholeSeam?.Lo??span.Start))+";"+SpatialKey(At(wholeSeam?.Hi??span.End));
        var ids=regions.Where(r=>r.Join&&r.JointIndex>=0).ToDictionary(r=>r.JointIndex,r=>connection+":"+SpatialKey(At(span.Start+(r.Start+r.End)/2)));
        void Strip(ObliqueEnd end,bool join,double low,double high) {
            result.Add(new(end.Plate,join,end.Profile(app,seam,span.Start,span.End,low,high)){ConnectionId=connection});
        }
        foreach(var end in new[]{a,b})
            if(end.Tip< -end.Half-StraightEdgeTolerance)Strip(end,false,end.Tip-0.02,-end.Half);
        // A touching receiver also needs stock for the shoulders on either side of an open mortise.
        if(o.Kind==JointKind.Tabs&&count>0&&a.Tip> -a.Half+StraightEdgeTolerance)Strip(a,true,-a.Half,a.Tip+0.02);
        foreach(var region in regions) {
            var end=region.Plate==0?a:b;
            double lo=span.Start+region.Start,hi=span.Start+region.End;
            double across=end.Half;
            if(!region.Join&&o.Kind==JointKind.Tabs&&region.Plate==0)across+=o.Clearance/seam.Sine;
            var points=end.Profile(app,seam,lo,hi,-end.Half,across);
            V2[]? addition=null;
            if(region.Join) {
                addition=end.Tip> -end.Half+StraightEdgeTolerance?
                    end.Profile(app,seam,lo,hi,-end.Half,end.Tip+0.02):[];
            }
            var along=(points[1]-points[0]).Unit;
            bool shoulder=(end==b)^(o.Kind==JointKind.Fingers&&o.Swap);
            result.Add(new(end.Plate,region.Join,points){ConnectionId=connection,JointId=region.JointIndex<0?"":ids[region.JointIndex],
                Addition=addition,PreferredReliefAxis=shoulder?along:new V2(-along.Y,along.X)});
        }
        notes.Add(a.Plate.BodyName+" / "+b.Plate.BodyName+$"：斜交接缝 {length:F2} mm，主面法线夹角 {seam.NormalAngleDegrees:F2}°，"+
            $"板厚 {a.Plate.Thickness:F2} / {b.Plate.Thickness:F2} mm，板面内接合深度 {2*a.Half:F2} / {2*b.Half:F2} mm，"+
            (o.Kind==JointKind.Tabs?$"该段 {count} 个榫头。":$"{count} 个齿段。"));
        foreach(var end in new[]{a,b}) {
            double change=end.Tip+end.Half;
            string tip=Math.Abs(change)<=StraightEdgeTolerance?"保留段已到位":
                change>0?$"保留段补长 {change:F2} mm":$"保留段修短 {-change:F2} mm";
            double recess=end.Half-end.Tip+(end==a&&o.Kind==JointKind.Tabs?o.Clearance/seam.Sine:0);
            notes.Add($"{end.Plate.BodyName}：从当前板端量起，{tip}，退让段切入 {Math.Max(0,recess):F2} mm。");
        }
    }
}
