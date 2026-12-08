using DogBone.AddIn;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;

internal static class ObliqueTests {
    static void Check(bool value,string message){if(!value)throw new Exception(message);}

    // The native blank is extruded between two real skins in an arbitrary model frame.
    static void Board(IApp app,PartDocument doc,V3 origin,V3 normal,V3 across,V3 along,double tip,double t,double start,double stop) {
        var def=doc.ComponentDefinition;
        var bottom=origin-normal*(t/2);
        var plane=def.WorkPlanes.AddFixed(Coordinates.Point(app,bottom),Coordinates.Unit(app,across),Coordinates.Unit(app,normal.Cross(across)));
        var sketch=def.Sketches.Add(plane,false);
        Point2d At(double q,double s)=>sketch.ModelToSketchSpace(Coordinates.Point(app,bottom+across*q+along*s));
        sketch.SketchLines.AddAsTwoPointRectangle(At(-65,start),At(tip,stop));
        var ex=def.Features.ExtrudeFeatures.CreateExtrudeDefinition(sketch.Profiles.AddForSolid(),PartFeatureOperationEnum.kNewBodyOperation);
        ex.SetDistanceExtent(t/10,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        def.Features.ExtrudeFeatures.Add(ex);plane.Visible=false;
    }
    public static void PlacedPair(IApp app,AssemblyDocument root,PartDocument a,PartDocument b) {
        a.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
        b.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
        var x=new V3(1,0,0);var y=new V3(0,1,0);var z=new V3(0,0,1);
        // Both part files have identical local normals. Only their assembly transforms supply the 60° angle.
        double hA=5*Math.Sqrt(3)/2,hB=2*Math.Sqrt(3);
        Board(app,a,default,z,x,y,hA,3,-24,0);Board(app,b,default,z,x,y,-hB,6,0,24);
        a.Update();b.Update();
        var frame=Frame.Create(new(53,-19,87),new V3(.24,.39,1));
        var normalA=frame.V;var normalB=frame.U*(Math.Sqrt(3)/2)+frame.V*.5;
        var acrossA=frame.U;var acrossB=frame.U*(-.5)+frame.V*(Math.Sqrt(3)/2);
        void Place(int i,V3 u,V3 v,V3 n) {
            var occurrence=root.ComponentDefinition.Occurrences[i];occurrence.Grounded=false;
            var matrix=app.TransientGeometry.CreateMatrix();
            matrix.SetCoordinateSystem(Coordinates.Point(app,frame.Origin),Coordinates.Unit(app,u).AsVector(),
                Coordinates.Unit(app,v).AsVector(),Coordinates.Unit(app,n).AsVector());
            occurrence.SetTransformWithoutConstraints(matrix);
        }
        Place(1,acrossA,frame.N*-1,normalA);Place(2,acrossB,frame.N,normalB);root.Update();root.Activate();
        var parts=Enumerable.Range(1,2).SelectMany(i=>Targets.FromEntity(app,(Document)root,root.ComponentDefinition.Occurrences[i])).ToList();
        Check(parts.Count==2&&Math.Abs(parts[0].Frame.N.Dot(parts[1].Frame.N))>.999,"Fixture needs parallel local normals");
        var opt=new Options{JointAnchorKey=Session.PlateKey(parts[0]),Count=1,Margin=4,Clearance=.1,Diameter=1,Style=ReliefStyle.SideSemicircle,AutoSide=true};
        var session=new Session{App=app,Root=(Document)root,Plates=parts,Options=opt,Joints=true};
        var original=parts.Select(p=>History.Fingerprint(p.Body)).ToArray();
        session.Refresh();Check(session.Plan.JointPreviews.Count(r=>r.Join)==1,"Could not classify placed boards");
        FeatureWriter.Commit(session);
        bool Inside(int i,V3 world)=>Coordinates.Inside(parts[i].Body,Coordinates.Local(app,parts[i],world));
        var middle=frame.Origin+frame.N*12;var shoulder=frame.Origin+frame.N*2;
        Check(Inside(1,middle+acrossB*(hB-.02))&&!Inside(1,middle+acrossB*(hB+.02))&&!Inside(0,middle),"Wrong tab depth in assembly coordinates");
        Check(Inside(0,shoulder+acrossA*(hA-.02))&&!Inside(0,shoulder+acrossA*(hA+.02))&&!Inside(1,shoulder),"Wrong shoulder depth in assembly coordinates");
        var solids=parts.Select(p=>{var copy=app.TransientBRep.Copy(p.Body);app.TransientBRep.Transform(copy,p.Placement!);return copy;}).ToArray();
        app.TransientBRep.DoBoolean(solids[0],solids[1],BooleanTypeEnum.kBooleanTypeIntersect);
        Check(solids[0].Faces.Count==0||solids[0].Volume[1e-6]*1000<1e-6,"Assembly plates intersect after commit");
        app.TransactionManager.UndoTransaction();
        Check(original.SequenceEqual(new[]{a,b}.Select(doc=>History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]))),"Global undo lost source stock");
    }
    public static void EndPair(IApp app,PartDocument doc,string mode,double angle,double tA,double tB) {
        doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
        var basis=Frame.Create(new(17,-12,31),new V3(0.32,0.18,1));
        var origin=basis.Origin;var along=basis.N;var normalA=basis.V;var acrossA=basis.U;
        double radians=angle*Math.PI/180,c=Math.Cos(radians),s=Math.Sin(radians);
        var normalB=acrossA*s+normalA*c;var acrossB=normalA*s-acrossA*c;
        double hA=(tB+Math.Abs(c)*tA)/(2*s),hB=(tA+Math.Abs(c)*tB)/(2*s);
        double tipA=hA,tipB=-hB;
        switch(mode) {
            case "overlap": tipA=hA+0.7;tipB=hB+0.45;break;
            case "partial overlap": tipA=tipB=0;break;
            case "edge on face": tipA=hA+1;break;
            case "gap": tipB-=0.04;break;
            case "separated corners": tipA=-hA*0.95;tipB=-hB*0.95;break;
        }
        Board(app,doc,origin,normalA,acrossA,along,tipA,tA,-2,26);
        Board(app,doc,origin,normalB,acrossB,along,tipB,tB,0,24);
        if(mode=="blocker")Board(app,doc,origin+along*12,along,acrossA,normalA,1,2,-2,2);
        doc.Update();
        var bodies=doc.ComponentDefinition.SurfaceBodies;
        var plates=new[]{bodies[1],bodies[2]}.SelectMany(b=>Targets.FromEntity(app,(Document)doc,b)).ToList();
        var a=plates[0];var b=plates[1];var before=bodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
        bool finger=mode is "fingers" or "swap fingers";
        var opt=new Options{JointAnchorKey=Session.PlateKey(a),Kind=finger?JointKind.Fingers:JointKind.Tabs,
            Count=finger?3:2,Swap=mode is "swap fingers" or "swap tabs",UseMaxSegmentLength=mode=="adaptive",
            MaxSegmentLength=5,Margin=0,Clearance=0.12,Diameter=1,Extra=0.05,Style=ReliefStyle.SideSemicircle,AutoSide=true};
        var session=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,Options=opt};
        if(mode is "gap" or "separated corners") {
            Check(JointPlanner.Build(app,plates,opt,[]).Count==0,"Created tabs across empty space");
            return;
        }
        session.Refresh();
        var joins=session.Plan.JointPreviews.Where(r=>r.Join).ToArray();
        Check(joins.Length>0&&(mode is "adaptive" or "blocker"||joins.Length==opt.Count),"Lost oblique joint count");
        Check(session.Plan.Candidates.All(r=>r.Invalid==null),"Invalid relief on the angled end");
        Check(before.SequenceEqual(bodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Preview changed stock");
        if(mode=="corner contact") {
            double Alignment(Candidate c) {
                var frame=c.Plate.Frame;var relief=c.Relief!;
                return Math.Abs((frame.World(relief.Center)-frame.World(c.Corner.Point)).Unit.Dot(along));
            }
            Check(session.Plan.Candidates.Any(c=>c.Plate==b)&&session.Plan.Candidates.All(c=>c.Plate==b?
                Alignment(c)>1-1e-6:Alignment(c)<1e-6),"Automatic semicircle did not preserve the tongue flank and mortise stop");
            var corner=session.Plan.Candidates.First(c=>c.Plate==b);
            session.FlipDirection(corner.Id);
            Check(Alignment(session.Plan.Candidates.Single(c=>c.Id==corner.Id))<1e-6,"Manual direction was overridden");
            opt.SideOverrides.Clear();session.Refresh();
        }
        if(mode=="exclusions") {
            string[] ids=joins.Select(r=>r.JointId).ToArray();
            session.ToggleJoint(ids[0],true);
            Check(session.Plan.JointPreviews.Count(r=>r.Join&&!opt.ExcludedJoints.Contains(r.JointId))==1,"Exclusion lost the other tab");
            session.ToggleJoint(ids[1],true);
            Check(session.Plan.Rectangles.Count==0&&session.Plan.Candidates.Count==0,"Excluded seam still trimmed an end");
            opt.ExcludedJoints.Clear();session.Refresh();
        }
        double AtZ(RectCut r)=>r.Points.Select(q=>(r.Plate.Frame.World(q)-origin).Dot(along)).Average();
        void Mating(bool preview) {
            var sa=preview?a.PreviewBody!:a.Body;var sb=preview?b.PreviewBody!:b.Body;
            foreach(var join in joins) {
                double z=AtZ(join);
                Check(z>=0&&z<=24,"Joint exceeds the common part of the seam");
                if(mode=="blocker")Check(z<11||z>13,"Tab crossed third stock");
                bool ownerA=join.Plate==a;
                var point=origin+along*z;double half=ownerA?hA:hB;
                var across=ownerA?acrossA:acrossB;var solid=ownerA?sa:sb;
                Check(Coordinates.Inside(solid,point+across*(half-0.02))&&!Coordinates.Inside(solid,point+across*(half+0.02)),
                    "Native tip depth differs from the opposite plate's projected skins");
                Check(!Coordinates.Inside(ownerA?sb:sa,point),"Missing complementary opening");
                if(mode=="adaptive") {
                    var zs=join.Points.Select(q=>(join.Plate.Frame.World(q)-origin).Dot(along)).ToArray();
                    Check(zs.Max()-zs.Min()<=opt.MaxSegmentLength+1e-6,"Exceeded maximum segment length");
                }
            }
            if(!finger&&mode!="blocker") {
                var receiver=opt.Swap?sb:sa;var insert=opt.Swap?sa:sb;
                var axis=opt.Swap?acrossB:acrossA;double half=opt.Swap?hB:hA;
                var point=origin+along*0.25;
                Check(Coordinates.Inside(receiver,point+axis*(half-0.02))&&!Coordinates.Inside(insert,point),"Lost the end stop");
            }
            var hit=app.TransientBRep.Copy(sa);app.TransientBRep.DoBoolean(hit,app.TransientBRep.Copy(sb),BooleanTypeEnum.kBooleanTypeIntersect);
            Check(hit.Faces.Count==0||hit.Volume[1e-6]*1000<1e-6,"Angled blanks interfere");
            Check(new[]{sa,sb}.All(stock=>stock.FaceShells.Cast<FaceShell>().Count(shell=>!shell.IsVoid)==1),"Detached material on an angled board");
        }
        Mating(true);FeatureWriter.Commit(session);Mating(false);
        if(mode=="blocker")Check(History.Fingerprint(bodies[3])==before[2],"Changed the unselected third plate");
        if(mode=="edge on face") {
            var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Plan.JointPreviews.Where(r=>r.Join).Select(r=>r.JointId).SequenceEqual(joins.Select(r=>r.JointId)),"Edit changed the oblique joint IDs");
            FeatureWriter.Commit(edit);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Edit appended a joint");
            app.TransactionManager.UndoTransaction();
        }
        app.TransactionManager.UndoTransaction();
        Check(before.SequenceEqual(bodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo lost the original ends");
    }
}
