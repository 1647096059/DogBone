namespace DogBone.Core;

public readonly record struct PlacedTab(int Window, Tab Tab);

public static partial class Layouts {
    public static double MinimumTabEndReserve(double margin,double clearance,double reliefReach)=>
        margin>0?margin+clearance+reliefReach:0;

    // Windows are measured in the same axial coordinates as the original seam.
    // Their ends already account for local edges and locating walls.
    public static List<PlacedTab> TabsAcrossWindows(IReadOnlyList<(double Start,double End)> windows,
        double seamStart,double seamEnd,int count,double margin,double clearance,double reliefReach,
        double minimumWidth,double minimumGap,double? maximum=null) {
        if(clearance<0||margin<0||reliefReach<0||seamEnd<=seamStart||
            !double.IsFinite(seamEnd-seamStart+margin+clearance+reliefReach+minimumWidth+minimumGap)||
            (maximum.HasValue?maximum.Value<=0||!double.IsFinite(maximum.Value):count is <1 or >100))
            throw new ArgumentException("连接长度、榫头数量、两端预留或间隙无效。");

        // A zero reserve permits an open slot at a real edge. A positive reserve
        // measures to the outside of the slot, including the axial cutter reach.
        double reserve=MinimumTabEndReserve(margin,clearance,reliefReach);
        const double tolerance=1e-8;
        double minWidth=Math.Max(minimumWidth,2*clearance+0.100001);
        double gap=Math.Max(minimumGap,2*clearance);
        var usable=windows.Select((w,i)=>(Index:i,Start:Math.Max(w.Start,seamStart+reserve),End:Math.Min(w.End,seamEnd-reserve)))
            .Where(w=>w.End-w.Start>=minWidth-tolerance).OrderBy(w=>w.Start).ThenBy(w=>w.End).ToArray();
        var result=new List<PlacedTab>();
        Tab At(double start,double width)=>new(start,start+width,start-clearance,start+width+clearance);

        if(maximum is double limit) {
            double nextStart=double.NegativeInfinity;
            foreach(var window in usable) {
                double start=Math.Max(window.Start,nextStart),length=window.End-start;
                if(length<minWidth-tolerance)continue;
                int quantity=Joints.CountForMaximum(JointKind.Tabs,length,0,limit);
                double width=length/(2*quantity-1);
                if(width<minWidth-tolerance||(quantity>1&&width<gap-tolerance))
                    throw new ArgumentException("当前最大段长与最小榫宽、榫眼隔梁或刀具尺寸不相容。");
                if(result.Count+quantity>100)throw new ArgumentException("整条接缝按最大段长计算超过 100 个榫头，请增大最大段长。");
                for(int i=0;i<quantity;i++)result.Add(new(window.Index,At(start+2*i*width,width)));
                nextStart=window.End+gap;
            }
            if(result.Count==0)throw new ArgumentException("扣除两端预留后，可用接缝长度不足以布置榫头。");
            return result;
        }

        // Pack from the right to find the latest start of each tab. This gives
        // both the capacity and the limits for moving tabs toward even spacing.
        var latest=new double[count];
        double right=double.PositiveInfinity;
        for(int i=count-1;i>=0;i--) {
            double start=double.NegativeInfinity;
            foreach(var window in usable) {
                double candidate=Math.Min(right,window.End)-minWidth;
                if(candidate>=window.Start-tolerance&&candidate>start)start=candidate;
            }
            if(double.IsNegativeInfinity(start))
                throw new ArgumentException($"设置 {count} 个榫头。按当前两端预留、间隙和刀具尺寸最多可布置 {count-1-i} 个。");
            latest[i]=start;
            right=start-gap;
        }

        double first=usable[0].Start,last=usable.Max(w=>w.End);
        double nominalWidth=Math.Max(minWidth,(last-first)/(2*count-1));
        double IdealCenter(int i)=>count==1?(first+last)/2:
            first+nominalWidth/2+(last-first-nominalWidth)*i/(count-1);
        double left=first;
        var assigned=new List<(int Window,double Start,double Low,double High)>();
        for(int i=0;i<count;i++) {
            double ideal=IdealCenter(i)-minWidth/2;
            if(count>1&&i==0)ideal=first;
            if(count>1&&i==count-1)ideal=last-minWidth;
            double nearest=double.PositiveInfinity;
            (int Window,double Start,double Low,double High) best=default;
            foreach(var window in usable) {
                double lo=Math.Max(left,window.Start),hi=Math.Min(latest[i],window.End-minWidth);
                if(hi<lo-tolerance)continue;
                double start=Math.Clamp(ideal,lo,Math.Max(lo,hi));
                double distance=Math.Abs(start-ideal);
                if(distance>=nearest)continue;
                nearest=distance;
                best=(window.Index,start,window.Start,window.End);
            }
            if(double.IsPositiveInfinity(nearest))throw new InvalidOperationException("榫头排布超过了有效接缝。");
            assigned.Add(best);
            left=best.Start+minWidth+gap;
        }

        // Grow toward the nominal width, shortening only where the local run or
        // the adjacent tab limits it. A narrow end run can receive one of the
        // requested tabs without dictating the widths on the rest of the seam.
        for(int i=0;i<count;i++) {
            var tab=assigned[i];
            double lo=tab.Low,hi=tab.High;
            if(i>0)lo=Math.Max(lo,(assigned[i-1].Start+minWidth+tab.Start+gap)/2);
            if(i<count-1)hi=Math.Min(hi,(tab.Start+minWidth+assigned[i+1].Start-gap)/2);
            double width=Math.Min(nominalWidth,hi-lo);
            double start=Math.Clamp(IdealCenter(i)-width/2,lo,Math.Max(lo,hi-width));
            result.Add(new(tab.Window,At(start,width)));
        }
        return result;
    }
}
