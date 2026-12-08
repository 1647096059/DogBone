using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
using System.Runtime.InteropServices;
namespace DogBone.AddIn;

public static partial class SolidOps {
    const double InterferenceVolumeMm3=0.001;

    public static SurfaceBody Tool(IApp app,RectCut op) {
        var p=op.Plate;var f=p.Frame;
        var along=(op.Points[1]-op.Points[0]).Unit;
        var across=new V2(-along.Y,along.X);
        var xs=op.Points.Select(q=>q.Dot(along)).ToArray();
        var ys=op.Points.Select(q=>q.Dot(across)).ToArray();
        var a=f.World(along*xs.Min()+across*ys.Min(),p.Bottom);
        var box=app.TransientGeometry.CreateBox();
        box.MinPoint=app.TransientGeometry.CreatePoint();
        box.MaxPoint=app.TransientGeometry.CreatePoint((xs.Max()-xs.Min())/10,(ys.Max()-ys.Min())/10,p.Thickness/10);
        var tool=app.TransientBRep.CreateSolidBlock(box);var matrix=app.TransientGeometry.CreateMatrix();
        var zAxis=f.N.Unit;
        var xAxis=(f.U*along.X+f.V*along.Y).Unit;
        var yAxis=zAxis.Cross(xAxis).Unit;
        zAxis=xAxis.Cross(yAxis).Unit;
        matrix.SetCoordinateSystem(Coordinates.Point(app,a),Coordinates.Unit(app,xAxis).AsVector(),Coordinates.Unit(app,yAxis).AsVector(),Coordinates.Unit(app,zAxis).AsVector());
        app.TransientBRep.Transform(tool,matrix);return tool;
    }
    public static bool Apply(IApp app,SurfaceBody body,RectCut op) {
        if(op.Points.Length!=4||op.Points.Any(p=>!double.IsFinite(p.X)||!double.IsFinite(p.Y))||
            (op.Points[1]-op.Points[0]).Length<=1e-6||(op.Points[3]-op.Points[0]).Length<=1e-6)return false;
        var tool=Tool(app,op);
        // Completely overlapping ends already contain the requested finger material.
        // A transient union accepts this no-op; a native Join extrusion does not.
        if(op.Join) {
            var added=app.TransientBRep.Copy(tool);app.TransientBRep.DoBoolean(added,app.TransientBRep.Copy(body),BooleanTypeEnum.kBooleanTypeDifference);
            if(added.Faces.Count==0||added.Volume[0.001]<1e-10)return false;
        }
        // A touching input has no material in some planned cuts; skip those cuts entirely.
        if(!op.Join) {
            var intersection=app.TransientBRep.Copy(body);app.TransientBRep.DoBoolean(intersection,app.TransientBRep.Copy(tool),BooleanTypeEnum.kBooleanTypeIntersect);
            if(intersection.Faces.Count==0||intersection.Volume[0.001]<1e-10)return false;
        }
        app.TransientBRep.DoBoolean(body,tool,op.Join?BooleanTypeEnum.kBooleanTypeUnion:BooleanTypeEnum.kBooleanTypeDifference);
        if(!body.IsSolid||body.Faces.Count==0)throw new ArgumentException("连接生成后实体无效。");
        return true;
    }
    public static Plan Build(IApp app,List<Plate> plates,Options options,bool joints,Document? root=null) {
        var plan=Build(app,plates,options,joints,root,[]);
        if(joints)plan.InterferenceFailures.AddRange(InterferenceMessages(app,plates,true,reportCheckFailures:options.UseWholeTabSeam));
        return plan;
    }
    internal static Plan Build(IApp app,List<Plate> plates,Options options,bool joints,Document? root,IReadOnlyList<StockRepair> removals) {
        var plan=new Plan();
        foreach(var p in plates)p.PreviewBody=app.TransientBRep.Copy(p.Baseline??p.Body);
        if(joints) {
            if(plates.Count<2)throw new ArgumentException("自动榫卯需要至少两个板件。");
            plan.Rectangles=JointPlanner.Build(app,plates,options,plan.Notes,plan.FailedThirdPlateChecks,root,plan.RepairChoices,removals);
            if(plan.Rectangles.Count==0) {
                if(plan.FailedThirdPlateChecks.Count>0)
                    throw new ArgumentException(string.Join(System.Environment.NewLine,plan.FailedThirdPlateChecks.Select(x=>x.Message).Distinct()));
                if(plan.RepairChoices.FirstOrDefault() is {} repair)
                    throw new StockRepairException(string.Join(System.Environment.NewLine,plan.Notes.Distinct()),repair);
                if(plan.Notes.Count>0)
                    throw new ArgumentException(string.Join(System.Environment.NewLine,plan.Notes.Distinct()));
                throw new ArgumentException("未找到可生成的端部接缝，请检查两块板端是否沿一段直边贴合或相交。");
            }
            if(options.Kind==JointKind.Tabs)JointPlanner.UnifyThreeBoardGroups(app,plates,plan.Rectangles,plan.Notes);
            plan.JointPreviews=plan.Rectangles.Where(r=>r.JointId.Length>0).ToList();
            var activeConnections=plan.JointPreviews.Where(r=>!options.ExcludedJoints.Contains(r.JointId)).Select(r=>r.ConnectionId).ToHashSet();
            if(removals.Count>0) {
                var activePairs=plan.JointPreviews.Where(op=>activeConnections.Contains(op.ConnectionId)).GroupBy(op=>op.ConnectionId)
                    .Select(group=>group.Select(op=>op.Plate.BodyName).ToHashSet()).ToList();
                plan.StockRemovals.AddRange(removals.Where(r=>activePairs.Any(p=>p.Contains(r.Keep)&&p.Contains(r.Partner))));
                if(plan.StockRemovals.Count<removals.Count)return Build(app,plates,options,joints,root,plan.StockRemovals);
            }
            // Keep the complementary gap trimming only on connections with enabled joints.
            // An excluded tab must also remove any input overlap on its owner, leaving the
            // receiving plate intact. For touching input this replacement cut is a no-op.
            plan.Rectangles=plan.Rectangles.Where(r=>activeConnections.Contains(r.ConnectionId))
                .Where(r=>r.JointId.Length==0||!options.ExcludedJoints.Contains(r.JointId)||r.Join)
                .Select(r=>options.ExcludedJoints.Contains(r.JointId)?r with{Join=false}:r).ToList();
            if(options.Kind==JointKind.Tabs)
                JointPlanner.CoordinateTabCorners(app,plates,plan.Rectangles,plan.Notes,
                    plates.Where(p=>options.IsJointAnchor(Session.PlateKey(p))).ToArray(),plan.FailedThirdPlateChecks);
            JointPlanner.AlignCoincidentCutEnds(plan.Rectangles);
            // Join first so that each tab has a real root before complementary cuts.
            var effective=new List<RectCut>();
            foreach(var planned in plan.Rectangles.OrderByDescending(x=>x.Join)) {
                if(planned.Join&&planned.Addition is {Length:0})continue;
                var op=planned.Join&&planned.Addition is {} added?planned with{Points=added}:planned;
                if(Apply(app,op.Plate.PreviewBody!,op))effective.Add(op);
            }
            var jointOperations=effective.ToArray();
            if(options.Kind==JointKind.Tabs&&options.SplitTabSeams&&activeConnections.Count>0) {
                TrimResidualContact(app,plan,effective,activeConnections,options);
                TrimInsertEnds(app,plan,effective,options);
            }
            if(options.UseWholeTabSeam)
                plan.InterferenceFailures.AddRange(MissingTabMessages(plan,options,true));
            plan.Rectangles=effective;
            foreach(var group in plates.GroupBy(p=>p.Id).Where(group=>group.Count()>1)) {
                var signatures=group.Select(p=>string.Join(";",effective.Where(r=>ReferenceEquals(r.Plate,p)).Select(JointPlanner.Signature).Order())).Distinct();
                if(signatures.Count()>1)throw new ArgumentException("共享零件实例需要不同的榫卯或退让切除，无法写回同一源零件："+group.Key);
            }
            if(options.WithDogBones) {
                bool matingEnds=options.Kind==JointKind.Tabs&&options.SplitTabSeams;
                var reliefOperations=matingEnds?plan.JointPreviews.Where(op=>!options.ExcludedJoints.Contains(op.JointId)).ToArray():jointOperations;
                ScanJointReliefs(app,plates,options,plan,reliefOperations,matingEnds);
            }
        }else
            foreach(var p in plates) {
                plan.Candidates.AddRange(PlateReader.Scan(app,p,options));
            }
        return plan;
    }

    static void ScanJointReliefs(IApp app,List<Plate> plates,Options options,Plan plan,IReadOnlyList<RectCut> operations,bool matingEnds) {
        foreach(var plate in plates) {
            var cuts=operations.Where(op=>ReferenceEquals(op.Plate,plate)).ToArray();
            if(cuts.Length==0)continue;
            var openEnds=cuts.Where(op=>op.OpenEndTab).ToArray();
            V2? OpenEndWall(Corner c) {
                var op=openEnds.FirstOrDefault(r=>OnJointBoundary(c.Point,r,true));
                return op==null?null:(op.Points[1]-op.Points[0]).Unit;
            }
            var oblique=plan.JointPreviews.Where(r=>r.Plate==plate&&r.PreferredReliefAxis.HasValue&&
                !options.ExcludedJoints.Contains(r.JointId)).ToList();
            V2? PreferWall(Corner c) {
                var op=oblique.FirstOrDefault(r=>OnJointBoundary(c.Point,r,true));
                if(op?.PreferredReliefAxis is not {} axis)return null;
                bool useB=Math.Abs(c.B.Dot(axis))>1-1e-6;
                if(!useB&&Math.Abs(c.A.Dot(axis))<1-1e-6)return null;
                var ray=useB?c.B:c.A;double span=useB?c.SpanB:c.SpanA;
                var far=c.Point+ray*span;
                bool opposing=oblique.Any(r=>r!=op&&OnJointBoundary(far,r,true));
                double diameter=options.Diameter+2*options.Extra;
                return span>=(opposing?2:1)*diameter+options.MinWall?axis:null;
            }
            bool usePreference=oblique.Count>0&&options.Style==ReliefStyle.SideSemicircle&&options.AutoSide;
            plan.Candidates.AddRange(PlateReader.Scan(app,plate,options,usePreference?PreferWall:null,openEnds.Length>0?OpenEndWall:null)
                .Where(c=>cuts.Any(op=>OnJointBoundary(c.Corner.Point,op,matingEnds))));
        }
    }

    static void TrimResidualContact(IApp app,Plan plan,List<RectCut> effective,HashSet<string> activeConnections,Options options) {
        var excluded=options.ExcludedJoints;
        var active=plan.JointPreviews.Where(op=>activeConnections.Contains(op.ConnectionId)&&!excluded.Contains(op.JointId));
        var pairs=active.GroupBy(op=>(op.ConnectionId,op.JointId))
            .SelectMany(group=>group.Where(op=>op.Join).SelectMany(tab=>group.Where(op=>!op.Join)
                .Select(slot=>(Source:tab.Plate,Receiver:slot.Plate))))
            .Distinct();
        var brep=app.TransientBRep;
        const double edgeTolerance=0.03;
        double allowableGapWidth=2*options.Clearance+(options.WithDogBones?options.Diameter+2*options.Extra:0);
        foreach(var (source,receiver) in pairs) {
            var receiverInSource=brep.Copy(receiver.PreviewBody!);
            if(receiver.Placement!=null)brep.Transform(receiverInSource,receiver.Placement);
            if(source.Placement!=null) {
                var inverse=source.Placement.Copy();inverse.Invert();brep.Transform(receiverInSource,inverse);
            }
            if(source.PreviewBody!.RangeBox.IsDisjoint(receiverInSource.RangeBox))continue;
            var overlap=Intersection(app,source.PreviewBody,receiverInSource);
            if(VolumeMm3(overlap)<InterferenceVolumeMm3)continue;

            var normal=Coordinates.World(app,receiver,receiver.Frame.N);
            var origin=Coordinates.World(app,receiver,default);
            var localNormal=Coordinates.Local(app,source,normal)-Coordinates.Local(app,source,origin);
            if(Math.Abs(localNormal.Unit.Dot(source.Frame.N))>1e-4)continue;
            var across=source.Frame.Project(source.Frame.Origin+localNormal).Unit;
            var along=new V2(across.Y,-across.X);
            double ReceiverDepth(double depth)=>source.Frame.Project(Coordinates.Local(app,source,
                Coordinates.World(app,receiver,receiver.Frame.World(default,depth)))).Dot(across);
            double faceA=ReceiverDepth(receiver.Bottom),faceB=ReceiverDepth(receiver.Top);
            double slabLo=Math.Min(faceA,faceB),slabHi=Math.Max(faceA,faceB);
            (V2 Low,V2 High) ProjectTab(RectCut tab) {
                var points=tab.Points.Select(p=>new V2(p.Dot(along),p.Dot(across))).ToArray();
                return (new(points.Min(p=>p.X),points.Min(p=>p.Y)),new(points.Max(p=>p.X),points.Max(p=>p.Y)));
            }
            var retainedTabs=plan.JointPreviews
                .Where(op=>op.Join&&ReferenceEquals(op.Plate,source)&&!excluded.Contains(op.JointId))
                .Select(ProjectTab).ToArray();

            // Work in the actual seam axes, including parts inserted at a rotated placement.
            var frame=source.Frame;
            var seam=app.TransientGeometry.CreateMatrix();
            seam.SetCoordinateSystem(Coordinates.Point(app,frame.Origin),
                Coordinates.Unit(app,frame.World(along)-frame.Origin).AsVector(),
                Coordinates.Unit(app,frame.World(across)-frame.Origin).AsVector(),
                Coordinates.Unit(app,frame.N).AsVector());
            seam.Invert();
            var seamOverlap=brep.Copy(overlap);
            brep.Transform(seamOverlap,seam);
            bool trimmed=false;
            var neighbors=effective.Where(op=>op.Plate==source&&!op.Join).ToList();
            foreach(var (low,high) in TrimBounds(seamOverlap,edgeTolerance)) {
                if(low.Y<slabLo-edgeTolerance||high.Y>slabHi+edgeTolerance
                    ||high.X-low.X<=1e-6||high.Y-low.Y<=1e-6)continue;
                // The cut is through the insert. A partial-depth overlap is eligible if
                // the cut removes that overlap without exceeding the stock allowance.
                double x0=SnapTrimSide(low.X,along,across,low.Y,high.Y,neighbors,-1);
                double x1=SnapTrimSide(high.X,along,across,low.Y,high.Y,neighbors,1);
                double y0=Math.Max(slabLo,SnapTrimSide(low.Y,across,along,low.X,high.X,neighbors,-1));
                double y1=Math.Min(slabHi,SnapTrimSide(high.Y,across,along,low.X,high.X,neighbors,1));
                if(x1-x0<=1e-6||y1-y0<=1e-6)continue;
                double allowableVolume=allowableGapWidth*(y1-y0)*source.Thickness;
                V2 At(double x,double y)=>along*x+across*y;
                foreach(var span in JointIntegrity.ResidualTrimSpans(new(x0,y0),new(x1,y1),retainedTabs)) {
                    var cut=new RectCut(source,false,[At(span.Start,y0),At(span.End,y0),At(span.End,y1),At(span.Start,y1)]){InsertEndTrim=true};
                    if(!TryTrimResidualSpan(app,cut,overlap,allowableVolume))continue;
                    effective.Add(cut);
                    neighbors.Add(cut);
                    trimmed=true;
                }
            }
            if(trimmed)
                plan.Notes.Add($"{source.BodyName} / {receiver.BodyName}：已修齐榫头之外仍重叠的插板边缘。");
        }
    }

    static bool TryTrimResidualSpan(IApp app,RectCut cut,SurfaceBody overlap,double allowableVolume) {
        var brep=app.TransientBRep;
        var stock=cut.Plate.PreviewBody!;
        var tool=Tool(app,cut);
        var removed=Intersection(app,stock,tool);
        double removedVolume=VolumeMm3(removed);
        if(removedVolume<1e-7)return false;
        // Bound the amount of material outside the actual collision, including at
        // pre-existing pockets and rounded edges.
        brep.DoBoolean(removed,brep.Copy(overlap),BooleanTypeEnum.kBooleanTypeDifference);
        double extra=VolumeMm3(removed);
        if(extra>allowableVolume+InterferenceVolumeMm3||removedVolume-extra<1e-7)return false;
        var candidate=brep.Copy(stock);
        brep.DoBoolean(candidate,tool,BooleanTypeEnum.kBooleanTypeDifference);
        if(!candidate.IsSolid||candidate.FaceShells.Count!=stock.FaceShells.Count)return false;
        cut.Plate.PreviewBody=candidate;
        return true;
    }

    static double SnapTrimSide(double value,V2 axis,V2 along,double lo,double hi,List<RectCut> cuts,int outward) {
        double best=value,distance=JointPlanner.CoincidenceTolerance;
        foreach(var op in cuts)for(int i=0;i<4;i++) {
            var a=op.Points[i];var b=op.Points[(i+1)%4];
            double position=a.Dot(axis),delta=Math.Abs(position-value);
            // An inward snap leaves a strip of the measured collision behind.
            if(delta>distance||(position-value)*outward<0||Math.Abs(b.Dot(axis)-position)>1e-6)continue;
            double sa=a.Dot(along),sb=b.Dot(along);
            if(Math.Min(hi,Math.Max(sa,sb))-Math.Max(lo,Math.Min(sa,sb))<=1e-6)continue;
            best=position;distance=delta;
        }
        return best;
    }

    static List<(V3 Low,V3 High)> TrimBounds(SurfaceBody overlap,double tolerance) {
        var shells=overlap.FaceShells.Cast<FaceShell>().Where(shell=>!shell.IsVoid).ToArray();
        var bounds=new List<(V3 Low,V3 High)>();
        foreach(var shell in shells) {
            var box=shells.Length==1?overlap.PreciseRangeBox:shell.RangeBox;
            var low=Coordinates.Mm(box.MinPoint);var high=Coordinates.Mm(box.MaxPoint);
            // Existing pockets may split a single edge interference into layers.
            // Combine only matching planar footprints before checking cut depth.
            int match=bounds.FindIndex(b=>Math.Abs(b.Low.X-low.X)<=tolerance&&Math.Abs(b.Low.Y-low.Y)<=tolerance
                &&Math.Abs(b.High.X-high.X)<=tolerance&&Math.Abs(b.High.Y-high.Y)<=tolerance);
            if(match<0)bounds.Add((low,high));
            else {
                var current=bounds[match];
                bounds[match]=(
                    new(Math.Min(current.Low.X,low.X),Math.Min(current.Low.Y,low.Y),Math.Min(current.Low.Z,low.Z)),
                    new(Math.Max(current.High.X,high.X),Math.Max(current.High.Y,high.Y),Math.Max(current.High.Z,high.Z)));
            }
        }
        return bounds;
    }

    internal static IEnumerable<string> MissingTabMessages(Plan plan,Options options,bool preview) {
        foreach(var tab in plan.JointPreviews.Where(r=>r.Join&&!options.ExcludedJoints.Contains(r.JointId))) {
            var plate=tab.Plate;
            var body=preview?plate.PreviewBody!:plate.Body;
            var center=plate.Frame.World((tab.Points[0]+tab.Points[2])*0.5,(plate.Top+plate.Bottom)/2);
            if(Coordinates.InsideOrUnknown(body,center)!=true)
                yield return $"{plate.BodyName}：该榫头生成后缺少实体材料或无法确认，请检查相邻连接。";
        }
    }

    internal static List<string> InterferenceMessages(IApp app,IReadOnlyList<Plate> plates,bool preview,
        IEnumerable<Candidate>? enabledReliefs=null,bool reportCheckFailures=false) {
        var bodies=plates.Select(p=>(Plate:p,Body:WorldCopy(app,p,preview?(p.PreviewBody??p.Body):p.Body))).ToArray();
        var reliefs=enabledReliefs?.Where(c=>c.Relief!=null).DistinctBy(c=>c.Id).ToLookup(c=>c.Plate.Id,c=>c.Relief!);
        var messages=new List<string>();
        for(int i=0;i<bodies.Length;i++)for(int j=i+1;j<bodies.Length;j++) {
            var (first,a)=bodies[i];
            var (second,b)=bodies[j];
            if(first.Id==second.Id&&MatrixData(app,first.Placement).SequenceEqual(MatrixData(app,second.Placement)))continue;
            try {
                if(a.RangeBox.IsDisjoint(b.RangeBox))continue;
                var overlap=Intersection(app,a,b);
                double volume=VolumeMm3(overlap);
                if(volume<InterferenceVolumeMm3)continue;
                if(reliefs!=null) {
                    try {
                        // Subtracting the cuts from the overlap is equivalent to cutting
                        // both boards first. It avoids rebuilding stock that never intersects.
                        SubtractReliefs(app,overlap,first,reliefs[first.Id]);
                        SubtractReliefs(app,overlap,second,reliefs[second.Id]);
                        volume=VolumeMm3(overlap);
                    }catch(COMException e){Log.Error(e);} // Keep the measured overlap if a cut cannot be checked.
                }
                if(volume>=InterferenceVolumeMm3)
                    messages.Add($"{first.BodyName} / {second.BodyName}：榫卯后仍有实体干涉（约 {volume:F3} mm³）。请减少榫头数量、增大端部预留或调整板件位置。");
            }catch(COMException e) {
                Log.Error(e);
                if(reportCheckFailures)messages.Add($"{first.BodyName} / {second.BodyName}：Inventor 无法验证生成后的实体干涉。");
            }
        }
        return messages;
    }

    static void SubtractReliefs(IApp app,SurfaceBody overlap,Plate plate,IEnumerable<Relief> reliefs) {
        var brep=app.TransientBRep;
        foreach(var relief in reliefs) {
            if(overlap.Faces.Count==0)return;
            var bottom=Coordinates.Point(app,plate.Frame.World(relief.Center,plate.Bottom));
            var top=Coordinates.Point(app,plate.Frame.World(relief.Center,plate.Top));
            double radius=FeatureWriter.ReliefProfileRadiusCm(relief);
            var tool=brep.CreateSolidCylinderCone(bottom,top,radius,radius,radius);
            if(plate.Placement!=null)brep.Transform(tool,plate.Placement);
            if(!overlap.RangeBox.IsDisjoint(tool.RangeBox))
                brep.DoBoolean(overlap,tool,BooleanTypeEnum.kBooleanTypeDifference);
        }
    }
    static double[] MatrixData(IApp app,Matrix? matrix) {
        if(matrix==null)return [];
        double[] data=new double[16];matrix.GetMatrixData(ref data);return data;
    }

    static bool OnJointBoundary(V2 point,RectCut op,bool matingEnds) {
        const double tolerance=0.05; // mm; covers transient-BRep rounding and the 0.02 mm corner extension.
        for(int i=0;i<op.Points.Length;i++) {
            // Edges 1 and 3 are the two end faces of the actual tab / mortise.
            if(matingEnds&&i%2==0)continue;
            var start=op.Points[i];var edge=op.Points[(i+1)%op.Points.Length]-start;
            double lengthSquared=edge.Dot(edge);
            if(lengthSquared<=1e-12)continue;
            var nearest=start+edge*Math.Clamp((point-start).Dot(edge)/lengthSquared,0,1);
            if((point-nearest).Length<=tolerance)return true;
        }
        return false;
    }
}
