using DogBone.Core;

var results = new List<object>();
int failed = 0;
void Test(string name, Action action) { try { action(); Console.WriteLine("PASS " + name); results.Add(new { name, passed=true }); } catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e.Message); results.Add(new { name, passed=false, error=e.Message }); } }
void Check(bool value, string message) { if (!value) throw new Exception(message); }
void Near(double a, double b) => Check(Math.Abs(a-b)<1e-7,$"Expected {b}, got {a}");

Test("Rectangle pocket has four concave material corners", () => {
    V2[] hole = [new(10,10),new(30,10),new(30,25),new(10,25)];
    var corners = Geometry.Corners(hole, true);
    Check(corners.Count==4,"All four pocket corners must be relieved");
    Check(Geometry.Corners(hole, false).Count==0,"Convex external rectangle must not be relieved");
});
Test("Open notch only relieves bottom two corners", () => {
    V2[] outline=[new(0,0),new(100,0),new(100,60),new(60,60),new(60,35),new(40,35),new(40,60),new(0,60)];
    var c=Geometry.Corners(outline,false);
    Check(c.Count==2,"Notch must have two candidates");
    Check(c.All(x=>Math.Abs(x.Point.Y-35)<1e-8),"Only notch bottom corners");
});
Test("Dogbone circle reaches corner for both layouts", () => {
    var corner=new Corner(new(0,0),new(1,0),new(0,1),20,20);
    foreach(var style in Enum.GetValues<ReliefStyle>()) {
        var r=Geometry.Relief(corner,3,0.1,style);
        Near((r.Center-corner.Point).Length,r.Radius);
        Check(r.Radius>=1.5,"Tool radius respected");
    }
});
Test("Side semicircle chooses either adjacent edge while bisector is unchanged",()=> {
    var c=new Corner(new(10,20),new(1,0),new(0,1),30,40);
    var a=Geometry.Relief(c,4,0,ReliefStyle.SideSemicircle);
    var b=Geometry.Relief(c,4,0,ReliefStyle.SideSemicircle,true);
    Near(a.Center.X,12);Near(a.Center.Y,20);Near(b.Center.X,10);Near(b.Center.Y,22);
    Check(Geometry.Relief(c,4,0,ReliefStyle.Bisector)==Geometry.Relief(c,4,0,ReliefStyle.Bisector,true),"Bisector must ignore side direction");
});
Test("Relief size follows its actual direction on a shallow corner",()=> {
    var c=new Corner(new(0,0),new(1,0),new(0,1),20,3);
    var bisector=Geometry.Relief(c,3,0.05,ReliefStyle.Bisector);Near(bisector.Radius,1.55);
    var side=Geometry.Relief(c,3,0.05,ReliefStyle.SideSemicircle);Near(side.Center.X,1.55);
    bool rejected=false;try{Geometry.Relief(c,3,0.05,ReliefStyle.SideSemicircle,true);}catch(ArgumentException){rejected=true;}
    Check(rejected,"Side relief cannot run beyond the short selected edge");
});
Test("Automatic corner scan can discard a corner that fits neither relief direction",()=> {
    var tiny=new Corner(new(0,0),new(1,0),new(0,1),0.5,0.5);
    Check(!Geometry.HasFittingDirection(tiny,2,0,ReliefStyle.SideSemicircle),"A corner shorter than the cutter in both directions must not be auto-selected");
    var mirrored=new Corner(new(0,0),new(1,0),new(0,1),1.2,10);
    Check(Geometry.HasFittingDirection(mirrored,2,0,ReliefStyle.SideSemicircle),"A long opposite edge must keep a usable automatic candidate");
});
Test("Uniform tabs respect end margins and per-side clearance", () => {
    var tabs=Layouts.Tabs(100,3,10,0.2);
    Check(tabs.Count==3,"Three tabs");
    Near(tabs[0].Start,10); Near(tabs[^1].End,90);
    Near(tabs[1].Start-tabs[0].End,tabs[2].Start-tabs[1].End);
    foreach(var tab in tabs) Near(tab.SlotEnd-tab.SlotStart-(tab.End-tab.Start),0.4);
});
Test("Asymmetric tab margins allow an open end to reach the board edge", () => {
    var tabs=Layouts.Tabs(100,3,0,10,0.2);
    Near(tabs[0].Start,0); Near(tabs[^1].End,90);
    Check(tabs.All(x=>x.Start>=0&&x.End<=90),"Asymmetric layout must stay inside both requested ends");
    var regions=Joints.Build(new(100,0,6,20,26,1,0),JointKind.Tabs,3,0,0.2,false,0,10);
    var joins=regions.Where(x=>x.Plate==1&&x.Join).OrderBy(x=>x.Start).ToArray();
    Near(joins[0].Start,0); Near(joins[^1].End,90);
});
Test("Finger segments cover available connection with common boundaries", () => {
    var f=Layouts.Fingers(96,7,6,0.15);
    Near(f[0].Start,6); Near(f[^1].End,90);
    for(int i=1;i<f.Count;i++) Near(f[i-1].End,f[i].Start);
    Check(f.Where(x=>x.Owner==0).Count()==4,"Alternating owners");
});
Test("Selection exclusion survives parameter refresh and can be restored", () => {
    var s=new SelectionState(); s.Refresh(["A","B"]); s.Click("A",true); s.Click("C",false);
    s.Refresh(["A","B","C"]);
    Check(!s.Enabled("A")&&s.Enabled("B")&&s.Enabled("C"),"Refresh must retain corrections");
    s.Click("A",false); s.Click("A",false);
    Check(s.EnabledIds.Count()==3,"Restore without duplication");
});
Test("Anchor pairing connects every other board only to the selected anchor",()=> {
    var pairs=JointPairing.AnchorPairs(3,1);
    Check(pairs.SequenceEqual(new[]{(Anchor:1,Other:0),(Anchor:1,Other:2)}),"The selected anchor must pair with every other board");
    Check(!pairs.Any(pair=>pair.Other==0&&pair.Anchor==2),"Non-anchor boards must not pair with each other");
});
Test("Plane intersection recovers nominal corner behind a fillet",()=> {
    var p=Geometry.LineIntersection(new(0,3),new(0,1),new(3,0),new(1,0));
    Check(p.HasValue,"Intersection exists"); Near(p!.Value.X,0); Near(p.Value.Y,0);
});
Test("Local-to-world coordinates survive arbitrary rigid placement",()=> {
    var frame=Frame.Create(new(12,9,7),new(1,2,3));
    var local=new V2(24,-17); var world=frame.World(local,6);
    Near(frame.Project(world).X,24); Near(frame.Project(world).Y,-17); Near(frame.Depth(world),6);
});
Test("Degenerate vectors cannot be normalized",()=> {
    void CheckRejected(Action normalize) {
        try{normalize();}
        catch(InvalidOperationException){return;}
        throw new Exception("Degenerate vector was normalized");
    }
    CheckRejected(()=>_ = new V2(0,0).Unit);
    CheckRejected(()=>_ = new V3(0,0,1e-14).Unit);
    CheckRejected(()=>_ = new V3(1,double.NaN,0).Unit);
});
Test("Invalid layouts and oversized relief are rejected",()=> {
    bool threw=false; try { Layouts.Tabs(8,4,5,0); } catch(ArgumentException){threw=true;}
    Check(threw,"Margins cannot consume length");
    threw=false; try { Geometry.Relief(new(new(0,0),new(1,0),new(0,1),1,1),6,0,ReliefStyle.Bisector); } catch(ArgumentException){threw=true;}
    Check(threw,"Tool cannot exceed local opening");
});
Test("Touching T joint extends source tabs across receiver thickness and widens mortises on both sides",()=> {
    var r=Joints.Build(new(100,0,6,20,26,1,0),JointKind.Tabs,3,10,0.2,false);
    var joins=r.Where(x=>x.Plate==1&&x.Join).ToList(); var slots=r.Where(x=>x.Plate==0&&!x.Join).ToList();
    Check(joins.Count==3&&slots.Count==3,"Paired tabs and slots required");
    Near(joins[0].AcrossStart,0);Near(joins[0].AcrossEnd,6.02);
    Near(slots[0].Start,9.8);Near(slots[0].End,26.2);
    Near(slots[0].AcrossStart,19.8);Near(slots[0].AcrossEnd,26.2);
    Check(r.Any(x=>x.Plate==1&&!x.Join&&x.Start==26&&x.End==42),"Intersections between tabs must be removed from source");
});
Test("Finger joint has alternating solid ownership and clearance only on mating cuts",()=> {
    var r=Joints.Build(new(60,0,6,0,8,1,1),JointKind.Fingers,4,0,0.1,false);
    var joins=r.Where(x=>x.Join).ToList();
    Check(joins.Count==4,"Each segment has one owner");
    Check(joins.Select(x=>x.Plate).SequenceEqual(new[]{0,1,0,1}),"Alternating plate ownership");
    Near(joins[0].Start,0);Near(joins[0].End,15);
    var cuts=r.Where(x=>!x.Join).ToList();
    Near(cuts[0].Start,0);Near(cuts[0].End,15.1);
    Near(cuts[1].Start,14.9);
    Near(cuts[^1].End,60);
    Check(Joints.Build(new(60,0,6,0,8,1,1),JointKind.Fingers,4,0,0.1,true).First(x=>x.Join).Plate==1,"Swap changes first owner");
});
Test("Finger joint refuses a T connection and joints reject invalid thickness",()=> {
    bool rejected=false;try{Joints.Build(new(60,0,6,0,8,1,0),JointKind.Fingers,4,0,0.1,false);}catch(ArgumentException){rejected=true;}Check(rejected,"T joint is not a corner finger joint");
    rejected=false;try{Joints.Build(new(60,6,0,0,8,1,1),JointKind.Tabs,3,0,0,false);}catch(ArgumentException){rejected=true;}Check(rejected,"Negative thickness rejected");
    rejected=false;try{Joints.Build(new(60,0,6,0,8,1,2),JointKind.Tabs,3,0,0,false);}catch(ArgumentException){rejected=true;}Check(rejected,"Invalid receiver direction rejected");
});
Test("Finger end margins belong to the adjacent finger instead of creating two empty end pockets",()=> {
    foreach(int count in new[]{3,4})foreach(bool swap in new[]{false,true}) {
        var regions=Joints.Build(new(60,0,3,0,3,1,1),JointKind.Fingers,count,6,0.1,swap);
        var owners=regions.Where(r=>r.Join).OrderBy(r=>r.Start).ToList();
        Near(owners[0].Start,0);Near(owners[^1].End,60);
        Check(owners.Count==count,"End margins must not add fingers");
        foreach(double s in new[]{1.0,5.0,55.0,59.0}) {
            var solid=Enumerable.Range(0,2).Where(plate=>!regions.Any(r=>r.Plate==plate&&!r.Join&&r.Start<s&&r.End>s)).ToArray();
            Check(solid.Length==1,"Exactly one board must retain material at each end");
        }
    }
});
Test("Saved geometry and manual selection survive JSON roundtrip without computed-vector recursion",()=> {
    var value=new {Frame=Frame.Create(new(12,9,7),new(0,0,1)),Corner=new Corner(new(10,20),new(1,0),new(0,1),30,40)};
    string json=System.Text.Json.JsonSerializer.Serialize(value);
    using var parsed=System.Text.Json.JsonDocument.Parse(json);
    Near(parsed.RootElement.GetProperty("Frame").GetProperty("Origin").GetProperty("X").GetDouble(),12);
    var corner=System.Text.Json.JsonSerializer.Deserialize<Corner>(parsed.RootElement.GetProperty("Corner").GetRawText())!;
    Near(corner.Point.Y,20);Near(corner.SpanB,40);
    var state=new SelectionState();state.Refresh(["auto","excluded","removed"]);state.Click("excluded",true);state.Click("manual",false);
    state.Click("removed",true);state.Click("removedManual",false);
    var restored=System.Text.Json.JsonSerializer.Deserialize<SelectionState>(System.Text.Json.JsonSerializer.Serialize(state))!;
    restored.Refresh(["auto","excluded","new"],["manual"]);
    Check(restored.Enabled("manual")&&!restored.Enabled("excluded")&&restored.Enabled("new"),"Saved manual decisions must survive a new scan");
    Check(!restored.Automatic.Contains("manual")&&!restored.Added.Contains("removedManual")&&!restored.Excluded.Contains("removed"),"Only current automatic and manual candidates may retain corrections");
});
Test("Maximum segment length independently bounds tabs, gaps and fingers including end reserves",()=> {
    foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})foreach(double length in new[]{30.0,60,100,250})foreach(double margin in new[]{0.0,6}) {
        int count=Joints.CountForMaximum(kind,length,margin,25);
        var owners=Joints.Build(new(length,0,3,0,3,1,1),kind,count,margin,0.1,false).Where(r=>r.Join).OrderBy(r=>r.Start).ToArray();
        Check(owners.Length==count,"Generated count differs from layout");
        Check(owners.All(r=>r.End-r.Start<=25+1e-7),"Nominal segment exceeds maximum");
        for(int i=1;i<owners.Length;i++)Check(owners[i].Start-owners[i-1].End<=25+1e-7,"Gap exceeds maximum");
        if(count>(kind==JointKind.Tabs?1:2)) {
            var fewer=Joints.Build(new(length,0,3,0,3,1,1),kind,count-1,margin,0.1,false);
            Check(fewer.Any(r=>r.Join&&r.End-r.Start>25+1e-7),"Automatic layout adds unnecessary segments");
        }
    }
    Check(Joints.CountForMaximum(JointKind.Fingers,100,0,25)==4,"Exact boundary added a segment");
    Check(Joints.CountForMaximum(JointKind.Fingers,100.01,0,25)==5,"Length just over boundary did not add a segment");
    Check(Joints.CountForMaximum(JointKind.Tabs,75,0,25)==2,"Tab and gap boundary count wrong");
});
Test("Maximum segment length rejects impossible or excessive segmentation",()=> {
    foreach(var input in new[]{(60.0,6.0,6.0),(60.0,6.0,0.0),(60.0,6.0,double.NaN),(12.0,6.0,25.0),(1000.0,0.0,0.5)}) {
        bool rejected=false;try{Joints.CountForMaximum(JointKind.Fingers,input.Item1,input.Item2,input.Item3);}catch(ArgumentException){rejected=true;}
        Check(rejected,"Invalid maximum accepted");
    }
});
Test("Negative-end tab orientation extends into its own root without overshooting receiver",()=> {
    var r=Joints.Build(new(100,10,16,20,26,-1,0),JointKind.Tabs,3,10,0.2,false);
    var join=r.First(x=>x.Join);Near(join.AcrossStart,9.98);Near(join.AcrossEnd,16);
});
Test("Circular cuts preserve continuous locating land and ignore tangency",()=> {
    var a=new V2(0,0);var b=new V2(3.2,0);double r=1.55;
    Near(Geometry.RemainingWallLength(a,b,[new(new(0,r),r),new(new(3.2,r),r)]),3.2);
    Near(Geometry.RemainingWallLength(a,b,[new(new(r,0),r)]),0.1);
    Near(Geometry.RemainingWallLength(a,b,[new(new(r/Math.Sqrt(2),r/Math.Sqrt(2)),r),new(new(3.2-r/Math.Sqrt(2),r/Math.Sqrt(2)),r)]),0);
    Near(Geometry.RemainingWallLength(a,new(10,0),[new(new(2,0),1),new(new(8,0),1)]),4);
    Near(Geometry.RemainingWallLength(a,new(10,0),[new(new(2,0),2),new(new(5,0),2),new(new(8,0),2)]),0);
    Near(Geometry.RemainingWallLength(a,b,[new(new(20,0),1)]),3.2);
});
Test("Narrow parallel overhang forces closed end bridge while rejecting paper-thin parallel webs",()=> {
    var narrowOverhang=JointIntegrity.EvaluateParallelWebs(0,46,48,0,50.5,0.1,0.5,2.0);
    Check(narrowOverhang.Valid&&narrowOverhang.NeedsClosedEndBridge,"2.4 mm overhang on a 2 mm plate must keep closed slot end bridges instead of slicing a cantilever fork");
    Near(narrowOverhang.MinParallelWeb,2.4);
    var wideInterior=JointIntegrity.EvaluateParallelWebs(0,27,30,0,60,0.1,0.5,2.0);
    Check(wideInterior.Valid&&!wideInterior.NeedsClosedEndBridge,"Centered T joint with wide side webs should allow open ends when requested");
    var foilSkin=JointIntegrity.EvaluateParallelWebs(0,46,48,0,48.35,0.1,0.5,2.0);
    Check(!foilSkin.Valid&&foilSkin.Error!=null,"0.25 mm outer skin must be rejected before splitting the board");
    var flushL=JointIntegrity.EvaluateParallelWebs(-1,46,48,0,46,0.1,0.5,2.0);
    Check(flushL.Valid&&!flushL.NeedsClosedEndBridge,"Flush L joint has no cantilevered T overhang");
});
Test("Cross-mortise gap and clearance-separated tenon cap the seam instead of acting as a free edge",()=> {
    Check(!JointIntegrity.IsOpenBoardEnd(false,false,true),"A board continuing across a prior mortise cutout must not treat the cutout as a free outer edge");
    Check(JointIntegrity.IsOpenBoardEnd(false,false,false),"A genuine local board termination remains an open end");
    // Batch 1 cut a mortise at X=45.9..48.1 (0.1 mm clearance) around a tenon at X=46..48.
    // Batch 2 finds contact [0, 45.9]; the 0.1 mm clearance gap to 46.0 must still cap the end.
    var split=JointIntegrity.SplitByBlocker([new ContactSpan(0,45.9)],46.0,48.0,0.1);
    Check(split.Count==1&&split[0].CappedEnd&&!split[0].CappedStart,"Neighboring tenon across a 0.1 mm mortise clearance failed to cap the segment end");
    Near(split[0].End,45.9);
});
Test("A five-millimetre free end below a cross plate can take one open tab and its reliefs",()=> {
    const double clearance=0.1,minWall=0.5,radius=1.05,profileOverlap=0.02;
    var runs=JointIntegrity.SplitByBlocker([new ContactSpan(-8,96)],-3,0,clearance);
    Check(runs.Count==2&&runs[0].CappedEnd,"The cross plate did not preserve the lower contact");
    double length=runs[0].End-runs[0].Start;
    Near(length,5);
    var tab=JointIntegrity.OpenEndTab(length,true,clearance,minWall,radius+profileOverlap)!;
    Check(tab!=null,"The free end was dropped by the short segment layout");
    Near(tab!.Start,0);Near(tab.End,2.45);Near(tab.SlotStart,-clearance);Near(tab.SlotEnd,2.55);
    Check(tab.SlotEnd<length,"The mortise reached the cross plate");
    var mirrored=JointIntegrity.OpenEndTab(length,false,clearance,minWall,radius+profileOverlap)!;
    Near(mirrored.Start,length-tab.End);Near(mirrored.SlotStart,length-tab.SlotEnd);
    Near(mirrored.End,length);Near(mirrored.SlotEnd,length+clearance);
    Check(JointIntegrity.OpenEndTab(2,true,clearance,minWall,radius+profileOverlap)==null,"An undersized end received a tab");
    foreach(double span in new[]{tab.SlotEnd,length-tab.End}) {
        var corner=new Corner(default,new(1,0),new(0,1),span,2);
        var relief=Geometry.OpenEndRelief(corner,radius,profileOverlap,minWall,false);
        Check(relief!=null,"The semicircle could not fit its wall");
        Near(relief!.Radius,radius);
        var machined=relief with{Radius=radius+profileOverlap};
        Check(machined.Center.Length<machined.Radius,
            "The cutter cannot reach its corner");
        Check(Geometry.RemainingWallLength(corner.Point,corner.A*span,[machined])>=minWall&&
            Geometry.RemainingWallLength(corner.Point,corner.B*corner.SpanB,[machined])>=minWall,
            "The fitted relief removes a locating wall");
    }
    Check(Geometry.OpenEndRelief(new Corner(default,new(1,0),new(0,1),2.55,0.8),radius,profileOverlap,minWall,false)==null,
        "The relief removed its perpendicular locating wall");
});
Test("Residual trim keeps every retained tab and preserves narrow cuts beside it",()=> {
    (V2 Low,V2 High)[] retained=[
        (new(22,0),new(26,2)),
        (new(20,0.5),new(23,2)),
        (new(27,2),new(28,4))
    ];
    var spans=JointIntegrity.ResidualTrimSpans(new(19.98,0),new(28,2),retained);
    Check(spans.Count==2,"Overlapping tabs must leave two separate trim spans");
    Near(spans[0].Start,19.98);Near(spans[0].End,20);
    Near(spans[1].Start,26);Near(spans[1].End,28);
    Check(JointIntegrity.ResidualTrimSpans(new(20.1,0),new(25.9,2),retained).Count==0,
        "A cut must not remove stock inside a retained tab");
});
Test("Minimum inter-tab bridge rejects razor-thin tooth walls and clamps shortened subsegments",()=> {
    double bisectorRadius=1.55;
    bool rejected=false;
    try{Layouts.Tabs(10,3,2,2,0.1,0.5,bisectorRadius);}catch(ArgumentException){rejected=true;}
    Check(rejected,"Three tabs in 6 mm usable length must be rejected when bridges collapse");
    int count=Layouts.MaxFittingTabCount(6.0,0.1,3.0,0.5,bisectorRadius);
    Check(count==1,$"Shortened 6 mm subsegment with 3 mm minimum tab width should step down to 1 tab, got {count}");
    int bridgeLimited=Layouts.MaxFittingTabCount(4.5,0.1,1.0,0.5,bisectorRadius);
    Check(bridgeLimited==1,$"Bridge-limited 4.5 mm subsegment should step down to 1 tab, got {bridgeLimited}");
    int longer=Layouts.MaxFittingTabCount(18.0,0.1,2.0,0.5,0);
    Check(longer>=2,"18 mm usable span should fit multiple tabs");
});
Test("Clipped local range preserves straight outer edges across an inset overlap with interior windows",()=> {
    // Outer frame X=0..60, Y=0..200 with an interior window X=4..56, Y=8..90; inset partner spans X=2..58.
    V3[] vertices=[new(0,0,0),new(60,0,0),new(60,200,0),new(0,200,0),new(4,8,0),new(56,8,0),new(56,90,0),new(4,90,0)];
    (V3 Start,V3 End)[] edges=[(new(0,0,0),new(60,0,0)),(new(60,0,0),new(60,200,0)),(new(60,200,0),new(0,200,0)),(new(0,200,0),new(0,0,0)),
        (new(4,8,0),new(56,8,0)),(new(56,8,0),new(56,90,0)),(new(56,90,0),new(4,90,0)),(new(4,90,0),new(4,8,0))];
    var (lo,hi)=Geometry.ClippedRange(vertices,edges,new(0,1,0),new(1,0,0),2,58,0.2);
    Near(lo,0);Near(hi,200);
});
Test("Fitting a mixed seam preserves stock between paired slots and the user count",()=> {
    var nominal=Layouts.Tabs(80,2,3,3,0.1,0.5);
    var fitted=Layouts.FitTabsToWindows(nominal,[(0,60),(69,80)],0.1,4.7,0.5,0);
    Check(fitted.Count==2,"Repeated the count on each receiver span");
    Near(fitted[0].Start,nominal[0].Start);Near(fitted[0].End,nominal[0].End);
    Check(fitted[1].Start>=69&&fitted[1].End<=77&&fitted[1].End-fitted[1].Start>=4.7,"Lost the short supported end");
    Near(fitted[1].SlotStart,fitted[1].Start-0.1);Near(fitted[1].SlotEnd,fitted[1].End+0.1);
    var narrow=Layouts.FitTabsToWindows(nominal,[(0,60),(75,77)],0.1,4.7,0.5,0);
    Check(narrow.All(t=>t.End-t.Start>=4.7&&t.End<=60),"Accepted an undersized tab or crossed the transition");
    Check(narrow.Zip(narrow.Skip(1)).All(pair=>pair.Second.SlotStart-pair.First.SlotEnd>=0.5-1e-8),"Lost a locating bridge");
});
Test("Window fitting leaves room for both semicircles in the insert gap",()=> {
    Tab[] nominal=[new(0,6,-.1,6.1),new(9,15,8.9,15.1)];
    var fitted=Layouts.FitTabsToWindows(nominal,[(0,15)],.1,4.7,.5,0,4.78);
    Check(fitted.Count==2&&fitted.All(tab=>tab.End-tab.Start>=4.7),"Room for two safe tabs was lost");
    Near(fitted[1].Start-fitted[0].End,4.78);
});
Test("A rectangular seam uses one fixed quantity across disconnected runs",()=> {
    (double Start,double End)[] windows=[(0,20),(29,63),(80,100)];
    var placed=Layouts.TabsAcrossWindows(windows,0,100,3,6,0.1,1.07,4.7,4.78);
    Check(placed.Count==3&&placed.Select(t=>t.Window).SequenceEqual([0,1,2]),"A usable run was lost or repeated the requested count");
    var tabs=placed.Select(t=>t.Tab).ToArray();
    Check(tabs[0].SlotStart>=7.07-1e-8&&tabs[^1].SlotEnd<=92.93+1e-8,"A slot or its cutter entered the outer reserve");
    Check(placed.All(t=>t.Tab.Start>=windows[t.Window].Start-1e-8&&t.Tab.End<=windows[t.Window].End+1e-8),"A tab bridged missing contact");
    Check(tabs.Zip(tabs.Skip(1)).All(p=>p.Second.Start-p.First.End>=4.78-1e-8),"The spacing fails to leave locating walls");
    var reversed=Layouts.TabsAcrossWindows(windows.Reverse().ToArray(),0,100,3,6,0.1,1.07,4.7,4.78);
    Check(tabs.SequenceEqual(reversed.Select(t=>t.Tab)),"The window enumeration changed the layout");
});
Test("The five millimetre lower run cannot override a 15 mm reserve",()=> {
    var placed=Layouts.TabsAcrossWindows([(-8,-3),(2.988,90.012)],-8,93,3,15,0.1,1.07,4.7,0.7);
    Check(placed.Count==3&&placed.All(p=>p.Window==1),"The lower run added a tab inside the reserve");
    Near(placed[0].Tab.SlotStart-1.07,7);
    Near(placed[^1].Tab.SlotEnd+1.07,78);
    var zeroReserve=Layouts.TabsAcrossWindows([(0,24)],0,24,3,0,0.1,1.07,0.5,0.7);
    var original=Layouts.Tabs(24,3,0,0.1);
    foreach(var (current,old) in zeroReserve.Zip(original)) {
        Near(current.Tab.Start,old.Start);
        Near(current.Tab.End,old.End);
    }
});
Test("Fixed count reports the total capacity when the seam is too short",()=> {
    string message="";
    try {Layouts.TabsAcrossWindows([(0,31),(32,34)],0,34,3,8,0.1,1,5,5);}
    catch(ArgumentException e){message=e.Message;}
    Check(message.Contains("设置 3 个榫头")&&message.Contains("最多可布置 2 个"),"The seam silently changed the requested count: "+message);
});
Test("Maximum segment length uses the same outer reserve across runs",()=> {
    var placed=Layouts.TabsAcrossWindows([(0,46),(54,100)],0,100,3,6,0.1,0,0.5,0.7,20);
    Check(placed.Count==4,"Unexpected calculated quantity across broken contact");
    Near(placed[0].Tab.SlotStart,6);
    Near(placed[^1].Tab.SlotEnd,94);
    foreach(var run in placed.GroupBy(t=>t.Window)) {
        Check(run.All(t=>t.Tab.End-t.Tab.Start<=20+1e-8),"Tab exceeds maximum segment length");
        Near(run.Last().Tab.Start-run.First().Tab.End,run.First().Tab.End-run.First().Tab.Start);
    }
});
Test("Vector diagnostics only format their stored coordinates",()=> {
    Check($"{new V2(3,4)}"=="(3, 4)"&&$"{new V3(1,2,3)}"=="(1, 2, 3)","A vector diagnostic evaluated its unit vector");
});
Test("Oblique through-cut depth follows both thicknesses and the measured dihedral angle",()=> {
    var o=new V3(8,-13,24);var na=new V3(0,1,0);
    foreach(double deg in new[]{30.0,45,60,90,120,150}) {
        double t=deg*Math.PI/180;var nb=new V3(Math.Sin(t),Math.Cos(t),0);
        var seam=new ObliqueSection(o,na,3,o,nb,6);
        Near(seam.NormalAngleDegrees,deg);Near((seam.Origin-o).Dot(na),0);Near((seam.Origin-o).Dot(nb),0);
        foreach(double da in new[]{-1.5,1.5})foreach(double db in new[]{-3.0,3.0}) {
            var at=seam.Origin+na*da+seam.AcrossA*((db-da*Math.Cos(t))/Math.Sin(t));
            Near((at-o).Dot(na),da);Near((at-o).Dot(nb),db);
            Check(Math.Abs((at-o).Dot(seam.AcrossA))<=seam.HalfA+1e-8&&Math.Abs((at-o).Dot(seam.AcrossB))<=seam.HalfB+1e-8,"Projected envelope missed a skin");
        }
        if(deg==45){Near(2*seam.HalfA,6*Math.Sqrt(2)+3);Near(2*seam.HalfB,3*Math.Sqrt(2)+6);}
        if(deg==60||deg==120){Near(2*seam.HalfA,5*Math.Sqrt(3));Near(2*seam.HalfB,4*Math.Sqrt(3));}
        if(deg==90){Near(2*seam.HalfA,6);Near(2*seam.HalfB,3);}
    }
});
Directory.CreateDirectory("artifacts");
File.WriteAllText("artifacts/core-tests.json",System.Text.Json.JsonSerializer.Serialize(results,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));
return failed==0?0:1;
