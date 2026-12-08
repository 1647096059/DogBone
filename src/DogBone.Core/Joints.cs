namespace DogBone.Core;

public enum JointKind { Tabs, Fingers }
public record JointRegion(int Plate, bool Join, double Start, double End, double AcrossStart, double AcrossEnd) {
    public int JointIndex {get;init;}=-1;
}
// Coordinates: S is the connection axis; each plate's across axis is its partner's normal.
public record Connection(double Length, double A0, double A1, double B0, double B1, int SourceSide, int ReceiverSide);
public static class Joints {
    public static int CountForMaximum(JointKind kind,double length,double margin,double maximum)=>CountForMaximum(kind,length,margin,margin,maximum);
    public static int CountForMaximum(JointKind kind,double length,double startMargin,double endMargin,double maximum) {
        if(!double.IsFinite(length+startMargin+endMargin+maximum)||startMargin<0||endMargin<0||length<=startMargin+endMargin||maximum<=0)
            throw new ArgumentException("连接长度、两端预留或最大段长无效。");
        double usable=length-startMargin-endMargin;
        if(kind==JointKind.Fingers&&maximum<=Math.Max(startMargin,endMargin))
            throw new ArgumentException("指接最大段长必须大于两端预留，才能容纳首尾齿段。");
        // Outside fingers include the end reserve; tabs and their intervening gaps
        // share the interior width. Clearance belongs to cuts, not nominal segments.
        double required=kind==JointKind.Fingers?usable/(maximum-Math.Max(startMargin,endMargin)):(usable/maximum+1)/2;
        double count=Math.Max(kind==JointKind.Fingers?2:1,Math.Ceiling(required-1e-10));
        if(count>100)throw new ArgumentException("按最大段长计算超过 100 个 / 段，请增大最大段长。");
        return (int)count;
    }
    public static List<JointRegion> Build(Connection c, JointKind kind, int count, double margin, double clearance, bool swap,
        double? startMarginOverride=null,double? endMarginOverride=null,double minBridge=0,double bisectorRadius=0)=>
        Build(c,kind,count,margin,clearance,swap,startMarginOverride,endMarginOverride,minBridge,bisectorRadius,null);
    public static List<JointRegion> Build(Connection c,JointKind kind,int count,double margin,double clearance,bool swap,
        double? startMarginOverride,double? endMarginOverride,double minBridge,double bisectorRadius,IReadOnlyList<Tab>? fittedTabs) {
        if(!double.IsFinite(c.A0+c.A1+c.B0+c.B1)||c.A1<=c.A0||c.B1<=c.B0
            ||c.SourceSide is not (-1 or 1)||c.ReceiverSide is < -1 or > 1)
            throw new ArgumentException("连接板厚或方向无效。");
        double startMargin=startMarginOverride??margin,endMargin=endMarginOverride??margin;
        if(startMargin<0||endMargin<0)throw new ArgumentException("连接端部预留不能为负数。");
        var r=new List<JointRegion>();
        int index=-1,next=0;
        void Add(int plate,bool join,double start,double end) {
            if(end-start<1e-6)return;
            double lo=plate==0?c.B0:c.A0,hi=plate==0?c.B1:c.A1;
            int side=plate==0?c.ReceiverSide:c.SourceSide;
            if(join) {
                if(side>=0)hi+=0.02;
                if(side<=0)lo-=0.02;
            }
            else if(kind==JointKind.Tabs&&plate==0){lo-=clearance;hi+=clearance;}
            r.Add(new(plate,join,start,end,lo,hi){JointIndex=index});
        }
        if(kind==JointKind.Tabs) {
            var tabs=fittedTabs??Layouts.Tabs(c.Length,count,startMargin,endMargin,clearance,minBridge,bisectorRadius);
            double end=0;
            foreach(var tab in tabs) {
                Add(1,false,end,tab.Start);
                index=next++;
                Add(1,true,tab.Start,tab.End);
                Add(0,false,tab.SlotStart,tab.SlotEnd);
                index=-1;
                end=tab.End;
            }
            Add(1,false,end,c.Length);
        }else {
            if(Math.Abs(c.ReceiverSide)!=1)throw new ArgumentException("指接需要两块板的端部相接，不能用于 T 形穿接。");
            var fingers=Layouts.Fingers(c.Length,count,startMargin,endMargin,clearance);
            for(int i=0;i<fingers.Count;i++) {
                var f=fingers[i];
                index=next++;
                int owner=swap?1-f.Owner:f.Owner;
                // End reserve widens the outside fingers; removing it from both
                // boards creates empty shoulders and spurious machining corners.
                double start=i==0?0:f.Start,end=i==fingers.Count-1?c.Length:f.End;
                Add(owner,true,start,end);
                Add(1-owner,false,Math.Max(0,start-clearance),Math.Min(c.Length,end+clearance));
            }
        }
        return r;
    }
}
public readonly record struct ContactSpan(double Start,double End,bool CappedStart=false,bool CappedEnd=false) {
    public int? ReceiverSide {get;init;}
    public double? ReceiverEdge {get;init;}
}
public readonly record struct ParallelWebCheck(bool Valid,double MinParallelWeb,bool NeedsClosedEndBridge,string? Error=null);
public static class JointIntegrity {
    public static double EndStopReserve(double clearance,double minWall,double reliefRadius) {
        double wall=Math.Max(0.05,minWall),r=Math.Max(0,reliefRadius);
        return clearance+Math.Max(2*r+wall,r+(2*r+wall)/Math.Sqrt(2));
    }
    // Evaluate whether a T-joint mortise leaves an unusably thin parallel outer edge
    // or a narrow overhang that would become a fragile cantilever if cut open at the end.
    public static ParallelWebCheck EvaluateParallelWebs(int receiverSide,double slabLo,double slabHi,
        double extentLo,double extentHi,double clearance,double minWall,double plateThickness) {
        if(receiverSide!=0)return new(true,double.PositiveInfinity,false);
        double leftWeb=(slabLo-clearance)-extentLo;
        double rightWeb=extentHi-(slabHi+clearance);
        double minWeb=Math.Min(leftWeb,rightWeb);
        double required=Math.Max(0.5,minWall);
        if(minWeb+1e-6<required)
            return new(false,minWeb,true,$"榫眼距平行板边过近（净壁厚 {Math.Max(0,minWeb):F2} mm < {required:F2} mm），请改为贴边齐平或内移插板");
        double cantileverLimit=Math.Max(2.5*Math.Max(0.5,plateThickness),6.0);
        return new(true,minWeb,minWeb<cantileverLimit);
    }
    // Distinguish a true free outer board edge from an internal mortise/notch cutout:
    // if the source board itself keeps running across the gap, the contact ended against
    // a cutout in the receiving board rather than at a free terminal edge.
    public static bool IsOpenBoardEnd(bool atGlobalBoardLimit,bool hasMaterialImmediatelyBeyond,bool sourceContinuesAcrossGap) {
        if(sourceContinuesAcrossGap)return false;
        return atGlobalBoardLimit||!hasMaterialImmediatelyBeyond;
    }
    public static double SeamEndTolerance(double clearance)=>Math.Max(0.25,2*Math.Max(0,clearance)+0.15);
    public static Tab? OpenEndTab(double length,bool atStart,double clearance,double minWall,double cuttingRadius) {
        // The mortise opens at the free edge. Balance the locating wall in
        // the mortise against the wall beside the tab toward the blocker.
        double width=(length-clearance)/2;
        double minWidth=Math.Max(Math.Max(2*clearance+0.1,minWall),2*cuttingRadius);
        if(width<=minWidth+1e-6||width+clearance<=cuttingRadius+minWall+1e-6)return null;
        return atStart
            ?new Tab(0,width,-clearance,width+clearance)
            :new Tab(length-width,length,length-width-clearance,length+clearance);
    }
    public static List<ContactSpan> SplitByBlocker(IReadOnlyList<ContactSpan> segments,double blockedStart,double blockedEnd,double clearance,double minSegmentLength=0.1) {
        double endTolerance=SeamEndTolerance(clearance);
        var remaining=new List<ContactSpan>();
        foreach(var segment in segments) {
            if(blockedEnd<segment.Start-endTolerance||blockedStart>segment.End+endTolerance) {
                remaining.Add(segment);
                continue;
            }
            double before=Math.Min(segment.End,blockedStart),after=Math.Max(segment.Start,blockedEnd);
            if(before-segment.Start>minSegmentLength)remaining.Add(segment with{End=before,CappedEnd=true});
            if(segment.End-after>minSegmentLength)remaining.Add(segment with{Start=after,CappedStart=true});
        }
        return remaining;
    }
    public static List<ContactSpan> ResidualTrimSpans(V2 low,V2 high,IEnumerable<(V2 Low,V2 High)> retainedTabs) {
        const double tolerance=1e-6;
        var free=new List<ContactSpan>{new(low.X,high.X)};
        foreach(var tab in retainedTabs) {
            if(tab.High.Y<=low.Y+tolerance||tab.Low.Y>=high.Y-tolerance)continue;
            free=SplitByBlocker(free,tab.Low.X,tab.High.X,0,tolerance);
        }
        return free;
    }
}
