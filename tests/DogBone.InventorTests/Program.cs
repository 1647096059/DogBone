using System.Runtime.InteropServices;
using System.Text.Json;
using Inventor;
using DogBone.AddIn;
using DogBone.Core;
using IApp=Inventor.Application;
using File=System.IO.File;
using Directory=System.IO.Directory;

internal class Program {
    [DllImport("oleaut32.dll",PreserveSig=false)] static extern void GetActiveObject(ref Guid rclsid,IntPtr reserved,[MarshalAs(UnmanagedType.IUnknown)] out object obj);
    [DllImport("user32.dll",EntryPoint="PostMessageW")] static extern bool PostShortcutMessage(IntPtr window,uint message,IntPtr key,IntPtr flags);
    [STAThread] static int Main(string[] args) {
        // Match Inventor's physical pixel coordinates for native window bounds/captures.
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        Directory.CreateDirectory("artifacts");
        if(args.Contains("--assembly-context"))return AssemblyContextTests.Run();
        if(args.Contains("--dock-keyboard"))return DockedKeyboardTests.Run();
        var results=new List<object>();int failed=0;
        IApp app;
        try {var id=new Guid("B6B5DC40-96E3-11D2-B774-0060B0F159EF");GetActiveObject(ref id,IntPtr.Zero,out var obj);app=(IApp)obj;Console.WriteLine(app.SoftwareVersion.DisplayVersion);}
        catch(Exception e){File.WriteAllText("artifacts/inventor-tests.json",JsonSerializer.Serialize(new {status="blocked",reason="No running Inventor COM session. Open a licensed Inventor session manually before testing. No launch attempted.",error=e.Message},new JsonSerializerOptions{WriteIndented=true}));Console.WriteLine("BLOCKED: no running Inventor session; no launch attempted.");return 2;}
        if(args.Contains("--probe"))return 0;
        if(args.Contains("--picking"))return PickingTests.Run(app);
        if(args.Contains("--ui"))return UiTests.Run(app);
        if(args.Contains("--loader"))return LoaderTests.Run(app);
        if(args.Contains("--diagnose-joint"))return JointDiagnostics.Run(app,args);
        if(args.Contains("--trihedral-diagnostic"))return TrihedralTests.Diagnose(app);
        if(args.Contains("--diagnose-side")||args.Contains("--diagnose-side-auto")) {
            var name=args.FirstOrDefault(a=>a.StartsWith("--document="))?[11..];
            var root=name==null?app.ActiveDocument:app.Documents.Cast<Document>().Single(d=>d.DisplayName==name);
            root.Activate();
            bool auto=args.Contains("--diagnose-side-auto");
            var s=new Session{App=app,Root=root,Plates=Targets.Read(app,root)};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            s.Options.Diameter=2;s.Options.Style=ReliefStyle.SideSemicircle;s.Options.AutoSide=auto;s.Refresh();
            bool unchanged=s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before);
            var report=new {document=root.DisplayName,addInVersion=typeof(Session).Assembly.GetName().Version?.ToString(),utc=DateTime.UtcNow,
                options=s.Options,geometryUnchanged=unchanged,
                plates=s.Plates.Select(p=>new{p.BodyName,p.Thickness}),
                candidates=s.Plan.Candidates.Select(c=>new{c.Id,c.Plate.BodyName,c.Corner,c.Relief,c.Invalid,
                    reverseInvalid=auto?null:PlateReader.Validate(c.Plate,c.Corner,new Options{Diameter=2,Style=ReliefStyle.SideSemicircle,SideReverse=true}).Invalid})};
            File.WriteAllText(auto?"artifacts/side-auto-diagnostic.json":"artifacts/side-diagnostic.json",JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"Read-only side preview: {root.DisplayName}, {s.Plates.Count} boards, {s.Plan.Candidates.Count} reliefs, {s.Plan.Candidates.Count(c=>c.Invalid!=null)} invalid, geometry unchanged={unchanged}.");return unchanged?0:1;
        }
        if(args.Contains("--diagnose")) {
            var root=app.ActiveDocument;
            var s=new Session{App=app,Root=root,Plates=Targets.Read(app,root),Joints=true};s.Refresh();
            var report=new {document=root.DisplayName,addInVersion=typeof(Session).Assembly.GetName().Version?.ToString(),utc=DateTime.UtcNow,plates=s.Plates.Select(p=>new{p.BodyName,p.Thickness}),rectangles=s.Plan.Rectangles.Count,notes=s.Plan.Notes,candidates=s.Plan.Candidates.Select(c=>new{c.Plate.BodyName,c.Corner.Point,c.Corner.SpanA,c.Corner.SpanB,c.Invalid})};
            var json=JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true});File.WriteAllText("artifacts/model-diagnostic.json",json);
            Console.WriteLine($"Read-only preview: {s.Plates.Count} boards, {s.Plan.Rectangles.Count} joint operations, {s.Plan.Candidates.Count} reliefs, {s.Plan.Candidates.Count(c=>c.Relief==null)} invalid.");return 0;
        }
        bool Selected(string name) {var filter=args.FirstOrDefault(a=>a.StartsWith("--filter="))?[9..];return filter==null||name.Contains(filter,StringComparison.OrdinalIgnoreCase);}
        bool completed=false;
        var activations=new Queue<string>();
        string DocumentLabel(Document? document) {
            try{return document==null?"<none>":document.DisplayName+" ["+document.InternalName+"]";}
            catch(Exception e){return "<unavailable: "+e.Message+">";}
        }
        void Activated(Document document,EventTimingEnum timing,NameValueMap context,out HandlingCodeEnum handling) {
            handling=HandlingCodeEnum.kEventNotHandled;
            activations.Enqueue(DateTime.UtcNow.ToString("O")+" "+timing+" "+DocumentLabel(document));
            while(activations.Count>40)activations.Dequeue();
        }
        var events=app.ApplicationEvents;events.OnActivateDocument+=Activated;
        object FailureContext(Document? expected)=>new{expectedDocument=DocumentLabel(expected),activeDocument=DocumentLabel(app.ActiveDocument),activations=activations.ToArray()};
        void Report(){File.WriteAllText("artifacts/inventor-tests.json",JsonSerializer.Serialize(new{status=completed?(failed==0?"passed":"failed"):"running",version=app.SoftwareVersion.DisplayVersion,addInVersion=typeof(Session).Assembly.GetName().Version?.ToString(),utc=DateTime.UtcNow,results},new JsonSerializerOptions{WriteIndented=true}));}
        void Test(string name,Action<PartDocument> action,string shape="hole") {
            if(!Selected(name))return;
            PartDocument? doc=null;string? docId=null;activations.Clear();
            try {doc=Fixtures.Board(app,shape);doc.Activate();docId=doc.InternalName;action(doc);Console.WriteLine("PASS "+name);results.Add(new{name,passed=true});}
            catch(Exception e){failed++;Console.WriteLine("FAIL "+name+": "+e);results.Add(new{name,passed=false,error=e.ToString(),context=FailureContext(doc==null?null:(Document)doc)});}
            finally {
                if(docId!=null)try{app.Documents.Cast<Document>().FirstOrDefault(d=>d.InternalName==docId)?.Close(true);}catch(Exception e){failed++;results.Add(new{name=name+" cleanup",passed=false,error=e.ToString()});}
                Report();
            }
        }
        void AssemblyTest(string name,Action<AssemblyDocument,PartDocument,PartDocument> action,bool rotate=false) {
            if(!Selected(name))return;
            var dir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"DogBoneTests-"+Guid.NewGuid());Directory.CreateDirectory(dir);
            PartDocument? a=null,b=null;AssemblyDocument? root=null;activations.Clear();
            try {
                a=Fixtures.Board(app,"plain");a.SaveAs(System.IO.Path.Combine(dir,"a.ipt"),false);
                b=(PartDocument)app.Documents.Add(DocumentTypeEnum.kPartDocumentObject,app.FileManager.GetTemplateFile(DocumentTypeEnum.kPartDocumentObject),true);
                Fixtures.SecondBoard(app,b);b.SaveAs(System.IO.Path.Combine(dir,"b.ipt"),false);
                root=(AssemblyDocument)app.Documents.Add(DocumentTypeEnum.kAssemblyDocumentObject,app.FileManager.GetTemplateFile(DocumentTypeEnum.kAssemblyDocumentObject),true);
                var matrix=app.TransientGeometry.CreateMatrix();
                if(rotate)matrix.SetToRotation(0.71,app.TransientGeometry.CreateVector(1,2,3),app.TransientGeometry.CreatePoint());
                var oa=root.ComponentDefinition.Occurrences.Add(a.FullFileName,matrix);var ob=root.ComponentDefinition.Occurrences.Add(b.FullFileName,matrix);
                root.SelectSet.Select(oa);root.SelectSet.Select(ob);root.Activate();action(root,a,b);
                Console.WriteLine("PASS "+name);results.Add(new{name,passed=true});
            }catch(Exception e){failed++;Console.WriteLine("FAIL "+name+": "+e);results.Add(new{name,passed=false,error=e.ToString(),context=FailureContext(root==null?null:(Document)root)});}
            finally {
                foreach(Document? doc in new Document?[]{root==null?null:(Document)root,b==null?null:(Document)b,a==null?null:(Document)a})
                    if(doc!=null)try{doc.Close(true);}catch(Exception e){failed++;results.Add(new{name=name+" cleanup",passed=false,error=e.ToString()});}
                // Only the unique scratch directory created above is removed.
                try{Directory.Delete(dir,true);}catch(Exception e){failed++;results.Add(new{name=name+" files cleanup",passed=false,error=e.ToString()});}
                Report();
            }
        }
        Session Session(PartDocument doc)=>new(){App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc)};
        // Geometry/history cases explicitly supply their fixture boards. Empty-command selection is covered by PickingTests.
        Session OpenForGeometry(Document root,bool joints,JointKind kind) {
            var session=CommandSessions.Open(app,root,joints,kind);
            if(session.Plates.Count==0)foreach(var plate in Targets.Read(app,root))session.SetSelected(plate,true);
            if(joints)session.Options.JointAnchorKey=DogBone.AddIn.Session.PlateKey(session.Plates[0]);
            return session;
        }
        static void Check(bool b,string message){if(!b)throw new Exception(message);}
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
        Test($"Maximum segment length: {kind}, unequal connections, history and undo",doc=> {
            Fixtures.SecondBoard(app,doc);
            Fixtures.SecondBoard(app,doc,0,0.6,0.6,6);
            var options=JsonSerializer.Deserialize<Options>($"{{\"Kind\":{(int)kind},\"Count\":3,\"Margin\":6,\"UseMaxSegmentLength\":true,\"MaxSegmentLength\":25,\"Style\":1,\"AutoSide\":true}}")!;
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=options};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();s.Refresh();
            var counts=s.Plan.JointPreviews.Where(r=>r.Join).GroupBy(r=>r.ConnectionId).Select(g=>g.Count()).Order().ToArray();
            Check(counts.SequenceEqual(kind==JointKind.Tabs?new[]{2,3}:new[]{3,5}),"Connections did not independently adapt to their lengths: "+string.Join(",",counts));
            foreach(var r in s.Plan.JointPreviews.Where(r=>r.Join))
                Check((r.Points[1]-r.Points[0]).Length<=25+1e-6,"Actual end finger exceeds maximum length");
            Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Adaptive joints produced invalid reliefs");
            Check(s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Preview changed native geometry");
            FeatureWriter.Commit(s);var committed=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Plan.JointPreviews.Where(r=>r.Join).GroupBy(r=>r.ConnectionId).Select(g=>g.Count()).Order().SequenceEqual(counts),"Edit lost adaptive layout");
            var recipe=History.Read(doc.ComponentDefinition.Features.ClientFeatures[1]);
            using var saved=JsonDocument.Parse(JsonSerializer.Serialize(recipe.Options));
            Check(saved.RootElement.GetProperty("UseMaxSegmentLength").GetBoolean()&&saved.RootElement.GetProperty("MaxSegmentLength").GetDouble()==25,"Saved recipe lost maximum length");
            FeatureWriter.Commit(edit);Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Edit appended history");
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(committed),"Edit undo changed adaptive joint geometry");
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Undo lost baseline");
        },"plain");
        foreach(bool overlap in new[]{false,true})
        Test($"Finger end reserves retain one board without extra end reliefs, overlap={overlap}",doc=> {
            if(overlap)Fixtures.SecondBoard(app,doc,5.4,0);else Fixtures.SecondBoard(app,doc);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Fingers,Margin=6,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            foreach(int quantity in new[]{3,4})foreach(bool swapped in new[]{false,true}) {
                s.Options.Count=quantity;s.Options.Swap=swapped;s.Refresh();
                foreach(double x in new[]{1.0,5,95,99}) {
                    var point=new V3(x,overlap?57:63,3);
                    Check(s.Plates.Count(p=>Coordinates.Inside(p.PreviewBody!,point))==1,"Both end reserves were cut away or left overlapping");
                }
                Check(s.Plan.Candidates.All(c=>c.Invalid==null),"End reserves created invalid reliefs");
                Check(!s.Plan.Candidates.Any(c=>Math.Abs(c.World.X-6)<1e-4||Math.Abs(c.World.X-94)<1e-4),"Unintended shoulder relief at end reserve boundary");
                Check(s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"End reserve preview changed model");
            }
            FeatureWriter.Commit(s);
            foreach(double x in new[]{1.0,99})Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Count(b=>Coordinates.Inside(b,new V3(x,overlap?57:63,3)))==1,"Native end ownership differs from preview");
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"End reserve undo failed");
        },"plain");
        foreach(bool swap in new[]{false,true})
        Test($"Three-board fingers retain a common corner, swap={swap}",doc=> {
            TrihedralTests.Prepare(app,doc);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Fingers,Count=4,Margin=6,Swap=swap,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            foreach(bool adaptive in new[]{false,true}) {
                s.Options.UseMaxSegmentLength=adaptive;s.Options.MaxSegmentLength=25;s.Refresh();
                Check(s.Plates.Count(p=>Coordinates.Inside(p.PreviewBody!,Coordinates.Local(app,p,new V3(1.5,1.5,1.5))))==1,"Shared corner is empty or overlapping");
                Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Three-board fingers have invalid reliefs");
                Check(s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Preview changed native three-board geometry");
            }
            FeatureWriter.Commit(s);
            Check(doc.ComponentDefinition.SurfaceBodies.Count==3,"Three-board operation changed body count");
            Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Count(b=>Coordinates.Inside(b,new V3(1.5,1.5,1.5)))==1,"Committed shared corner was removed");
            Check(doc.ComponentDefinition.Features.ExtrudeFeatures.Cast<ExtrudeFeature>().All(e=>e.HealthStatus==HealthStatusEnum.kUpToDateHealth),"Unhealthy three-board features");
            var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();FeatureWriter.Commit(edit);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Three-board edit appended a node");
            app.TransactionManager.UndoTransaction();app.TransactionManager.UndoTransaction();
            Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Three-board undo lost baseline");
        },"plain");
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
        Test($"Maximum segment length panel and old recipe compatibility: {kind}",doc=> {
            Fixtures.SecondBoard(app,doc);
            var legacy=JsonSerializer.Deserialize<Options>("{\"Count\":4,\"Margin\":6}")!;legacy.Kind=kind;
            Check(!legacy.UseMaxSegmentLength&&legacy.Count==4,"Old recipe unexpectedly selected adaptive layout");
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=legacy};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            using var form=new CommandForm(s,false){TopLevel=false,FormBorderStyle=FormBorderStyle.None};form.Show();
            var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            T Field<T>(string name)=>(T)typeof(CommandForm).GetField(name,flags)!.GetValue(form)!;
            var toggle=form.Controls.Find("ByMaxSegmentLength",true).Cast<CheckBox>().Single();
            var countControl=Field<NumericUpDown>("count");var maximum=Field<NumericUpDown>("maxLength");
            Check(countControl.Enabled&&!maximum.Enabled&&!toggle.Checked,"Old fixed-count mode disabled");
            Check(countControl.Parent is ParameterGrid grid&&grid.Fields.Any(f=>ReferenceEquals(f.Editor,countControl)&&
                f.Caption==(kind==JointKind.Tabs?"榫头数量":"总齿段数")),"Ambiguous quantity caption");
            Check(Field<ToolTip>("hints").GetToolTip(countControl)?.Contains(kind==JointKind.Tabs?"榫眼":"两块板")==true,"Quantity tooltip does not explain its meaning");
            toggle.Checked=true;maximum.Value=25;
            typeof(CommandForm).GetMethod("RefreshPlan",flags)!.Invoke(form,null);
            Check(!countControl.Enabled&&maximum.Enabled&&s.Options.UseMaxSegmentLength&&s.Options.MaxSegmentLength==25,"Panel did not enable or apply maximum length");
            toggle.Checked=false;typeof(CommandForm).GetMethod("RefreshPlan",flags)!.Invoke(form,null);
            Check(countControl.Enabled&&!maximum.Enabled&&!s.Options.UseMaxSegmentLength&&s.Options.Count==4,"Toggle discarded fixed quantity");
            Check(s.Plan.JointPreviews.Count(r=>r.Join)==4,"Fixed quantity calculation changed");
            Check(s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Panel changed native geometry");form.Close();
        },"plain");
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})foreach(bool overlap in new[]{false,true})
        Test($"Individual joint exclusion: {kind}, overlap={overlap}, paired geometry, history and undo",doc=> {
            if(overlap)Fixtures.SecondBoard(app,doc,5.4,0);else Fixtures.SecondBoard(app,doc);
            var s=Session(doc);s.Joints=true;s.Options.Kind=kind;s.Options.WithDogBones=true;s.Refresh();
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            var ids=s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().Order().ToArray();
            Check(ids.Length==3&&s.Plan.JointPreviews.GroupBy(r=>r.JointId).All(g=>g.Count()==2&&g.Count(r=>r.Join)==1),"Joint operations are not paired");
            var pair=s.Plan.JointPreviews.Where(r=>r.JointId==ids[1]).ToList();
            var volumes=s.Plates.Select(p=>p.PreviewBody!.Volume[0.001]).ToArray();int reliefs=s.Plan.Candidates.Count;
            s.ToggleJoint(ids[1]);
            Check(s.Plan.JointPreviews.Count==6&&s.Options.ExcludedJoints.Contains(ids[1]),"Excluded marker was lost");
            Check(s.Plan.Rectangles.All(r=>r.JointId!=ids[1]||!r.Join),"Excluded owner still adds material");
            foreach(var op in pair) {
                var center=op.Points.Aggregate(default(V2),(sum,p)=>sum+p)*0.25;
                var sample=op.Plate.Frame.World(center,(op.Plate.Bottom+op.Plate.Top)/2);
                bool intact=kind==JointKind.Tabs||Coordinates.Inside(op.Plate.Baseline??op.Plate.Body,sample);
                Check(Coordinates.Inside(op.Plate.PreviewBody!,sample)==(!op.Join&&intact),"Excluded pair retains a tab or lacks intact receiving material");
            }
            Check(s.Plan.Candidates.Count<reliefs,"Excluded slot still has associated dogbones");
            Check(s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Exclusion modified native bodies");
            s.Options.Diameter=2;s.Options.Clearance=0.15;s.Refresh();Check(s.Plan.JointPreviews.Any(r=>r.JointId==ids[1]),"Diameter/clearance refresh changed joint identity");
            s.Options.Diameter=3;s.Options.Clearance=0.1;s.ToggleJoint(ids[1]);
            Check(s.Plates.Select(p=>p.PreviewBody!.Volume[0.001]).Zip(volumes).All(v=>Math.Abs(v.First-v.Second)<1e-7),"Restore changed joint geometry");
            s.Options.Swap=true;s.Refresh();Check(s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().Order().SequenceEqual(ids),"Swap changed spatial joint identities");
            s.Options.Swap=false;s.Plates.Reverse();s.Refresh();Check(s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().Order().SequenceEqual(ids),"Reordering boards changed joint identities");
            s.Plates.Reverse();s.ToggleJoint(ids[1]);s.ToggleJoint(ids[1],true);Check(s.Options.ExcludedJoints.Count==1,"Ctrl exclusion restored a joint");
            FeatureWriter.Commit(s);var committed=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Options.ExcludedJoints.SetEquals([ids[1]])&&edit.Plan.JointPreviews.Count==6,"Saved exclusion did not restore");
            edit.ToggleJoint(ids[1]);FeatureWriter.Commit(edit);Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Editing appended instead of replacing");
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(committed),"Undo did not restore excluded joint state");
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Undo did not restore input");
            s.Refresh();foreach(var id in ids)s.ToggleJoint(id,true);
            Check(s.Plan.Rectangles.Count==0&&s.Plan.Candidates.Count==0,"All excluded joints still change the baseline");
        },"plain");
        Test("Individual joint exclusion preserves unchanged participant across save and reopen",doc=> {
            Fixtures.SecondBoard(app,doc);var s=Session(doc);s.Joints=true;s.Refresh();
            foreach(var id in s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().ToArray())s.ToggleJoint(id,true);
            foreach(var corner in PlateReader.Scan(app,s.Plates[0],s.Options)) {
                s.Manual[corner.Id]=corner;
                s.State.Click(corner.Id,false);
            }
            s.Refresh();
            Check(s.Plan.Rectangles.Count==0&&s.Plan.Candidates.Count==4,"Standalone hole should remain when all joints excluded");
            FeatureWriter.Commit(s);var recipe=History.Read(doc.ComponentDefinition.Features.ClientFeatures[1]);
            Check(recipe.Context.Count==1,"Unchanged counterpart is missing from saved context");
            var path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"DogBoneExclusion-"+Guid.NewGuid()+".ipt");PartDocument? reopened=null;
            try {
                doc.SaveAs(path,false);doc.Close(true);reopened=(PartDocument)app.Documents.Open(path,true);
                var edit=History.Edit(app,(Document)reopened,reopened.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
                Check(edit.Plates.Count==2&&edit.Plan.JointPreviews.Select(r=>r.JointId).Distinct().Count()==3,"Reopen lost excluded joint participant");
                edit.ToggleJoint(edit.Options.ExcludedJoints.First());FeatureWriter.Commit(edit);
                Check(reopened.ComponentDefinition.Features.ClientFeatures.Count==1,"Restoring connection created an extra node");
            }finally{reopened?.Close(true);if(File.Exists(path))File.Delete(path);}
        });
        AssemblyTest("Individual joint exclusion restores unchanged assembly counterpart",(root,a,b)=> {
            a.Activate();Fixtures.Cut(app,a,3,2,6,4);root.Activate();
            foreach(ComponentOccurrence occurrence in root.ComponentDefinition.Occurrences)root.SelectSet.Select(occurrence);
            var s=new Session{App=app,Root=(Document)root,Plates=Targets.Read(app,(Document)root),Joints=true};s.Refresh();
            foreach(var id in s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().ToArray())s.ToggleJoint(id,true);
            var receiver=s.Plates.Single(p=>p.Document.InternalName==a.InternalName);
            foreach(var corner in PlateReader.Scan(app,receiver,s.Options)) {
                s.Manual[corner.Id]=corner;
                s.State.Click(corner.Id,false);
            }
            s.Refresh();
            FeatureWriter.Commit(s);Check(a.ComponentDefinition.Features.ClientFeatures.Count==1&&b.ComponentDefinition.Features.ClientFeatures.Count==0,"Unchanged part received an unnecessary feature");
            var edit=History.Edit(app,(Document)root,a.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Plates.Count==2,"Unchanged assembly counterpart is unavailable for restore");
            edit.ToggleJoint(edit.Options.ExcludedJoints.First());FeatureWriter.Commit(edit);
            Check(a.ComponentDefinition.Features.ClientFeatures.Count==1&&b.ComponentDefinition.Features.ClientFeatures.Count==1,"Restored pair was not written to both parts");
            app.TransactionManager.UndoTransaction();Check(b.ComponentDefinition.Features.ClientFeatures.Count==0,"Global undo left restored counterpart feature");
        },true);
        Test("Rectangular through hole: four candidates, native history, undo and redo",doc=> {
            double before=doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001];var s=Session(doc);s.Refresh();
            Check(s.Plan.Candidates.Count==4,"Expected four inner corners");Check(s.Plan.Candidates.All(c=>c.Relief!=null),"Unexpected invalid corner");
            FeatureWriter.Commit(s);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Model history node missing");
            Check(doc.ComponentDefinition.SurfaceBodies.Count==1,"Must preserve body count");Check(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]<before,"No material removed");
            app.TransactionManager.UndoTransaction();Check(Math.Abs(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-before)<1e-6,"Undo failed");
            app.TransactionManager.RedoTransaction();Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Redo failed");
        });
        Test("Preview and manual exclusion never change native geometry",doc=> {
            double volume=doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001];int features=doc.ComponentDefinition.Features.Count;
            var s=Session(doc);s.Refresh();var c=s.Plan.Candidates[0];s.Add(c,true);s.Options.Diameter=4;s.Refresh();
            Check(!s.State.Enabled(c.Id),"Exclusion lost on refresh");Check(doc.ComponentDefinition.Features.Count==features,"Preview added a native feature");
            Check(Math.Abs(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-volume)<1e-8,"Preview altered native body");
        });
        Test("Board selection can remove all, restore and add by face without changing model",doc=> {
            Fixtures.SecondBoard(app,doc);var s=Session(doc);s.Refresh();
            var initial=s.Plates.ToList();var before=initial.Select(p=>History.Fingerprint(p.Body)).ToArray();
            s.SetSelected(initial[1],false);s.Refresh();Check(s.Plates.Count==1&&s.Plan.Candidates.All(c=>c.Plate.Id==initial[0].Id),"Excluded board remains in plan");
            s.SetSelected(initial[0],false);s.Refresh();Check(s.Plates.Count==0&&s.Plan.Candidates.Count==0,"Empty selection silently selected all");
            s.ToggleTargets(initial[0].Body.Faces[1]);s.Refresh();Check(s.Plates.Count==1,"Face click did not restore board");
            s.ToggleTargets(initial[0].Body.Faces[1]);s.Refresh();Check(s.Plates.Count==0,"Second click did not cancel board");
            s.SetSelected(initial[1],true);s.Refresh();Check(s.Plates.Count==1&&s.Plates[0].Id==initial[1].Id,"List reselect failed");
            Check(initial.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Selection altered geometry");
        });
        Test("Global and individual semicircle directions persist through edit and undo",doc=> {
            var s=Session(doc);s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();var first=s.Plan.Candidates[0];var second=s.Plan.Candidates[1];
            s.Options.SideReverse=true;s.Refresh();
            var reversed=s.Plan.Candidates.Single(c=>c.Id==first.Id);Check((reversed.Relief!.Center-first.Relief!.Center).Length>1,"Global reverse did not move relief");
            s.FlipDirection(first.Id);var flipped=s.Plan.Candidates.Single(c=>c.Id==first.Id);
            Check((flipped.Relief!.Center-first.Relief.Center).Length<1e-6,"Individual override failed");
            Check(s.Options.SideFor(second.Id),"Individual reverse affected other corners");
            FeatureWriter.Commit(s);var volume=doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001];
            var edited=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edited.Refresh();
            Check(edited.Options.SideReverse&&!edited.Options.SideFor(first.Id)&&edited.Options.SideFor(second.Id),"Directions not restored");
            Check((edited.Plan.Candidates.Single(c=>c.Id==first.Id).Relief!.Center-first.Relief.Center).Length<1e-6,"Restored preview differs");
            bool locked=false;try{edited.SetSelected(edited.Plates[0],false);}catch(ArgumentException){locked=true;}Check(locked,"Editing changed batch membership");
            edited.FlipDirection(first.Id);FeatureWriter.Commit(edited);app.TransactionManager.UndoTransaction();
            Check(Math.Abs(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-volume)<1e-6,"Direction edit undo failed");
        });
        Test("Panel shows selected boards and switches picking and individual direction modes",doc=> {
            Fixtures.SecondBoard(app,doc);var s=Session(doc);using var form=new CommandForm(s,false){TopLevel=false,FormBorderStyle=FormBorderStyle.None};form.Show();System.Windows.Forms.Application.DoEvents();
            IEnumerable<Control> All(Control c)=>c.Controls.Cast<Control>().SelectMany(x=>new[]{x}.Concat(All(x)));
            T Named<T>(string name) where T:Control=>All(form).OfType<T>().Single(c=>c.Name==name);
            var select=Named<Button>("BoardSelect");var one=Named<CheckBox>("FlipOne");var preview=Named<Button>("PreviewButton");
            Check(select.Text.Contains("2 块"),"Selected board count is missing");
            Check(select.Text.Contains("选择中"),"Model picking not active on open");
            select.PerformClick();Check(!select.Text.Contains("选择中"),"Selector did not release preview editing");
            select.PerformClick();Check(select.Text.Contains("选择中"),"Selector did not reactivate");
            All(form).OfType<Button>().Single(b=>b.Tag is ReliefStyle style&&style==ReliefStyle.SideSemicircle).PerformClick();
            Named<Button>("DirectionB").PerformClick();Check(s.Options.SideReverse,"Global direction button failed");
            preview.PerformClick();
            s.FlipDirection(s.Plan.Candidates[0].Id);Check(s.Options.SideOverrides.Count==1,"Single corner override missing");
            Named<Button>("DirectionA").PerformClick();Check(!s.Options.SideReverse&&s.Options.SideOverrides.Count==0,"Global switch did not reset single overrides");
            Named<Button>("DirectionAuto").PerformClick();Check(s.Options.AutoSide,"Automatic direction control failed");
            Named<Button>("DirectionB").PerformClick();Check(!s.Options.AutoSide&&s.Options.SideReverse,"Explicit direction did not leave automatic mode");
            select.PerformClick();
            Check(!one.Enabled,"Pending settings left single-corner editing enabled");
            preview.PerformClick();
            one.Checked=true;Check(!select.Text.Contains("选择中"),"Direction mode failed to release board selection");
            select.PerformClick();Check(!one.Checked,"Board selection failed to release direction mode");form.Close();
        });
        Test("Native preview draws selection highlights and directional reliefs without changing model",doc=> {
            Fixtures.SecondBoard(app,doc);var s=Session(doc);s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            using(var preview=new Preview(s)) {
                preview.PickingMode=BoardPickingMode.Boards;
                s.SetSelected(s.Plates[1],false);
                s.Refresh();
                typeof(Preview).GetMethod("UpdateDisplay",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(preview,null);
                preview.PickingMode=BoardPickingMode.None;
                preview.FlippingDirection=true;
                s.FlipDirection(s.Plan.Candidates[0].Id);
                preview.Draw();
            }
            Check(s.KnownPlates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Highlights changed geometry");
        });
        Test("BRep snapshot roundtrip preserves volume, bounds and hole containment",doc=> {
            var body=doc.ComponentDefinition.SurfaceBodies[1];var copy=History.LoadBody(app,History.SaveBody(app,body));
            Check(copy.IsSolid&&copy.Faces.Count==body.Faces.Count,"Snapshot topology mismatch");
            Check(Math.Abs(copy.Volume[0.001]-body.Volume[0.001])<1e-6,"Snapshot changed volume");
            Check(Coordinates.Inside(copy,new(10,10,3))&&!Coordinates.Inside(copy,new(45,30,3)),"Snapshot lost the through hole");
        });
        Test("Edit restores parameters, replaces history, and can be undone",doc=> {
            var original=Session(doc);original.Refresh();original.Add(original.Plan.Candidates[0],true);FeatureWriter.Commit(original);
            double volume=doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001];
            var edited=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);
            Check(edited.State.Excluded.Count==1,"Saved correction lost");edited.Options.Diameter=4;edited.Refresh();FeatureWriter.Commit(edited);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Editing duplicated history");
            Check(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]<volume,"Edit did not enlarge relief");
            app.TransactionManager.UndoTransaction();Check(Math.Abs(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-volume)<1e-6,"Edit undo failed");
        });
        Test("Native edits during preview reject commit without adding plugin history",doc=> {
            var s=Session(doc);s.Refresh();Fixtures.Cut(app,doc,1,1,2,2);bool rejected=false;
            try{FeatureWriter.Commit(s);}catch(ArgumentException){rejected=true;}
            Check(rejected,"Stale preview was committed");Check(doc.ComponentDefinition.Features.ClientFeatures.Count==0,"Rejected commit left history");
        });
        Test("Explicit edit loads original input, cancels without changes and replaces one node",doc=> {
            var original=OpenForGeometry((Document)doc,false,JointKind.Tabs);original.Refresh();FeatureWriter.Commit(original);
            var before=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);
            var repeat=CommandSessions.Edit(app,(Document)doc);repeat.Refresh();
            Check(repeat.Editing.Count==1&&repeat.Plan.Candidates.Count==4,"Repeat did not restore original recipe");
            Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Opening repeat changed model");
            repeat.Options.Diameter=4;repeat.Refresh();FeatureWriter.Commit(repeat);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Repeat stacked a node");
            app.TransactionManager.UndoTransaction();Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Repeat undo failed");
            Check(CommandSessions.Edit(app,(Document)doc).Editing.Count==1,"Edit without tree selection failed");
        });
        Test("Append dogbones after native cut preserves both batches and supports undo and explicit edit",doc=> {
            var original=OpenForGeometry((Document)doc,false,JointKind.Tabs);original.Refresh();FeatureWriter.Commit(original);
            Fixtures.Cut(app,doc,7,2,8.5,4);
            var before=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);int extrudes=doc.ComponentDefinition.Features.ExtrudeFeatures.Count;
            var next=OpenForGeometry((Document)doc,false,JointKind.Tabs);next.Refresh();
            Check(next.Editing.Count==0&&next.Plan.Candidates.Count==4,"New command must recognize only the new hole on current geometry: "+string.Join(";",next.Plan.Candidates.Select(c=>c.Id+":"+c.Invalid)));
            Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Opening new preview changed model");
            FeatureWriter.Commit(next);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==2,"New command replaced prior history");
            var after=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);Check(after!=before,"New relief removed no material");
            Check(History.Read(doc.ComponentDefinition.Features.ClientFeatures[1]).Batch==original.Batch,"Original batch lost");
            app.TransactionManager.UndoTransaction();
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1&&doc.ComponentDefinition.Features.ExtrudeFeatures.Count==extrudes&&History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Undo did not preserve native cut and first batch");
            app.TransactionManager.RedoTransaction();Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==after,"Append redo failed");
            bool ambiguous=false;try{CommandSessions.Edit(app,(Document)doc);}catch(ArgumentException){ambiguous=true;}Check(ambiguous,"Multiple batches need an explicit node");
            doc.SelectSet.Select(doc.ComponentDefinition.Features.ClientFeatures[2]);var edit=CommandSessions.Edit(app,(Document)doc);edit.Refresh();
            Check(edit.Batch==next.Batch&&edit.Plan.Candidates.Count==4,"Explicit edit loaded wrong batch");
            FeatureWriter.Commit(edit);Check(doc.ComponentDefinition.Features.ClientFeatures.Count==2,"Newest edit stacked history");
        });
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
            Test("Append "+kind+" after native changes accepts previously processed and new boards",doc=> {
                var original=OpenForGeometry((Document)doc,false,JointKind.Tabs);original.Refresh();FeatureWriter.Commit(original);
                Fixtures.Cut(app,doc,7,2,8.5,4);Fixtures.SecondBoard(app,doc);
                var before=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
                var next=OpenForGeometry((Document)doc,true,kind);next.Options.WithDogBones=false;next.Refresh();
                Check(next.Editing.Count==0&&next.Plan.Rectangles.Any(r=>r.Join)&&next.Plan.Rectangles.Any(r=>!r.Join),"New joint did not use current board pair");
                FeatureWriter.Commit(next);Check(doc.ComponentDefinition.Features.ClientFeatures.Count==2&&doc.ComponentDefinition.SurfaceBodies.Count==2,"New joint lost prior batch or bodies");
                Check(History.Read(doc.ComponentDefinition.Features.ClientFeatures[2]).Options.Kind==kind,"Wrong joint kind");
                Check(doc.ComponentDefinition.Features.ExtrudeFeatures.Cast<ExtrudeFeature>().All(e=>e.HealthStatus==HealthStatusEnum.kUpToDateHealth),"Unhealthy appended joint");
                app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1&&doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Joint undo lost native changes");
            });
        foreach(var style in new[]{ReliefStyle.Bisector,ReliefStyle.SideSemicircle})
            Test("Append skips existing "+style+" reliefs but keeps excluded corners",doc=> {
                var original=OpenForGeometry((Document)doc,false,JointKind.Tabs);original.Options.Style=style;original.Options.Diameter=4;original.Refresh();original.Add(original.Plan.Candidates[0],true);FeatureWriter.Commit(original);
                var next=OpenForGeometry((Document)doc,false,JointKind.Tabs);next.Options.Style=style;next.Refresh();
                Check(next.Plan.Candidates.Count==1&&next.Plan.Candidates[0].Relief!=null,"Already cut larger reliefs were reselected, or uncut corner was lost: "+string.Join(";",next.Plan.Candidates.Select(c=>$"{c.Id}: {c.Invalid ?? "valid"}, center={c.PreviewRelief(next.Options).Center.X},{c.PreviewRelief(next.Options).Center.Y}")));
                FeatureWriter.Commit(next);Check(doc.ComponentDefinition.Features.ClientFeatures.Count==2,"Excluded corner could not be appended");
                var done=OpenForGeometry((Document)doc,false,JointKind.Tabs);done.Options.Style=style;done.Refresh();Check(done.Plan.Candidates.Count==0,"Repeated command proposed no-effect reliefs");
            });
        Test("Explicit edit of an older node reports downstream native changes without mutating preview geometry",doc=> {
            var original=OpenForGeometry((Document)doc,false,JointKind.Tabs);original.Refresh();FeatureWriter.Commit(original);Fixtures.Cut(app,doc,7,2,8.5,4);
            var before=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);doc.SelectSet.Select(doc.ComponentDefinition.Features.ClientFeatures[1]);
            var edit=CommandSessions.Edit(app,(Document)doc);edit.Refresh();
            Check(edit.Notice.Contains("几何与保存时有差异")&&edit.Plan.Candidates.Any(c=>c.Relief!=null),"Changed geometry did not produce a usable edit preview with a notice");
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1&&History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Old edit preview changed downstream geometry");
            var next=OpenForGeometry((Document)doc,false,JointKind.Tabs);next.Refresh();Check(next.Editing.Count==0&&next.Plan.Candidates.Count==4,"Tree selection incorrectly turned a new command into edit");
        });
        AssemblyTest("Append assembly dogbones after native changes preserves per-part history and global undo",(root,a,b)=> {
            Fixtures.Cut(app,a,3,2,6,4);root.Update();root.SelectSet.Clear();
            foreach(ComponentOccurrence occurrence in root.ComponentDefinition.Occurrences)root.SelectSet.Select(occurrence);
            var original=OpenForGeometry((Document)root,false,JointKind.Tabs);original.Refresh();FeatureWriter.Commit(original);
            Fixtures.Cut(app,a,7,2,8.5,4);root.Update();root.SelectSet.Clear();
            foreach(ComponentOccurrence occurrence in root.ComponentDefinition.Occurrences)root.SelectSet.Select(occurrence);
            var before=History.Fingerprint(a.ComponentDefinition.SurfaceBodies[1]);
            var next=OpenForGeometry((Document)root,false,JointKind.Tabs);next.Refresh();Check(next.Editing.Count==0&&next.Plan.Candidates.Count==4,"Assembly new command restored old geometry: "+string.Join(";",next.Plan.Candidates.Select(c=>c.Id+":"+c.Invalid)));
            FeatureWriter.Commit(next);Check(a.ComponentDefinition.Features.ClientFeatures.Count==2,"Assembly did not append part history");
            app.TransactionManager.UndoTransaction();Check(a.ComponentDefinition.Features.ClientFeatures.Count==1&&History.Fingerprint(a.ComponentDefinition.SurfaceBodies[1])==before,"Assembly undo lost prior part changes");
        });
        Test("Open notch has exactly two internal corners",doc=> {var s=Session(doc);s.Refresh();Check(s.Plan.Candidates.Count==2&&s.Plan.Candidates.All(c=>c.Relief!=null),"Notch recognition mismatch");},"notch");
        Test("External rectangle has no dogbone candidates",doc=>{var s=Session(doc);s.Refresh();Check(s.Plan.Candidates.Count==0,"Convex outline misidentified");},"plain");
        Test("Blind pocket cannot produce through dogbones",doc=>{var s=Session(doc);s.Refresh();Check(s.Plan.Candidates.All(c=>c.Relief==null),"Blind pocket accepted");},"blind");
        Test("Manual candidate obeys the same wall check as automatic recognition",doc=> {
            var s=Session(doc);s.Refresh();var c=s.Plan.Candidates.First();var options=new Options{MinWall=100};
            Check(PlateReader.Validate(c.Plate,c.Corner,options).Relief==null,"Manual selection bypassed minimum wall check");
        });
        Test("Along-edge semicircle commits four through reliefs",doc=> {
            var s=Session(doc);s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();
            Check(s.Plan.Candidates.Count==4&&s.Plan.Candidates.All(c=>c.Relief!=null),"Semicircle candidates invalid");FeatureWriter.Commit(s);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Semicircle history missing");
        });
        Test("Shallow semicircle automatic direction fits both mirrored corners at one cutter size",doc=> {
            Fixtures.Cut(app,doc,4,5.8,6,7);
            var s=OpenForGeometry((Document)doc,false,JointKind.Tabs);s.Options.Diameter=2;s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();
            Check(s.Plan.Candidates.Count==2,"Expected two shallow notch corners");
            Check(s.Plan.Candidates.All(c=>c.Relief!=null),"Automatic direction left a short-edge error");
            Check(s.Plan.Candidates.All(c=>Math.Abs(c.Relief!.Radius-1.05)<1e-8),"Automatic direction changed cutter size");
            var fitted=s.Plan.Candidates.Single(c=>c.Corner.SpanA<2.01);
            s.FlipDirection(fitted.Id);Check(s.Plan.Candidates.Single(c=>c.Id==fitted.Id).Invalid!=null,"Single flip ignored actual automatic direction or overrode explicit short-side choice");
            s.Refresh();Check(s.Plan.Candidates.Single(c=>c.Id==fitted.Id).Invalid!=null,"Refresh silently replaced explicit direction");
            s.FlipDirection(fitted.Id);Check(s.Plan.Candidates.All(c=>c.Relief!=null),"Flipping back failed to restore fit");
            var impossible=new Corner(fitted.Corner.Point,fitted.Corner.A,fitted.Corner.B,0.5,0.5);
            Check(PlateReader.Validate(fitted.Plate,impossible,new Options{Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true}).Invalid!=null,"Automatic direction accepted two undersized edges");
            var before=History.Fingerprint(s.Plates[0].Body);FeatureWriter.Commit(s);
            var reliefRadius=FeatureWriter.ReliefProfileRadiusCm(s.Plan.Candidates[0].Relief!);
            var cylinders=doc.ComponentDefinition.SurfaceBodies[1].Faces.Cast<Face>().Where(f=>f.SurfaceType==SurfaceTypeEnum.kCylinderSurface).ToArray();
            Check(cylinders.Length>0&&cylinders.All(f=>Math.Abs(((Cylinder)f.Geometry).Radius-reliefRadius)<1e-8),"Generated waterlines have different radii");
            var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Plan.Candidates.All(c=>c.Relief!=null),"Automatic direction was not restored");
            Check(edit.Options.AutoSide&&edit.Options.SideOverrides.Count==1,"Automatic mode or individual choice was not saved");
            var next=OpenForGeometry((Document)doc,false,JointKind.Tabs);next.Options.Diameter=2;next.Options.Style=ReliefStyle.SideSemicircle;next.Refresh();
            Check(next.Plan.Candidates.Count==0,"Automatic direction reselected completed shallow reliefs");
            Check(!JsonSerializer.Deserialize<Options>("{\"SideReverse\":true}")!.AutoSide,"Older saved directions must retain explicit behavior");
            app.TransactionManager.UndoTransaction();Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Automatic relief undo failed");
        },"plain");
        Test("Invalid semicircle preview uses requested radius and actual attempted center",doc=> {
            Fixtures.Cut(app,doc,4,5.8,6,7);
            var s=Session(doc);s.Options.Diameter=2;s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();
            Check(s.Plan.Candidates.Any(c=>c.Invalid!=null),"Expected a short-edge error in explicit direction");
            using var preview=new Preview(s);preview.Draw();
            var graphics=(ClientGraphics)typeof(Preview).GetField("graphics",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(preview)!;
            var circles=graphics.Cast<GraphicsNode>().Select(n=>n[1]).OfType<CurveGraphics>().Select(g=>g.Curve).OfType<Inventor.Circle>().ToList();
            Check(circles.Count==4,"Both board surfaces must show each requested circle");
            Check(circles.All(c=>Math.Abs(c.Radius-0.105)<1e-8),"Invalid marker has a different radius from the cutter");
            foreach(var c in s.Plan.Candidates) {
                var expected=c.Plate.Frame.World(c.Corner.Point+c.Corner.A*1.05,c.Plate.Top);
                Check(circles.Any(circle=>(Coordinates.Mm(circle.Center)-expected).Length<1e-6),"Invalid preview moved circle away from attempted cut");
            }
        },"plain");
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
        foreach(bool withDogBones in new[]{false,true})
            Test(kind+": unused margin notch does not reject intact joint roots, dogbones="+withDogBones,doc=> {
                Fixtures.SecondBoard(app,doc);
                Fixtures.Cut(app,doc,0,5.7,0.3,6);
                var before=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
                var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Kind=kind,Margin=6,Count=3,Clearance=0.1,WithDogBones=withDogBones}};
                s.Refresh();Check(s.Plan.Rectangles.Count>0,"Unused end notch rejected the whole connection");
                if(withDogBones) {
                    Check(s.Plan.Candidates.All(c=>c.World.X>3.001),"A pre-existing notch was included in joint reliefs");
                    s.Options.Style=ReliefStyle.SideSemicircle;
                    s.Options.AutoSide=true;
                    s.Options.Diameter=2;
                    s.Refresh();
                }
                if(withDogBones)Check(s.Plan.Candidates.Count>0&&s.Plan.Candidates.All(c=>c.Invalid==null),"Expected valid combined dogbones: "+string.Join("; ",s.Plan.Candidates.Where(c=>c.Invalid!=null).Select(c=>$"{c.Plate.BodyName} ({c.World.X:F2},{c.World.Y:F2},{c.World.Z:F2}): {c.Invalid}")));
                Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Preview changed native bodies");
                FeatureWriter.Commit(s);Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Joint changed body count");
                Check(!Coordinates.Inside(doc.ComponentDefinition.SurfaceBodies[1],new(2,59,3)),"Existing margin notch was filled");
                Check(doc.ComponentDefinition.Features.ExtrudeFeatures.Cast<ExtrudeFeature>().All(e=>e.HealthStatus==HealthStatusEnum.kUpToDateHealth),"Unhealthy margin-notch joint");
                app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Undo did not restore preexisting notch");
            },"plain");
        foreach(var edgeCase in new[]{"flush","overhang","closed"})
        Test($"Rectangular tab at a local board edge: {edgeCase}",doc=> {
            // The receiver has a through opening at X=20..20.16. A projecting
            // insert tip would leave a 0.12 mm shoulder with no room for relief.
            if(edgeCase!="closed")Fixtures.Cut(app,doc,2,2.6,2.016,3.7);
            Fixtures.SecondBoard(app,doc,3,0.6,0.3,edgeCase=="flush"?2.0:2.012);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=2,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            double LastTab()=>s.Plan.JointPreviews.Where(r=>r.Join).SelectMany(r=>r.Points.Select(q=>
                Coordinates.World(app,r.Plate,r.Plate.Frame.World(q,r.Plate.Top)).X)).Max();
            s.Refresh();
            double edge=LastTab();
            Console.WriteLine($"Terminal tab: X={edge:F4} mm. "+string.Join(" | ",s.Plan.Notes));
            if(edgeCase=="flush") {
                Check(Math.Abs(edge-20)<0.001,$"Terminal tab stopped at {edge:F4} mm instead of the local edge at 20 mm");
                Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Open slot created invalid reliefs: "+
                    string.Join(" | ",s.Plan.Candidates.Where(c=>c.Invalid!=null).Select(c=>
                        $"{c.Plate.BodyName} {c.World} spans {c.Corner.SpanA:F4}/{c.Corner.SpanB:F4} {c.Invalid}")));
                FeatureWriter.Commit(s);
                Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Edge tab changed body count");
                app.TransactionManager.UndoTransaction();
                Check(before.SequenceEqual(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo lost original edge");
                s.Options.Margin=1;s.Refresh();
                Check(LastTab()+s.Options.Clearance+s.Options.Diameter/2+s.Options.Extra+0.02<=19.001,
                    "The pocket or its cutter entered the explicit reserve at the local edge");
            }else {
                Check(edge<18,"Closed slot lost its terminal locating wall");
                Check(Coordinates.Inside(s.Plates[0].PreviewBody!,new V3(20,31.5,3)),"Closed slot was cut through its locating wall");
            }
        },"plain");
        foreach(var crossing in new[]{"interior","end","short","opening"})
        Test("Third panel at rectangular seam: "+crossing,doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            // Receiver A lies below Z=3 and the inserted board B starts there.
            // The third plate ends against B at Y=29. Its edge crosses the slot
            // allowance on A, where a matching recess fits the existing plate.
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            double lo=crossing switch {"interior"=>13,"end"=>100,"short"=>3.2,_=>13};
            double hi=lo+3;
            if(crossing!="opening"&&crossing!="end")Fixtures.Cut(app,doc,lo/10,0,hi/10,2.9);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            TrihedralTests.Box(app,doc,lo,0,-12,hi,crossing=="opening"?28:29,45);
            doc.Update();
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=3,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
            var receiver=s.Plates[0];var inserted=s.Plates[1];
            s.Options.JointAnchorKey=DogBone.AddIn.Session.PlateKey(inserted);
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            s.Refresh();
            var pair=s.Plan.JointPreviews.Where(r=>ReferenceEquals(r.Plate,inserted)&&r.Join&&
                s.Plan.JointPreviews.Any(slot=>slot.JointId==r.JointId&&ReferenceEquals(slot.Plate,receiver))).ToList();
            var spans=pair.Select(r=>r.Points.Select(p=>Coordinates.World(app,r.Plate,r.Plate.Frame.World(p,r.Plate.Top)).X).ToArray())
                .Select(xs=>(Start:xs.Min(),End:xs.Max())).OrderBy(x=>x.Start).ToArray();
            Console.WriteLine(string.Join(", ",spans.Select(x=>$"{x.Start:F2}–{x.End:F2}"))+" | "+string.Join(" | ",s.Plan.Notes));
            Check(spans.Length>0,"Lost all tabs on the main seam");
            if(crossing=="opening") {
                Check(spans.Length==3&&spans.Any(x=>x.Start<lo&&x.End>hi),"A panel outside the slot envelope split the seam");
            }else {
                Check(spans.All(x=>x.End<=lo-2.5||x.Start>=hi+2.5),"A tab crosses the third panel or lacks an end shoulder");
                Check(s.Plan.Candidates.Where(c=>ReferenceEquals(c.Plate,receiver)).All(c=>c.World.X<lo-0.5||c.World.X>hi+0.5),"A dogbone reaches the third-panel recess");
                if(crossing=="interior")Check(spans.Any(x=>x.End<lo)&&spans.Any(x=>x.Start>hi),"Lost one run of usable tabs");
                if(crossing=="short")Check(spans.All(x=>x.Start>hi),"An unusably short remnant gained a tab");
            }
            if(crossing is "interior" or "end") {
                var shoulders=crossing=="interior"?new[]{lo-0.5,hi+0.5}:new[]{lo-0.5};
                void CheckShoulders(SurfaceBody body) {
                    foreach(double x in shoulders)
                        Check(Coordinates.Inside(body,new V3(x,30.5,1.5)),"The receiving board lost its shoulder at the third panel");
                }
                CheckShoulders(receiver.PreviewBody!);
                Check(before.SequenceEqual(s.Plates.Select(p=>History.Fingerprint(p.Body))),"Preview changed the original boards");
                FeatureWriter.Commit(s);
                var bodies=doc.ComponentDefinition.SurfaceBodies;
                Check(bodies.Count==3,"The third-panel joint changed the number of bodies");
                CheckShoulders(bodies.Cast<SurfaceBody>().Single(b=>b.Name==receiver.BodyName));
                app.TransactionManager.UndoTransaction();
                Check(before.SequenceEqual(bodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo did not restore the three original boards");
            }
        },"plain");
        foreach(bool overlapping in new[]{false,true})
        Test($"Legacy recipe: cross plate leaves a five-millimetre corner end, overlap={overlapping}",doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,104,40,2);
            TrihedralTests.Box(app,doc,0,0,overlapping?0:2,104,2,40);
            TrihedralTests.Box(app,doc,5,-10,-10,8,12,12);
            doc.Update();
            var selected=def.SurfaceBodies.Cast<SurfaceBody>().Take(2)
                .Select(b=>Targets.FromEntity(app,(Document)doc,b).Single()).ToList();
            var neighbor=def.SurfaceBodies[3];
            var before=History.Fingerprint(neighbor);
            var session=new Session{App=app,Root=(Document)doc,Plates=selected,Joints=true,Options=new Options{
                Count=2,Margin=15,Diameter=2,Clearance=0.1,Style=ReliefStyle.SideSemicircle,AutoSide=true,WholeTabSeam=false,
                JointAnchorKey=DogBone.AddIn.Session.PlateKey(selected[0])
            }};
            session.Refresh();
            var tabs=session.Plan.JointPreviews.Where(op=>op.Join).ToArray();
            Check(tabs.Length==3,"Expected two tabs on the main seam and one below the cross plate");
            var shortTab=tabs.Single(op=>op.OpenEndTab);
            var x=shortTab.Points.Select(p=>shortTab.Plate.Frame.World(p).X).Order().ToArray();
            Check(Math.Abs(x[0])<0.001&&Math.Abs(x[^1]-2.45)<0.001,"The short tab did not meet the free end");
            var endReliefs=session.Plan.Candidates.Where(c=>c.World.X<5).ToArray();
            Check(endReliefs.Length==2&&endReliefs.All(c=>c.Relief!=null&&c.Invalid==null),"The terminal slot and tab need valid dogbones");
            Check(session.Plan.InterferenceFailures.Count==0,"The new tab interfered with its receiver");
            var slot=session.Plan.JointPreviews.Single(r=>r.JointId==shortTab.JointId&&!r.Join);
            var center=shortTab.Plate.Frame.World((shortTab.Points[0]+shortTab.Points[2])*0.5,
                (shortTab.Plate.Bottom+shortTab.Plate.Top)*0.5);
            FeatureWriter.Commit(session);
            Check(Coordinates.Inside(shortTab.Plate.Body,center)&&!Coordinates.Inside(slot.Plate.Body,center),
                "The short joint did not transfer to the native features");
            Check(History.Fingerprint(def.SurfaceBodies[3])==before,"The third plate was modified");
            var edit=History.Edit(app,(Document)doc,def.Features.ClientFeatures[1]);edit.Refresh();
            Check(!edit.Options.UseWholeTabSeam&&edit.Plan.JointPreviews.Select(r=>r.JointId).SequenceEqual(session.Plan.JointPreviews.Select(r=>r.JointId)),
                "Editing a saved recipe switched the layout or its exclusion IDs");
            app.TransactionManager.UndoTransaction();
        },"plain");
        Test("Fixed count across a broken seam ignores unselected stock and trims paired overlap",doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            Fixtures.Cut(app,doc,4,3.22,6,5);
            TrihedralTests.Box(app,doc,0,29,1.5,100,32,55);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            s.Options.Margin=10;s.Options.Count=3;s.Options.WithDogBones=false;
            s.Refresh();
            var withoutNeighbor=s.Plan.JointPreviews.Select(JointPlanner.Signature).ToArray();
            TrihedralTests.Box(app,doc,22,28,-2,25,33,7);
            doc.Update();
            var neighbor=def.SurfaceBodies[3];
            var before=def.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
            s.Refresh();
            Check(s.Plan.JointPreviews.Select(JointPlanner.Signature).SequenceEqual(withoutNeighbor),"An unselected body changed the layout");
            var tabs=s.Plan.JointPreviews.Where(r=>r.Join).ToArray();
            var slots=s.Plan.JointPreviews.Where(r=>!r.Join).ToArray();
            Check(tabs.Length==3&&slots.Length==3&&tabs.All(t=>slots.Count(r=>r.JointId==t.JointId)==1),"The seam did not receive three paired tabs");
            Check(slots.All(r=>r.Points.All(p=>r.Plate.Frame.World(p).X>=10-1e-6&&r.Plate.Frame.World(p).X<=90+1e-6)),"The slots entered the reserves");
            Check(s.Plan.JointPreviews.Select(r=>r.ConnectionId).Distinct().Count()==1,"The same seam produced independent connections");
            var insert=tabs[0].Plate;
            Check(s.Plan.Rectangles.Any(r=>r.Plate==insert&&r.InsertEndTrim)&&
                !Coordinates.Inside(insert.PreviewBody!,new V3(50,30.5,2)),"The unused run retained overlapping stock");
            TrihedralTests.AssertMating(app,s);
            s.ToggleJoint(tabs[0].JointId,true);
            Check(s.Plan.InterferenceFailures.Count==0,"Exclusion retained material from the removed tab");
            s.ToggleJoint(tabs[0].JointId);
            FeatureWriter.Commit(s);
            Check(History.Fingerprint(neighbor)==before[2],"The unselected body was modified");
            Check(!Coordinates.Inside(insert.Body,new V3(50,30.5,2)),"Native stock still overlaps in the unused run");
            var edit=History.Edit(app,(Document)doc,def.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Options.UseWholeTabSeam&&edit.Plan.JointPreviews.Select(r=>r.JointId).SequenceEqual(s.Plan.JointPreviews.Select(r=>r.JointId)),
                "Editing the current recipe lost the seam or its IDs");
            app.TransactionManager.UndoTransaction();
            Check(before.SequenceEqual(def.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo did not restore the input");
        },"plain");
        foreach(string mode in new[]{"tee","corner","cross","excluded"})
            Test("Sibling insert end trim: "+mode,doc=>InsertEndTests.Check(app,doc,mode),"plain");
        AssemblyTest("Oblique 2D joint: angle and unequal thickness from occurrence placement",(root,a,b)=>ObliqueTests.PlacedPair(app,root,a,b));
        foreach(var sample in new[]{("overlap",60.0,3.0,6.0),("partial overlap",45.0,3.0,6.0),("edge on face",60.0,2.0,2.0),
            ("corner contact",57.6,2.0,2.0),("obtuse",120.0,3.0,6.0),("fingers",35.0,2.0,3.0),("swap fingers",65.0,3.0,2.0),
            ("swap tabs",57.6,2.0,3.0),("adaptive",60.0,2.0,4.0),("exclusions",60.0,2.0,4.0),("blocker",60.0,2.0,3.0),
            ("gap",57.6,2.0,2.0),("separated corners",57.6,2.0,2.0)})
            Test("Oblique 2D joint: "+sample.Item1,doc=>ObliqueTests.EndPair(app,doc,sample.Item1,sample.Item2,sample.Item3,sample.Item4),"plain");
        foreach(string mode in new[]{"left","right","gap","root gap","existing slot","partial overlap"})
        Test("Recessed receiver butt edge: "+mode,doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            bool right=mode=="right";
            double near=mode=="gap"?2.25:2;
            TrihedralTests.Box(app,doc,-4,right?-60:near,0,104,right?0:60,3);
            var receiverStock=def.SurfaceBodies[1];
            // The returns lie outside the seam but put remote vertices on both sides of the insert.
            double lo=right?-1:-12,hi=right?14:4;
            TrihedralTests.Box(app,doc,-4,lo,0,-0.4,hi,3,receiverStock);
            TrihedralTests.Box(app,doc,mode=="partial overlap"?75:100.4,lo,0,104,hi,3,receiverStock);
            if(mode=="existing slot")TrihedralTests.Box(app,doc,-4,-12,0,104,0,3,receiverStock);
            double insertTop=mode=="root gap"?-0.07:right?43:3;
            TrihedralTests.Box(app,doc,0,0,right?0:-40,100,2,insertTop);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            s.Options.Count=2;s.Options.Margin=0;s.Options.Diameter=2;s.Options.AutoSide=true;s.Options.Style=ReliefStyle.SideSemicircle;
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            if(mode is "gap" or "root gap" or "existing slot") {
                var ops=JointPlanner.Build(app,s.Plates,s.Options,[]);
                Check(ops.Count==0,"Bridged an air gap or filled an existing through slot");
                return;
            }
            s.Refresh();
            var receiver=s.Plates[0];var insert=s.Plates[1];
            var tabs=s.Plan.JointPreviews.Where(r=>r.Join&&r.Plate==insert).Select(r=>r.Points.Select(q=>insert.Frame.World(q).X).ToArray()).OrderBy(xs=>xs.Min()).ToArray();
            Check(tabs.Length>=2&&tabs[0].Min()<30&&tabs[^1].Max()>70,"Failed to use the recessed edge across its length");
            Check(tabs.Zip(tabs.Skip(1)).All(pair=>pair.First.Max()<pair.Second.Min()),"Duplicated a contact run");
            Check(s.Plan.Candidates.All(c=>c.Invalid==null),"The added rim produced invalid reliefs");
            FeatureWriter.Commit(s);
            foreach(var xs in tabs) {
                var point=new V3(xs.Average(),1,1.5);
                Check(Coordinates.Inside(insert.Body,point)&&!Coordinates.Inside(receiver.Body,point),"Lost the tab or its mating slot");
            }
            var land=new V3((tabs[0].Max()+tabs[1].Min())/2,1,1.5);
            Check(Coordinates.Inside(receiver.Body,land)&&!Coordinates.Inside(insert.Body,land),"The receiver has no land between the tabs");
            app.TransactionManager.UndoTransaction();
            Check(before.SequenceEqual(def.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo did not restore both boards");
        },"plain");
        foreach(bool mirrored in new[]{false,true})
        Test($"Flush edge joins a closed slot, mirrored={mirrored}",doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,mirrored?30:0,0,82,mirrored?64:32,3);
            TrihedralTests.Box(app,doc,62,mirrored?29.75:31,0,82,mirrored?31:32.25,3,def.SurfaceBodies[1]);
            TrihedralTests.Box(app,doc,68,mirrored?12:31,0,82,mirrored?31:50,3,def.SurfaceBodies[1]);
            TrihedralTests.Box(app,doc,0,30,0,82,32,55);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            var receiver=s.Plates[0];var insert=s.Plates[1];
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            s.Options.Count=2;s.Options.Margin=0;s.Options.Diameter=2;
            s.Options.Style=ReliefStyle.SideSemicircle;s.Options.AutoSide=true;
            foreach(bool adaptive in new[]{true,false}) {
                s.Options.UseMaxSegmentLength=adaptive;s.Options.MaxSegmentLength=25;
                s.Refresh();
                var tabs=s.Plan.JointPreviews.Where(op=>op.Join&&op.Plate==insert).Select(op=>op.Points.Select(p=>insert.Frame.World(p).X).ToArray()).ToList();
                Check(tabs.Any(xs=>xs.Max()<62)&&tabs.Any(xs=>xs.Min()>68),"Lost the long open edge or short closed end");
                Check(tabs.All(xs=>xs.Max()+s.Options.Clearance<=62||xs.Min()-s.Options.Clearance>=68),"Cut a slot into the 0.25 mm lip");
                Check(adaptive?tabs.All(xs=>xs.Max()-xs.Min()<=25.001):tabs.Count==2,"Layout ignored the requested count or maximum length");
            }
            Check(s.Plan.Candidates.All(c=>c.Invalid==null),"The mixed seam produced invalid reliefs");
            FeatureWriter.Commit(s);
            foreach(var op in s.Plan.JointPreviews.Where(op=>op.Join)) {
                var center=(op.Points[0]+op.Points[2])*0.5;
                var point=insert.Frame.World(center,(insert.Top+insert.Bottom)/2);
                Check(Coordinates.Inside(insert.Body,point)&&!Coordinates.Inside(receiver.Body,point),"Tab or mating slot was lost at commit");
            }
            app.TransactionManager.UndoTransaction();
            Check(before.SequenceEqual(def.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo lost the original rails");
        },"plain");
        Test("Coplanar stock repair in panel previews, generates and undoes both changes",doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,60,2);
            TrihedralTests.Box(app,doc,0,25,0,100,27,50);
            TrihedralTests.Box(app,doc,0,0,0,100,59,2);
            doc.Update();
            var bodies=def.SurfaceBodies;
            var plates=new[]{bodies[1],bodies[2]}.SelectMany(b=>Targets.FromEntity(app,(Document)doc,b)).ToList();
            string spareName=bodies[3].Name;
            var before=bodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
            var s=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,
                Options=new Options{JointAnchorKey=DogBone.AddIn.Session.PlateKey(plates[0]),WithDogBones=false,WholeTabSeam=false}};
            using var form=new CommandForm(s,false);
            form.Show();System.Windows.Forms.Application.DoEvents();
            Button ControlButton(string name)=>(Button)form.Controls.Find(name,true).Single();
            ControlButton("PreviewButton").PerformClick();
            var repair=ControlButton("RepairStock");var apply=ControlButton("ApplyNext");
            Check(repair.Visible&&repair.Text.Contains(spareName)&&!apply.Enabled,"Missing explicit repair for duplicate");
            repair.PerformClick();
            Check(apply.Enabled&&!repair.Visible&&s.Plan.JointPreviews.Any(op=>op.Join),"Repair did not generate a valid preview");
            Check(before.SequenceEqual(bodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Preview removed native material");
            apply.PerformClick();
            Check(def.Features.ClientFeatures.Count==1&&def.Features.DeleteFaceFeatures.Count==1&&
                !bodies.Cast<SurfaceBody>().Any(b=>b.Name==spareName&&b.Faces.Count>0),"Could not commit both correction and join");
            var edit=History.Edit(app,(Document)doc,def.Features.ClientFeatures[1]);edit.Refresh();FeatureWriter.Commit(edit);
            Check(def.Features.DeleteFaceFeatures.Count==1&&def.Features.ClientFeatures.Count==1,"Edit duplicated the stock correction or joint");
            app.TransactionManager.UndoTransaction();app.TransactionManager.UndoTransaction();
            Check(before.SequenceEqual(bodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"A single batch undo did not restore the original stock");
        },"plain");
        foreach(bool duplicateReceiver in new[]{true,false})
        Test($"Coplanar stock covers seam, receiver={duplicateReceiver}",doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,60,2);
            TrihedralTests.Box(app,doc,0,25,0,100,27,50);
            TrihedralTests.Box(app,doc,0,22,-4,2,30,35);
            if(duplicateReceiver)TrihedralTests.Box(app,doc,0,2,0,100,58,2);
            else TrihedralTests.Box(app,doc,0,25,0,100,27,46);
            doc.Update();
            var bodies=def.SurfaceBodies;
            var plates=new[]{bodies[1],bodies[2]}.SelectMany(body=>Targets.FromEntity(app,(Document)doc,body)).ToList();
            var duplicate=bodies[4];var mate=plates[duplicateReceiver?0:1];
            var session=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,
                Options=new Options{JointAnchorKey=DogBone.AddIn.Session.PlateKey(plates[0]),WithDogBones=false,WholeTabSeam=false}};
            string message="";
            try{session.Refresh();}catch(ArgumentException e){message=e.Message;}
            Check(message.StartsWith($"{plates[0].BodyName} / {plates[1].BodyName}：邻板 {duplicate.Name} 与 {mate.BodyName} 的板面重合"),
                "The duplicate and its coincident plate were not identified: "+message);
            Check(message.Contains("98.00")&&message.Contains(bodies[3].Name),"Lost the first blocker's 2 mm contribution: "+message);
            def.Features.DeleteFaceFeatures.Add(duplicate.FaceShells[1],false);
            doc.Update();
            session.Refresh();
            Check(session.Plan.JointPreviews.Any(op=>op.Join)&&session.Plan.Notes.Any(note=>note.Contains(bodies[3].Name)),
                "Removing the duplicate should allow tabs past the real blocker");
        },"plain");
        foreach(string order in new[]{"together","left first","right first","remote overhang","0.00006 mm offset","unequal counts"})
            Test("Capped insert corner: "+order,doc=>TrihedralTests.CappedInsert(app,doc,order),"plain");
        Test("Capped insert corner: semicircle needs stock behind the opposite wall",doc=> {
            Fixtures.Cut(app,doc,3,3,11,7);
            var corner=new Corner(new(30,30),new(1,0),new(0,1),70,30);
            var options=new Options{Diameter=2,Extra=0.05,MinWall=0.5,Style=ReliefStyle.SideSemicircle};
            Candidate Validate()=>PlateReader.Validate(Targets.Read(app,(Document)doc).Single(),corner,options);
            Check(Validate().Relief!=null,"A backed locating wall was rejected");
            Fixtures.Cut(app,doc,-1,3,2.992,7);
            var thin=Validate();
            Check(thin.Relief==null&&thin.Invalid?.Contains("定位边")==true,"A 0.08 mm stop was accepted with MinWall=0.5 mm");
        },"plain");
        Test("Capped insert corner: oblique rectangular tool keeps its actual footprint",doc=> {
            var plate=Targets.Read(app,(Document)doc).Single();
            var origin=new V2(45,25);var x=new V2(0.8,0.6);var y=new V2(-0.6,0.8);
            var cut=new RectCut(plate,false,[origin,origin+x*12,origin+x*12+y*2,origin+y*2]);
            var tool=SolidOps.Tool(app,cut);
            Check(Math.Abs(tool.Volume[1e-6]*1000-12*2*plate.Thickness)<1e-6,"Preview cutter volume differs from the rotated sketch");
            Check(Coordinates.Inside(tool,plate.Frame.World(origin+x*6+y,3))&&
                !Coordinates.Inside(tool,plate.Frame.World(origin+x*6-y,3)),"Preview cutter crosses a rotated locating face");
        },"plain");
        foreach(double margin in new[]{6.0,1.0,0.0})
        Test("Rectangular corner mating: three 2 mm boards, reserve "+margin,doc=> {
            TrihedralTests.UserCorner(app,doc);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=3,Margin=margin,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();s.Refresh();
            Check(s.Plan.JointPreviews.Where(r=>r.Join).Count()==9,"Expected three paired tabs per connection");
             var unified=s.Plan.JointPreviews.GroupBy(r=>r.JointId).Where(g=>g.Select(r=>r.Plate).Distinct().Count()==3).ToArray();
             Check(unified.Length>0&&unified.All(g=>g.Count(r=>r.Join)==2&&g.Count(r=>!r.Join)==2),"Three-board links were not unified into shared joints");
            File.WriteAllText($"artifacts/corner-mating-{margin}.json",JsonSerializer.Serialize(new{s.Plan.Notes,
                rectangles=s.Plan.Rectangles.Select(r=>new{r.Plate.BodyName,r.Join,r.Points}),
                candidates=s.Plan.Candidates.Select(c=>new{c.Plate.BodyName,c.World,c.Corner,c.Invalid})},new JsonSerializerOptions{WriteIndented=true}));
            TrihedralTests.AssertMating(app,s);
            Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Unsafe corner reliefs: "+string.Join(";",s.Plan.Candidates.Where(c=>c.Invalid!=null).Select(c=>c.Invalid)));
            Check(before.SequenceEqual(s.Plates.Select(p=>History.Fingerprint(p.Body))),"Preview modified original boards");
            FeatureWriter.Commit(s);
            foreach(var p in s.Plates)p.PreviewBody=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Single(b=>b.Name==p.BodyName);
            TrihedralTests.AssertMating(app,s);
            app.TransactionManager.UndoTransaction();Check(before.SequenceEqual(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo changed input");
        },"plain");
        foreach(var mode in new[]{(reverse:false,swap:true,adaptive:false),(reverse:true,swap:false,adaptive:true),(reverse:true,swap:true,adaptive:false)})
        Test($"Rectangular corner robustness: reverse={mode.reverse}, swap={mode.swap}, adaptive={mode.adaptive}",doc=> {
            TrihedralTests.UserCorner(app,doc);var plates=Targets.Read(app,(Document)doc);if(mode.reverse)plates.Reverse();
            var s=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=3,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true,Swap=mode.swap,UseMaxSegmentLength=mode.adaptive,MaxSegmentLength=25}};
            var before=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();s.Refresh();
            Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Unsafe swapped corner relief");TrihedralTests.AssertMating(app,s);
            Check(s.Plan.Notes.Any(n=>n.Contains("两端预留采用")),"Adjusted reserve was not reported");
            FeatureWriter.Commit(s);var committed=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
            foreach(var p in s.Plates)p.PreviewBody=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Single(b=>b.Name==p.BodyName);
            TrihedralTests.AssertMating(app,s);
            var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Options.Margin==0&&edit.Options.Swap==mode.swap&&edit.Options.UseMaxSegmentLength==mode.adaptive,"History lost requested layout options");
            TrihedralTests.AssertMating(app,edit);FeatureWriter.Commit(edit);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Edit appended a node");
            app.TransactionManager.UndoTransaction();Check(committed.SequenceEqual(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo edit changed geometry");
            app.TransactionManager.UndoTransaction();Check(before.SequenceEqual(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Undo did not restore input");
        },"plain");
        Test("Relief isolation: an unselected blocker does not split the seam or change the relief preview",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            TrihedralTests.Box(app,doc,44,29.5,-2,47,31.5,5);
            doc.Update();
            var plates=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Take(2)
                .SelectMany(body=>Targets.FromEntity(app,(Document)doc,body)).ToList();
            var blocker=doc.ComponentDefinition.SurfaceBodies[3];
            var s=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=3,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true,
                    JointAnchorKey=DogBone.AddIn.Session.PlateKey(plates[0])}};
            var original=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
            blocker.Visible=true;
            s.Refresh();
            Check(s.Plan.Candidates.Any(c=>c.Relief!=null),"Fixture has no valid reliefs");
            var visibleJoints=s.Plan.Rectangles.Select(JointPlanner.Signature).ToArray();
            var visibleReliefs=s.Plan.Candidates.Select(c=>(c.Id,c.Relief,c.Invalid)).ToArray();
            var tabs=s.Plan.JointPreviews.Where(x=>x.Join).Select(r=>r.Points.Select(p=>r.Plate.Frame.World(p).X).ToArray()).ToArray();
            Check(tabs.Length==3&&tabs.Any(xs=>xs.Min()<44&&xs.Max()>47),"The unselected blocker split or moved the middle tab");
            blocker.Visible=false;
            s.Refresh();
            Check(visibleJoints.SequenceEqual(s.Plan.Rectangles.Select(JointPlanner.Signature)),"Joint geometry depends on blocker visibility");
            Check(visibleReliefs.SequenceEqual(s.Plan.Candidates.Select(c=>(c.Id,c.Relief,c.Invalid))),"Relief geometry depends on blocker visibility");
            Check(original.SequenceEqual(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint)),"Preview changed native bodies");
        },"plain");
        Test("Relief isolation: excluding the entire connection leaves existing holes alone",doc=> {
            Fixtures.SecondBoard(app,doc);
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            s.Refresh();
            Check(s.Plan.JointPreviews.Count>0,"Fixture has no connection to exclude");
            s.Options.ExcludedJoints.UnionWith(s.Plan.JointPreviews.Select(op=>op.JointId));
            s.Refresh();
            Check(s.Plan.Rectangles.Count==0&&s.Plan.Candidates.Count==0,"Disabling a connection brought existing corners into its preview");
        });
        Test("Relief isolation: narrow tab count follows the effective cutter diameter",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,20,65,3);
            TrihedralTests.Box(app,doc,0,29,3,20,32,55);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            s.Options.Count=10;
            string shortage="";
            try{s.Refresh();}catch(ArgumentException e){shortage=e.Message;}
            Check(shortage.Contains("设置 10 个榫头")&&shortage.Contains("最多可布置"),"Unexpected quantity reduction: "+shortage);
            s.Options.Count=2;s.Refresh();
            var tabs=s.Plan.JointPreviews.Where(x=>x.Join).ToArray();
            Check(tabs.Length==2,"Failed to apply a feasible fixed count after the shortage");
            foreach(var tab in tabs) {
                var xs=tab.Points.Select(p=>tab.Plate.Frame.World(p).X).ToArray();
                Check(xs.Max()-xs.Min()+1e-6>=s.Options.Diameter+2*s.Options.Extra,"Nominal tab is narrower than the effective cutter diameter");
            }
        },"plain");
        Test("Relief isolation: opposite inserts stagger through the common panel",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            TrihedralTests.Box(app,doc,0,29,-52,100,32,0);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);s.Refresh();
            var top=s.Plates[1];var bottom=s.Plates[2];
            Check(new[]{top,bottom}.All(p=>s.Plan.JointPreviews.Any(r=>r.Join&&ReferenceEquals(r.Plate,p))),"An insert did not receive a tab");
            Check(s.Plan.Candidates.Any(c=>c.Relief!=null)&&s.Plan.Candidates.All(c=>c.Invalid==null),
                "Staggered tabs yielded invalid reliefs: "+string.Join(" / ",s.Plan.Candidates.Where(c=>c.Invalid!=null)
                    .Select(c=>$"{c.Plate.BodyName} ({c.World.X:F2},{c.World.Y:F2},{c.World.Z:F2}) {c.Corner.SpanA:F2}/{c.Corner.SpanB:F2}: {c.Invalid}")));
            void CheckGap(SurfaceBody upper,SurfaceBody lower) {
                var overlap=app.TransientBRep.Copy(upper);
                app.TransientBRep.DoBoolean(overlap,app.TransientBRep.Copy(lower),BooleanTypeEnum.kBooleanTypeIntersect);
                Check(overlap.Faces.Count==0||overlap.Volume[0.001]<1e-8,"Opposite inserts interfere");
            }
            CheckGap(top.PreviewBody!,bottom.PreviewBody!);
            FeatureWriter.Commit(s);CheckGap(top.Body,bottom.Body);
            app.TransactionManager.UndoTransaction();
        },"plain");
        Test("Relief isolation: a narrow local web preserves usable T-joint spans on both sides",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            Fixtures.Cut(app,doc,4,3.22,6,5);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);s.Refresh();
            var tabs=s.Plan.JointPreviews.Where(x=>x.Join).Select(x=>x.Points.Select(p=>x.Plate.Frame.World(p).X).ToArray()).ToArray();
            Check(tabs.Any(xs=>xs.Max()<40)&&tabs.Any(xs=>xs.Min()>60),"Localized thin material discarded sound spans");
            Check(tabs.All(xs=>xs.Max()<40||xs.Min()>60),"A tab crossed a locally thin web");
        },"plain");
        Test("Multiple receiving boards and viewport shortcuts commit separate batches",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            foreach(double x in new[]{0.0,200.0,400.0}) {
                TrihedralTests.Box(app,doc,x,0,0,x+100,65,3);
                TrihedralTests.Box(app,doc,x,29,3,x+100,32,55);
            }
            doc.Update();
            var parts=Targets.Read(app,(Document)doc);
            var bodyNames=parts.Select(p=>p.BodyName).ToArray();
            var first=CommandSessions.Open(app,(Document)doc,true,JointKind.Tabs);
            first.Options.WithDogBones=false;
            first.Options.Clearance=0.18;
            foreach(var p in parts.Take(4))first.SetSelected(p,true);
            first.Options.JointAnchorKeys.UnionWith(new[]{parts[0],parts[2]}.Select(DogBone.AddIn.Session.PlateKey));
            using var form=new CommandForm(first);
            form.Show();System.Windows.Forms.Application.DoEvents();
            var previewButton=(Button)form.Controls.Find("PreviewButton",true).Single();
            var plus=(Button)form.Controls.Find("ApplyNext",true).Single();
            var flag=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var handleKey=(Func<Keys,bool,bool>)typeof(CommandForm).GetMethod("HandleShortcut",flag)!.CreateDelegate(typeof(Func<Keys,bool,bool>),form);
            using var inputWindow=new Form();
            using var viewport=new Panel();
            inputWindow.Controls.Add(viewport);
            inputWindow.Show();
            var attach=typeof(CommandForm).Assembly.GetType("DogBone.AddIn.ViewportShortcuts")!.GetMethod("Attach")!;
            using var shortcuts=(IDisposable?)attach.Invoke(null,[viewport.Handle,handleKey]);
            Check(shortcuts!=null,"Could not attach viewport keyboard routing");
            void ViewportKey(Keys key,bool repeat=false) {
                Check(PostShortcutMessage(viewport.Handle,0x0100,new IntPtr((int)key),new IntPtr(repeat?0x40000001:1)),"Keyboard test message could not be queued");
                System.Windows.Forms.Application.DoEvents();
            }
            ViewportKey(Keys.Tab);
            var picker=(Preview)typeof(CommandForm).GetField("preview",flag)!.GetValue(form)!;
            Check(picker.PickingMode==BoardPickingMode.JointInserts,"Tab did not advance from receiving boards to inserts");
            ViewportKey(Keys.Enter);
            Check(plus.Enabled&&first.Plan.JointPreviews.Select(op=>op.ConnectionId).Distinct().Count()==2
                &&first.Plan.JointPreviews.Select(op=>op.Plate.BodyName).Distinct().Count()==4,"The two receiving-board pairs were not planned");
            ViewportKey(Keys.Enter,repeat:true);
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==0,"Holding Enter submitted the preview");
            ViewportKey(Keys.Enter);
            var second=(Session)typeof(CommandForm).GetField("session",flag)!.GetValue(form)!;
            picker=(Preview)typeof(CommandForm).GetField("preview",flag)!.GetValue(form)!;
            Check(form.Visible&&second.Batch!=first.Batch&&second.Plates.Count==0&&second.Options.JointAnchorKeys.Count==0
                &&second.Options.Clearance==0.18&&picker.PickingMode==BoardPickingMode.JointAnchor&&!plus.Enabled,"The next batch did not reset selection and retain the command parameters");
            var firstNode=doc.ComponentDefinition.Features.ClientFeatures[1];
            var firstRecipe=History.Read(firstNode);
            Check(firstRecipe.Options.JointAnchorKeys.SetEquals(first.Options.JointAnchorKeys)&&firstRecipe.Batch==first.Batch,
                "Saved history lost the receiving-board roles");
            var current=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().ToDictionary(b=>b.Name);
            foreach(var name in bodyNames.Skip(4))
                foreach(var plate in Targets.FromEntity(app,(Document)doc,current[name]))second.SetSelected(plate,true);
            second.Options.JointAnchorKeys.Add(DogBone.AddIn.Session.PlateKey(second.Plates[0]));
            // Enter via the same action as selecting a body, so the form enables preview.
            ((Button)form.Controls.Find("JointAnchorSelect",true).Single()).PerformClick();
            typeof(CommandForm).GetMethod("UpdateStatus",flag)!.Invoke(form,null);
            previewButton.PerformClick();
            Check(plus.Enabled&&second.Plan.JointPreviews.Select(op=>op.ConnectionId).Distinct().Count()==1,"The next batch did not preview its new pair");
            var apply=(Button)plus.Parent!.Controls.Cast<Control>().Single(control=>control.Text=="确定");
            apply.PerformClick();
            Check(form.IsDisposed&&doc.ComponentDefinition.Features.ClientFeatures.Count==2,"Confirm did not finish the second batch");
            app.TransactionManager.UndoTransaction();
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Undo removed more than one batch");
            app.TransactionManager.UndoTransaction();
            Check(doc.ComponentDefinition.Features.ClientFeatures.Count==0,"First batch did not undo independently");
        },"plain");
        Test("Residual edge interference: trim the overlapping strip outside the planned tabs",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            Fixtures.Cut(app,doc,4,3.22,6,5);
            TrihedralTests.Box(app,doc,0,29,1.5,100,32,55);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            s.Options.WithDogBones=false;
            s.Refresh();
            var receiver=s.Plates[0];var insert=s.Plates[1];
            Check(s.Plan.JointPreviews.Any(r=>r.Join),"No supported tabs remained");
            void CheckInterference(SurfaceBody a,SurfaceBody b) {
                var overlap=app.TransientBRep.Copy(a);
                app.TransientBRep.DoBoolean(overlap,app.TransientBRep.Copy(b),BooleanTypeEnum.kBooleanTypeIntersect);
                Check(overlap.Faces.Count==0||overlap.Volume[0.001]*1000<0.001,"Board edges still overlap");
            }
            CheckInterference(receiver.PreviewBody!,insert.PreviewBody!);
            FeatureWriter.Commit(s);
            CheckInterference(receiver.Body,insert.Body);
            app.TransactionManager.UndoTransaction();
        },"plain");
        foreach(bool twoLayers in new[]{false,true})
        Test("Residual edge interference: trim "+(twoLayers?"two layers":"one layer")+" of the same obstructed edge",doc=> {
            var def=doc.ComponentDefinition;
            def.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            Fixtures.Cut(app,doc,4,3.22,6,5);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            TrihedralTests.Box(app,doc,47,29,1,53,29.7,4,def.SurfaceBodies[2]);
            if(twoLayers)TrihedralTests.Box(app,doc,47,31.3,1,53,32,4,def.SurfaceBodies[2]);
            doc.Update();
            var session=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            session.Options.WithDogBones=false;
            session.Refresh();
            Check(session.Plan.Notes.Any(note=>note.Contains("已修齐榫头之外仍重叠的插板边缘")),
                "The interference was left in the obstructed span");
            Check(session.Plan.InterferenceFailures.Count==0,"The obstructed span remains in the preview");
            var tabs=session.Plan.JointPreviews.Where(op=>op.Join).ToArray();
            Check(tabs.Length>0&&tabs.All(op=>Coordinates.Inside(op.Plate.PreviewBody!,op.Plate.Frame.World(
                (op.Points[0]+op.Points[2])*0.5,(op.Plate.Bottom+op.Plate.Top)*0.5))),"The trim removed an enabled tab");
            FeatureWriter.Commit(session);
            var b=app.TransientBRep;
            var overlap=b.Copy(session.Plates[0].Body);
            b.DoBoolean(overlap,b.Copy(session.Plates[1].Body),BooleanTypeEnum.kBooleanTypeIntersect);
            Check(overlap.Faces.Count==0||overlap.Volume[0.001]*1000<0.001,"Interference survived commit");
            app.TransactionManager.UndoTransaction();
        },"plain");
        Test("Residual edge interference: preview uses enabled reliefs and recomputes after exclusion",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,60,20,3);
            TrihedralTests.Box(app,doc,20,19.5,-5,21,25,15);
            var plates=Targets.Read(app,(Document)doc);
            var plate=plates[0];
            var center=plate.Frame.Project(new V3(20.5,19.75,0));
            var corner=new Corner(center-new V2(1,0),new(1,0),new(0,1),5,5);
            const string id="relief-on-interfering-edge";
            var session=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true};
            void Review(double radius)=>session.ReviewCandidates(new Plan{Candidates=[new(id,plate,corner,new(center,radius))]});
            Review(0.2);
            Check(session.Plan.InterferenceFailures.Count==1,"Partly clearing an overlap did not keep the preview blocked");
            Review(1);
            Check(session.Plan.InterferenceFailures.Count==0,"The planned relief did not clear the overlap in preview");
            session.State.Excluded.Add(id);
            Review(1);
            Check(session.Plan.InterferenceFailures.Count==1,"The excluded relief still cleared the overlap in preview");
        },"plain");
        Test("Narrow root gap preserves tabs on both sides of a missed sample",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            Fixtures.Cut(app,doc,0.994,2.9,1.006,3.2);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            doc.Update();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);
            s.Options.WithDogBones=false;
            s.Refresh();
            var tabs=s.Plan.JointPreviews.Where(op=>op.Join)
                .Select(op=>op.Points.Select(point=>op.Plate.Frame.World(point).X).ToArray()).ToArray();
            Check(s.Plan.Notes.Any(note=>note.Contains("重新排布")),"The fixture did not exercise root revalidation");
            Check(tabs.Any(xs=>xs.Max()<9.94)&&tabs.Any(xs=>xs.Min()>10.06),"The small root gap erased valid joints on one side");
            Check(tabs.All(xs=>xs.Max()<9.94||xs.Min()>10.06),"A tab crossed the root gap");
            FeatureWriter.Commit(s);
            Check(!Coordinates.Inside(s.Plates[0].Body,new V3(10,30.5,1.5)),"The existing root opening was filled");
            app.TransactionManager.UndoTransaction();
        },"plain");
        Test("Relief isolation: disconnected blocker contacts leave the intervening seam usable",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            TrihedralTests.Box(app,doc,0,0,0,100,65,3);
            TrihedralTests.Box(app,doc,0,29,3,100,32,55);
            TrihedralTests.Box(app,doc,20,27,-2,80,28,5);
            var bodies=doc.ComponentDefinition.SurfaceBodies;
            TrihedralTests.Box(app,doc,20,27.9,-2,23,30.5,5,bodies[3]);
            TrihedralTests.Box(app,doc,77,27.9,-2,80,30.5,5,bodies[3]);
            doc.Update();
            var plates=bodies.Cast<SurfaceBody>().Take(2).SelectMany(body=>Targets.FromEntity(app,(Document)doc,body)).ToList();
            var s=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=3,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true,
                    JointAnchorKey=DogBone.AddIn.Session.PlateKey(plates[0])}};
            s.Refresh();
            var tabs=s.Plan.JointPreviews.Where(op=>op.Join).Select(op=>op.Points.Select(p=>op.Plate.Frame.World(p).X).ToArray()).ToArray();
            Check(tabs.Any(xs=>xs.Min()>23&&xs.Max()<77),"Two separate blocker contacts erased the free middle span");
            Check(tabs.All(xs=>(xs.Max()<20||xs.Min()>23)&&(xs.Max()<77||xs.Min()>80)),"A tab crossed a blocker contact");
        },"plain");
        Test("Overhanging three-board corner and sequential batches preserve overhang bridge and separate corner slots",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].Delete();
            // Blue top plate overhangs the right vertical plate by 2.5 mm (X=48..50.5) and is flush with the front plate (Y=0).
            TrihedralTests.Box(app,doc,0,0,100,50.5,80,102);
            TrihedralTests.Box(app,doc,46,2,20,48,80,100);
            TrihedralTests.Box(app,doc,0,0,20,48,2,100);
            doc.Update();
            // Batch 1: top plate + right vertical plate with Margin=0.
            var plates1=Targets.Read(app,(Document)doc).Where(p=>p.BodyName is "实体2" or "实体3").ToList();
            var batch1=new Session{App=app,Root=(Document)doc,Plates=plates1,Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=2,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true,JointAnchorKey=DogBone.AddIn.Session.PlateKey(plates1[0])}};
            batch1.Refresh();
            Check(batch1.Plan.Candidates.All(c=>c.Invalid==null),"Batch 1 produced invalid reliefs");
            // Front bridge on the overhanging top plate must remain intact (not sliced open at Y=0).
            Check(Coordinates.Inside(plates1[0].PreviewBody!,new V3(47,2.2,101)),"Narrow overhang was sliced open at the front corner");
            FeatureWriter.Commit(batch1);
            // Batch 2: top plate + front vertical plate with Margin=0; must respect unselected right plate and keep corner bridge.
            var plates2=Targets.Read(app,(Document)doc).Where(p=>p.BodyName is "实体2" or "实体4").ToList();
            var batch2=new Session{App=app,Root=(Document)doc,Plates=plates2,Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=2,Margin=0,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true,JointAnchorKey=DogBone.AddIn.Session.PlateKey(plates2[0])}};
            batch2.Refresh();
            Check(batch2.Plan.Candidates.All(c=>c.Invalid==null),"Batch 2 produced invalid reliefs");
            FeatureWriter.Commit(batch2);
            var bodies=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().ToArray();
            Check(bodies.Length==3,"Sequential corner batches split or merged a board");
            for(int i=0;i<bodies.Length;i++)for(int j=i+1;j<bodies.Length;j++) {
                var inter=app.TransientBRep.Copy(bodies[i]);
                app.TransientBRep.DoBoolean(inter,app.TransientBRep.Copy(bodies[j]),BooleanTypeEnum.kBooleanTypeIntersect);
                Check(inter.Faces.Count==0||inter.Volume[0.001]<1e-8,$"Sequential corner boards interfere: {bodies[i].Name} / {bodies[j].Name}");
            }
            app.TransactionManager.UndoTransaction();
            app.TransactionManager.UndoTransaction();
        },"plain");
        Test("Rectangular corner robustness: individual and whole connection exclusion",doc=> {
            TrihedralTests.UserCorner(app,doc);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Count=3,Margin=6,Diameter=2,Style=ReliefStyle.SideSemicircle,AutoSide=true}};
            var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();s.Refresh();
            var pairs=s.Plan.JointPreviews.GroupBy(r=>r.ConnectionId).Select(g=>g.Select(r=>r.JointId).Distinct().ToArray()).ToArray();
            foreach(var ids in pairs) {
                s.Options.ExcludedJoints.Clear();s.ToggleJoint(ids[0],true);TrihedralTests.AssertMating(app,s);
                Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Individual exclusion left unsafe corner");
                foreach(var id in ids)s.ToggleJoint(id,true);
                TrihedralTests.AssertMating(app,s);Check(s.Plan.Candidates.All(c=>c.Invalid==null),"Connection exclusion left unsafe corner: "+string.Join("; ",s.Plan.Candidates.Where(c=>c.Invalid!=null).Select(c=>$"{c.Plate.BodyName} ({c.World.X:F2},{c.World.Y:F2},{c.World.Z:F2}): {c.Invalid}")));
            }
            s.Options.ExcludedJoints.UnionWith(pairs.SelectMany(x=>x));s.Refresh();
            Check(s.Plan.Rectangles.Count==0&&s.Plan.Candidates.Count==0,"All exclusions left generated corner material");
            Check(before.SequenceEqual(s.Plates.Select(p=>History.Fingerprint(p.Body))),"Exclusion preview changed input");
        },"plain");
        Test("Tabs: gap notch does not reject intact joint roots",doc=> {
            Fixtures.SecondBoard(app,doc);Fixtures.Cut(app,doc,3,5.8,3.4,6);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Margin=6,Count=3,WithDogBones=false}};
            s.Refresh();FeatureWriter.Commit(s);
            Check(doc.ComponentDefinition.SurfaceBodies.Count==2&&!Coordinates.Inside(doc.ComponentDefinition.SurfaceBodies[1],new(32,59,3)),"Existing gap notch was filled or bodies changed");
        },"plain");
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
            Test(kind+": the joint never bridges an opening in the required root",doc=> {
                Fixtures.SecondBoard(app,doc);Fixtures.Cut(app,doc,1,5.8,1.4,6);
                var before=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).ToArray();
                var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Kind=kind,Margin=6,Count=3,WithDogBones=false}};
                try {
                    s.Refresh();
                    foreach(var joint in s.Plan.JointPreviews.Where(op=>op.Join)) {
                        var x=joint.Points.Select(q=>joint.Plate.Frame.World(q).X).ToArray();
                        Check(Math.Min(14,x.Max())-Math.Max(10,x.Min())<=0.001,"A joint crossed the missing root");
                    }
                }catch(ArgumentException e) {
                    Check(e.Message.Contains("根部不连续")||e.Message.Contains("实体接触段"),"The preview failed for an unrelated reason");
                }
                Check(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Select(History.Fingerprint).SequenceEqual(before),"Rejected preview changed geometry");
            },"plain");
        Test("T connection creates rectangular tabs and refuses corner fingers",doc=> {
            Fixtures.SecondBoard(app,doc,3,0.6);var plates=Targets.Read(app,(Document)doc);
            var fingers=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,Options=new Options{Kind=JointKind.Fingers,Margin=6,Count=4,WithDogBones=false}};
            bool refused=false;try{fingers.Refresh();}catch(ArgumentException e){refused=e.Message.Contains("T 形连接");}Check(refused,"T connection was not rejected for fingers");
            var tabs=new Session{App=app,Root=(Document)doc,Plates=plates,Joints=true,Options=new Options{Kind=JointKind.Tabs,Margin=6,Count=3,WithDogBones=false}};
            tabs.Refresh();Check(tabs.Plan.Rectangles.Any(r=>r.Join)&&tabs.Plan.Rectangles.Any(r=>!r.Join),"T connection missed");FeatureWriter.Commit(tabs);
            Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"T joint changed body count");
        },"plain");
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
            Test(kind+": intersecting board ends commit paired features",doc=> {
                Fixtures.SecondBoard(app,doc,5.7,0.3);var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Kind=kind,Margin=6,Count=4,WithDogBones=false}};
                s.Refresh();Check(s.Plan.Rectangles.Any(r=>r.Join)&&s.Plan.Rectangles.Any(r=>!r.Join),"Intersecting connection missed");FeatureWriter.Commit(s);
                Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Intersecting joint changed body count");
            },"plain");
        foreach(bool swap in new[]{false,true})
            Test("Fingers: fully overlapping corner, swapped="+swap,doc=> {
                Fixtures.SecondBoard(app,doc,5.4,0);
                var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Kind=JointKind.Fingers,Margin=0,Count=3,Swap=swap,WithDogBones=true}};
                s.Refresh();FeatureWriter.Commit(s);
                Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Joint changed body count");
                Check(doc.ComponentDefinition.Features.ExtrudeFeatures.Cast<ExtrudeFeature>().All(e=>e.HealthStatus==HealthStatusEnum.kUpToDateHealth),"Unhealthy native extrusion");
            },"plain");
        foreach(string treatment in new[]{"one fillet","four fillets","four chamfers"})
            Test("Through hole corner recognition: "+treatment,doc=> {
                var edges=app.TransientObjects.CreateEdgeCollection();
                foreach(Edge edge in doc.ComponentDefinition.SurfaceBodies[1].Edges) {
                    if(edge.StartVertex==null||edge.StopVertex==null)continue;
                    var p=edge.StartVertex.Point;var q=edge.StopVertex.Point;
                    if(treatment=="one fillet"&&(Math.Abs(p.X-3)>1e-7||Math.Abs(p.Y-2)>1e-7))continue;
                    if(Math.Abs(p.X-q.X)<1e-7&&Math.Abs(p.Y-q.Y)<1e-7&&Math.Abs(p.Z-q.Z)>0.5&&p.X>2.9&&p.X<6.1&&p.Y>1.9&&p.Y<4.1)edges.Add(edge);
                }
                Check(edges.Count==(treatment=="one fillet"?1:4),"Fixture internal edges missing");
                if(treatment!="four chamfers")doc.ComponentDefinition.Features.FilletFeatures.AddSimple(edges,0.05);
                else doc.ComponentDefinition.Features.ChamferFeatures.AddUsingDistance(edges,0.05);
                doc.Update();
                double FilletArea()=>doc.ComponentDefinition.SurfaceBodies[1].Faces.Cast<Face>()
                    .Where(f=>f.Geometry is Cylinder cylinder&&Math.Abs(cylinder.Radius-0.05)<1e-7).Sum(f=>f.Evaluator.Area);
                double before=FilletArea();
                if(treatment!="four chamfers")Check(before>0,"Expected a measurable pre-existing cylindrical fillet");
                var s=Session(doc);
                int expected=treatment switch {"one fillet"=>3,"four fillets"=>0,_=>4};
                foreach(var style in new[]{ReliefStyle.Bisector,ReliefStyle.SideSemicircle}) {
                    s.Options.Style=style;s.Options.AutoSide=true;s.Refresh();
                    Check(s.Plan.Candidates.Count==expected&&s.Plan.Candidates.All(c=>c.Relief!=null),"Wrong number of genuine corner reliefs");
                    if(treatment=="one fillet")Check(s.Plan.Candidates.All(c=>(c.Corner.Point-new V2(30,20)).Length>0.1),"Offered a relief at the rounded corner");
                }
                if(expected>0) {
                    FeatureWriter.Commit(s);
                    Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1&&Math.Abs(before-FilletArea())<1e-7,"Commit changed an existing fillet");
                }
            });
        Test("History survives save and reopen, edit and owned feature deletion",doc=> {
            var before=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);var s=Session(doc);s.Refresh();FeatureWriter.Commit(s);
            var path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"DogBoneReopen-"+Guid.NewGuid()+".ipt");
            PartDocument? reopened=null;
            try {
                doc.SaveAs(path,false);doc.Close(true);
                reopened=(PartDocument)app.Documents.Open(path,true);
                var edit=History.Edit(app,(Document)reopened,reopened.ComponentDefinition.Features.ClientFeatures[1]);edit.Options.Diameter=4;edit.Refresh();FeatureWriter.Commit(edit);
                reopened.ComponentDefinition.Features.ClientFeatures[1].Delete(false,false,false);reopened.Update();
                Check(History.Fingerprint(reopened.ComponentDefinition.SurfaceBodies[1])==before,"Deleting owned node did not restore input");
            }finally{reopened?.Close(true);if(File.Exists(path))File.Delete(path);}
        });
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
            Test(kind+": joints with dogbones commit healthy native features",doc=> {
                Fixtures.SecondBoard(app,doc);var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Kind=kind,Margin=6,Count=4,WithDogBones=true}};
                s.Refresh();Check(s.Plan.Candidates.Any(c=>c.Relief!=null),"No joint dogbones recognized");
                Check(s.Plan.Candidates.All(c=>c.Relief!=null),"Invalid joint dogbones");FeatureWriter.Commit(s);
                Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Joint dogbones changed body count");
            },"plain");
        Test("Joint dogbones ignore independent through holes",doc=> {
            Fixtures.SecondBoard(app,doc);
            var baseline=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Margin=6,Count=4,WithDogBones=true}};
            baseline.Refresh();
            var jointCandidateCount=baseline.Plan.Candidates.Count;
            Check(jointCandidateCount>0,"Baseline joint produced no dogbone candidates");

            // Add a through hole away from the board-to-board connection. It is a
            // valid standalone dogbone location, but must not be auto-added to a
            // combined joint operation.
            Fixtures.Cut(app,doc,3,2,4,4);
            var combined=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,
                Options=new Options{Kind=JointKind.Tabs,Margin=6,Count=4,WithDogBones=true}};
            combined.Refresh();
            Check(combined.Plan.Candidates.Count==jointCandidateCount,
                $"Independent through hole leaked into joint dogbones: expected {jointCandidateCount}, got {combined.Plan.Candidates.Count}");
            Check(combined.Plan.Candidates.All(c=>c.Relief!=null),"Joint dogbone candidates became invalid after an independent hole");
        },"plain");
        Test("Thin T joint command defaults preserve locating faces after individual exclusion",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].SetDistanceExtent(0.2,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);doc.Update();
            Fixtures.SecondBoard(app,doc,3,0.2,0.3);doc.SelectSet.Clear();
            var s=OpenForGeometry((Document)doc,true,JointKind.Tabs);s.Refresh();
            Check(s.Options.Margin==0&&s.Plan.Candidates.All(c=>c.Relief!=null&&Math.Abs(c.Relief.Radius-1.05)<1e-6),"New command must use zero requested margin and a 2 mm cutter");
            Check(s.Plan.Candidates.Count==18&&s.Plan.Candidates.All(c=>c.Relief!=null),"New joint command defaults reject ordinary 3 mm / 2 mm T boards");
            var id=s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().First();s.ToggleJoint(id);
            Check(s.Plan.Candidates.Count==12&&s.Plan.Candidates.All(c=>c.Relief!=null),"Excluding a thin-board joint leaves invalid reliefs");
            FeatureWriter.Commit(s);var edit=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);edit.Refresh();
            Check(edit.Options.ExcludedJoints.SetEquals([id])&&edit.Plan.Candidates.All(c=>c.Relief!=null),"Saved safe direction or exclusion lost");
            Check(edit.Options.Margin==0&&edit.Options.Diameter==2,"History did not retain new command parameters");
            edit.Options.Margin=6;edit.Options.Diameter=3;edit.Refresh();FeatureWriter.Commit(edit);
            var custom=History.Edit(app,(Document)doc,doc.ComponentDefinition.Features.ClientFeatures[1]);
            Check(custom.Options.Margin==6&&custom.Options.Diameter==3,"Editing an existing node replaced its custom parameters with command defaults");
            app.TransactionManager.UndoTransaction();
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.Features.ClientFeatures.Count==0,"Thin joint undo failed");
        },"plain");
        Test("Thin T joint bisector preview offers safe semicircles without restoring exclusions",doc=> {
            doc.ComponentDefinition.Features.ExtrudeFeatures[1].SetDistanceExtent(0.2,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);doc.Update();
            Fixtures.SecondBoard(app,doc,3,0.2,0.3);var s=Session(doc);s.Joints=true;s.Refresh();
            var id=s.Plan.JointPreviews.Select(r=>r.JointId).Distinct().First();s.ToggleJoint(id);
            Check(s.Plan.Candidates.Any(c=>c.Invalid?.Contains("定位面")==true),"Explicit unsafe bisectors must be rejected");
            var relief=s.Plan.Candidates[0];s.ToggleRelief(relief,true);var before=s.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            // Exercise the actual panel action without activating a test window (UIA focus may recurse across COM).
            using var form=new CommandForm(s,false);
            var refresh=typeof(CommandForm).GetMethod("RefreshPlan",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
            Check((bool)refresh.Invoke(form,null)!,"Could not preview unsafe baselines");
            var link=form.Controls.Find("SafeSemicircles",true).OfType<LinkLabel>().SingleOrDefault();
            Check(link!=null,"Invalid bisector preview has no direct safe-style action");
            typeof(LinkLabel).GetMethod("OnLinkClicked",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.Invoke(link,[new LinkLabelLinkClickedEventArgs(link!.Links[0])]);
            Check(s.Plan.Candidates.Count==0,"Safe action calculated instead of invalidating the preview");
            Check((bool)refresh.Invoke(form,null)!,"Could not preview the changed style");
            Check(s.Options.Style==ReliefStyle.SideSemicircle&&s.Options.AutoSide,"Safe action did not select automatic semicircles");
            Check(s.Options.ExcludedJoints.SetEquals([id])&&!s.State.Enabled(relief.Id),"Safe action restored excluded geometry");
            Check(s.Plan.Candidates.Where(c=>s.State.Enabled(c.Id)).All(c=>c.Relief!=null),"Safe action left invalid reliefs");
            Check(s.Plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before),"Safe preview action modified native geometry");form.Close();
            FeatureWriter.Commit(s);app.TransactionManager.UndoTransaction();
        },"plain");
        foreach(double baseY in new[]{6.0,3.0})
        Test("Three millimetre boards retain locating faces with automatic semicircles, "+(baseY==6?"corner":"T joint"),doc=> {
            var extrusion=doc.ComponentDefinition.Features.ExtrudeFeatures[1];extrusion.SetDistanceExtent(0.3,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);doc.Update();
            Fixtures.SecondBoard(app,doc,baseY,0.3,0.3);
            var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true};s.Refresh();
            Check(s.Plan.Candidates.Count>0,"No thin board corners recognized");
            if(baseY==3)Check(s.Plan.Candidates.Any(c=>c.Invalid?.Contains("定位面")==true),"Thin T mortise bisectors must not erase end stops");
            s.Options.Style=ReliefStyle.SideSemicircle;s.Options.AutoSide=true;s.Refresh();
            Check(s.Plan.Candidates.All(c=>c.Relief!=null),string.Join("; ",s.Plan.Candidates.Where(c=>c.Relief==null).Select(c=>$"{c.Corner.SpanA:F3}/{c.Corner.SpanB:F3}: {c.Invalid}")));
            FeatureWriter.Commit(s);Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Thin joints changed body count");
            Check(doc.ComponentDefinition.Features.ExtrudeFeatures.Cast<ExtrudeFeature>().All(e=>e.HealthStatus==HealthStatusEnum.kUpToDateHealth),"Unhealthy thin joint extrusion");
            app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.Features.ClientFeatures.Count==0,"Thin joint undo failed");
        },"plain");
        Test("Locating faces: narrow bisector mortise refuses loss of both end stops",doc=> {
            Fixtures.Cut(app,doc,3,2,6,2.32);var s=Session(doc);var before=History.Fingerprint(s.Plates[0].Body);s.Refresh();
            Check(s.Plan.Candidates.Count==4,"Expected four corners");
            Check(s.Plan.Candidates.Any(c=>c.Invalid?.Contains("定位面")==true),"Reliefs erase the 3.2 mm mortise end stops without warning");
            bool refused=false;try{FeatureWriter.Commit(s);}catch(ArgumentException){refused=true;}
            Check(refused&&History.Fingerprint(s.Plates[0].Body)==before,"Unsafe cut was committed");
        },"plain");
        Test("Locating faces: automatic semicircles preserve narrow mortise end stops",doc=> {
            Fixtures.Cut(app,doc,3,2,6,2.32);var s=OpenForGeometry((Document)doc,false,JointKind.Tabs);
            s.Options.Diameter=3;
            s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();
            Check(s.Plan.Candidates.Count==4&&s.Plan.Candidates.All(c=>c.Relief!=null),"Expected four safe semicircles");
            foreach(var c in s.Plan.Candidates) {
                var along=c.Corner.SpanA>c.Corner.SpanB?c.Corner.A:c.Corner.B;
                Check((c.Relief!.Center-c.Corner.Point).Unit.Dot(along)>0.9999,"Automatic semicircle consumes a short locating face");
            }
            var before=History.Fingerprint(s.Plates[0].Body);FeatureWriter.Commit(s);
            var body=doc.ComponentDefinition.SurfaceBodies[1];
            Check(Coordinates.Inside(body,new(29.99,21.6,3))&&Coordinates.Inside(body,new(60.01,21.6,3)),"Native cut removed a mortise end stop");
            app.TransactionManager.UndoTransaction();Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before,"Safe cut undo failed");
        },"plain");
        Test("Locating faces: manual unsafe direction is rejected and exclusion recomputes",doc=> {
            Fixtures.Cut(app,doc,3,2,6,2.32);var s=OpenForGeometry((Document)doc,false,JointKind.Tabs);
            s.Options.Diameter=3;
            s.Options.Style=ReliefStyle.SideSemicircle;s.Refresh();var c=s.Plan.Candidates[0];
            s.Options.SideOverrides[c.Id]=c.Corner.SpanB<c.Corner.SpanA;s.Refresh();
            Check(s.Plan.Candidates.Single(x=>x.Id==c.Id).Invalid?.Contains("定位面")==true,"Manual direction silently removes almost all of a locating face");
            s.Add(s.Plan.Candidates.Single(x=>x.Id==c.Id),true);
            Check(s.Plan.Candidates.Where(x=>s.State.Enabled(x.Id)).All(x=>x.Relief!=null),"Excluding unsafe relief did not clear wall conflict");
        },"plain");
        Test("Locating faces: smaller bisector cutter preserves narrow mortise and cuts full union",doc=> {
            Fixtures.Cut(app,doc,3,2,6,2.32);var s=Session(doc);s.Options.Diameter=1;s.Refresh();
            Check(s.Plan.Candidates.Count==4&&s.Plan.Candidates.All(c=>c.Relief!=null),"Narrow mortise rejected: "+string.Join("; ",s.Plan.Candidates.Select(c=>c.Invalid)));
            var expected=app.TransientBRep.Copy(s.Plates[0].Body);var p=s.Plates[0];
            foreach(var c in s.Plan.Candidates) {
                var r=c.Relief!;double radius=FeatureWriter.ReliefProfileRadiusCm(r);
                var tool=app.TransientBRep.CreateSolidCylinderCone(Coordinates.Point(app,p.Frame.World(r.Center,p.Bottom)),Coordinates.Point(app,p.Frame.World(r.Center,p.Top)),radius,radius,radius);
                app.TransientBRep.DoBoolean(expected,tool,BooleanTypeEnum.kBooleanTypeDifference);
            }
            FeatureWriter.Commit(s);Check(Math.Abs(p.Document.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-expected.Volume[0.001])<1e-6,"Overlapping reliefs left material in the common cut area");
        },"plain");
        Test("Reliefs in different openings still reject removal of a separating wall",doc=> {
            Fixtures.Cut(app,doc,2,2,4,4);Fixtures.Cut(app,doc,4.12,2,6.12,4);var s=Session(doc);s.Refresh();
            Check(s.Plan.Candidates.Any(c=>c.Invalid?.Contains("相邻避空")==true),"Separate opening wall protection bypassed");
        },"plain");
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
            Test(kind+": touching boards receive paired operations with two preserved bodies",doc=> {
                Fixtures.SecondBoard(app,doc);var s=new Session{App=app,Root=(Document)doc,Plates=Targets.Read(app,(Document)doc),Joints=true,Options=new Options{Kind=kind,Margin=0,Count=4,WithDogBones=false}};
                s.Refresh();Check(s.Plan.Rectangles.Any(r=>r.Join)&&s.Plan.Rectangles.Any(r=>!r.Join),"Missing paired operations");
                FeatureWriter.Commit(s);Check(doc.ComponentDefinition.SurfaceBodies.Count==2,"Joint merged or split bodies");
                Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1,"Joint history missing");
                app.TransactionManager.UndoTransaction();Check(doc.ComponentDefinition.SurfaceBodies.Count==2&&doc.ComponentDefinition.Features.ClientFeatures.Count==0,"Joint undo failed");
            },"plain");
        AssemblyTest("Assembly board selection accepts occurrence and face proxy and highlights chosen instances",(root,a,b)=> {
            var s=new Session{App=app,Root=(Document)root,Plates=Targets.Read(app,(Document)root)};
            var first=root.ComponentDefinition.Occurrences[1];first.CreateGeometryProxy(a.ComponentDefinition.SurfaceBodies[1].Faces[1],out var face);
            s.ToggleTargets(face);s.Refresh();Check(s.Plates.Count==1&&s.Plates[0].Document.InternalName==b.InternalName,"Proxy click did not remove its board");
            s.ToggleTargets(first);s.Refresh();Check(s.Plates.Count==2,"Occurrence did not restore board");
            using var preview=new Preview(s);preview.PickingMode=BoardPickingMode.Boards;preview.Draw();preview.PickingMode=BoardPickingMode.None;
            Check(a.ComponentDefinition.Features.ClientFeatures.Count==0&&b.ComponentDefinition.Features.ClientFeatures.Count==0,"Selection wrote source history");
        },true);
        foreach(var kind in new[]{JointKind.Tabs,JointKind.Fingers})
            AssemblyTest("Assembly "+kind+": rotated placements, paired history and global undo/redo",(root,a,b)=> {
                var before=new[]{a.ComponentDefinition.SurfaceBodies[1].Volume[0.001],b.ComponentDefinition.SurfaceBodies[1].Volume[0.001]};
                var s=new Session{App=app,Root=(Document)root,Plates=Targets.Read(app,(Document)root),Joints=true,Options=new Options{Kind=kind,Margin=0,Count=4,WithDogBones=false}};
                s.Refresh();FeatureWriter.Commit(s);
                foreach(var doc in new[]{a,b})Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1&&doc.ComponentDefinition.SurfaceBodies.Count==1,"Missing peer history or body count changed");
                var after=new[]{a.ComponentDefinition.SurfaceBodies[1].Volume[0.001],b.ComponentDefinition.SurfaceBodies[1].Volume[0.001]};
                Check(after.Zip(before).Any(v=>Math.Abs(v.First-v.Second)>1e-5),"Joint made no geometry change");
                app.TransactionManager.UndoTransaction();
                for(int i=0;i<2;i++){var doc=new[]{a,b}[i];Check(doc.ComponentDefinition.Features.ClientFeatures.Count==0&&Math.Abs(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-before[i])<1e-6,"Global undo left partial state");}
                app.TransactionManager.RedoTransaction();
                for(int i=0;i<2;i++){var doc=new[]{a,b}[i];Check(doc.ComponentDefinition.Features.ClientFeatures.Count==1&&Math.Abs(doc.ComponentDefinition.SurfaceBodies[1].Volume[0.001]-after[i])<1e-6,"Global redo left partial state");}
                var edit=History.Edit(app,(Document)root,a.ComponentDefinition.Features.ClientFeatures[1]);edit.Options.Count=3;edit.Refresh();FeatureWriter.Commit(edit);
                Check(a.ComponentDefinition.Features.ClientFeatures.Count==1&&b.ComponentDefinition.Features.ClientFeatures.Count==1,"Edit duplicated a peer node");
                app.TransactionManager.UndoTransaction();
                for(int i=0;i<2;i++)Check(Math.Abs(new[]{a,b}[i].ComponentDefinition.SurfaceBodies[1].Volume[0.001]-after[i])<1e-6,"Edit global undo failed");
            },true);
        AssemblyTest("Assembly stale instance clears preview and disables commit without secondary exceptions",(root,a,b)=> {
            var s=new Session{App=app,Root=(Document)root,Plates=Targets.Read(app,(Document)root),Joints=true,Options=new Options{WithDogBones=false}};s.Refresh();
            var before=new[]{History.Fingerprint(a.ComponentDefinition.SurfaceBodies[1]),History.Fingerprint(b.ComponentDefinition.SurfaceBodies[1])};
            using var form=new CommandForm(s,false){TopLevel=false,FormBorderStyle=FormBorderStyle.None};form.Show();System.Windows.Forms.Application.DoEvents();
            const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
            var refresh=typeof(CommandForm).GetMethod("RefreshPlan",flags)!;
            var apply=(Button)typeof(CommandForm).GetField("apply",flags)!.GetValue(form)!;
            var status=(Label)typeof(CommandForm).GetField("status",flags)!.GetValue(form)!;
            var occurrence=root.ComponentDefinition.Occurrences[1];string name=occurrence.Name;
            void Rejected() {
                // Native occurrence edits terminate an existing interaction. Start a fresh
                // interaction with the stale session, as reopening/refreshing its panel can do.
                using var preview=new Preview(s);typeof(CommandForm).GetField("preview",flags)!.SetValue(form,preview);
                preview.PickingMode=BoardPickingMode.Boards;
                try {
                Check(!(bool)refresh.Invoke(form,null)!,"Stale instance accepted");
                Check(!apply.Enabled&&status.Text.Contains("实例已改变"),"Original error missing or commit still enabled: "+status.Text);
                var graphics=(ClientGraphics)typeof(Preview).GetField("graphics",flags)!.GetValue(preview)!;
                var highlights=(HighlightSet)typeof(Preview).GetField("boards",flags)!.GetValue(preview)!;
                Check(graphics.Count==0&&highlights.Count==0,"Failed preview leaves stale graphics or selection highlights");
                // An ensuing hover must not perform a throwing lookup of the invalid occurrence.
                typeof(Preview).GetMethod("Move",flags)!.Invoke(preview,[MouseButtonEnum.kLeftMouseButton,(ShiftStateEnum)0,app.TransientGeometry.CreatePoint(),app.TransientGeometry.CreatePoint2d(-1000,-1000),app.ActiveView]);
                preview.Draw();
                }finally{typeof(CommandForm).GetField("preview",flags)!.SetValue(form,null);}
            }
            occurrence.Name="RenamedForStalePreviewTest";Rejected();occurrence.Name=name;
            Check((bool)refresh.Invoke(form,null)!&&apply.Enabled,"Restored instance cannot refresh");
            occurrence.Suppress();Rejected();occurrence.Unsuppress();
            Check((bool)refresh.Invoke(form,null)!&&apply.Enabled,"Unsuppressed instance cannot refresh");
            occurrence.Delete();Rejected();form.Close();
            Check(new[]{History.Fingerprint(a.ComponentDefinition.SurfaceBodies[1]),History.Fingerprint(b.ComponentDefinition.SurfaceBodies[1])}.SequenceEqual(before),"Stale preview changed source geometry");
            Check(a.ComponentDefinition.Features.ClientFeatures.Count==0&&b.ComponentDefinition.Features.ClientFeatures.Count==0,"Failed preview wrote plugin features");
        });
        AssemblyTest("Assembly failed second document write rolls back the first document",(root,a,b)=> {
            var before=new[]{History.Fingerprint(a.ComponentDefinition.SurfaceBodies[1]),History.Fingerprint(b.ComponentDefinition.SurfaceBodies[1])};
            var features=new[]{a.ComponentDefinition.Features.Count,b.ComponentDefinition.Features.Count};
            var s=new Session{App=app,Root=(Document)root,Plates=Targets.Read(app,(Document)root),Joints=true,Options=new Options{Margin=0,Count=3,WithDogBones=false}};
            s.Refresh();var last=s.Plates.Single(p=>p.Document.InternalName==b.InternalName);
            s.Plan.Rectangles.Add(new(last,false,[new(1000,1000),new(1010,1000),new(1010,1010),new(1000,1010)]));
            bool rejected=false;try{FeatureWriter.Commit(s);}catch{rejected=true;}
            Check(rejected,"Forced invalid native cut unexpectedly succeeded");
            for(int i=0;i<2;i++){var doc=new[]{a,b}[i];Check(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before[i]&&doc.ComponentDefinition.Features.Count==features[i],"Failed batch left partial geometry/history");}
        });
        completed=true;Report();events.OnActivateDocument-=Activated;
        return failed==0?0:1;
    }
}
internal static class UiTests {
    public static int Run(IApp app) {
        System.Windows.Forms.Application.SetHighDpiMode(HighDpiMode.SystemAware);
        foreach(var symbol in Enum.GetValues<CommandSymbol>()) {
            PartDocument? doc=null;
            try {
                doc=Fixtures.Board(app,symbol==CommandSymbol.Relief?"hole":"plain");
                if(symbol!=CommandSymbol.Relief)Fixtures.SecondBoard(app,doc);
                foreach(SurfaceBody body in doc.ComponentDefinition.SurfaceBodies)doc.SelectSet.Select(body);
                var session=CommandSessions.Open(app,(Document)doc,symbol!=CommandSymbol.Relief,symbol==CommandSymbol.Fingers?JointKind.Fingers:JointKind.Tabs);
                if(session.Joints) {
                    foreach(var plate in Targets.Read(app,(Document)doc))session.SetSelected(plate,true);
                    session.Options.JointAnchorKey=Session.PlateKey(session.Plates[0]);
                }
                if(symbol==CommandSymbol.Edit){session.Refresh();FeatureWriter.Commit(session);session=CommandSessions.Edit(app,(Document)doc);}
                using var form=new CommandForm(session,false){TopLevel=false,FormBorderStyle=FormBorderStyle.None};form.Show();
                for(int i=0;i<8;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(100);}
                using var bmp=new System.Drawing.Bitmap(form.Width,form.Height);form.DrawToBitmap(bmp,form.ClientRectangle with {Width=form.Width,Height=form.Height});bmp.Save($"artifacts/dialog-{symbol}.png");
                if(symbol==CommandSymbol.Tabs||symbol==CommandSymbol.Fingers) {
                    form.Controls.Find("ByMaxSegmentLength",true).OfType<CheckBox>().Single().Checked=true;
                    for(int i=0;i<8;i++){System.Windows.Forms.Application.DoEvents();Thread.Sleep(100);}
                    using var adaptive=new System.Drawing.Bitmap(form.Width,form.Height);
                    form.DrawToBitmap(adaptive,new System.Drawing.Rectangle(0,0,form.Width,form.Height));
                    adaptive.Save($"artifacts/dialog-{symbol}-MaxLength.png");
                }
                if(symbol==CommandSymbol.Relief) {
                    IEnumerable<Control> All(Control c)=>c.Controls.Cast<Control>().SelectMany(x=>new[]{x}.Concat(All(x)));
                    All(form).OfType<Button>().Single(b=>b.Tag is ReliefStyle style&&style==ReliefStyle.SideSemicircle).PerformClick();
                    form.Controls.Find("DirectionB",true).OfType<Button>().Single().PerformClick();
                    System.Windows.Forms.Application.DoEvents();
                    using var side=new System.Drawing.Bitmap(form.Width,form.Height);form.DrawToBitmap(side,new System.Drawing.Rectangle(0,0,form.Width,form.Height));side.Save("artifacts/dialog-Relief-Direction.png");
                }
                Console.WriteLine($"UI {symbol}: {form.Width}x{form.Height}, DPI={form.DeviceDpi}");form.Close();
            }finally{doc?.Close(true);}
        }
        return 0;
    }
}
internal static class LoaderTests {
    delegate bool EnumProc(IntPtr window,IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc callback,IntPtr parameter);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent,EnumProc callback,IntPtr parameter);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr window,System.Text.StringBuilder text,int count);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window,out uint process);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,uint message,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int Left,Top,Right,Bottom;}
    static void Capture(IntPtr window,string name,int maxWidth=int.MaxValue,int maxHeight=int.MaxValue) {
        if(!GetWindowRect(window,out var rect))throw new Exception("Cannot read capture bounds");
        using var bmp=new System.Drawing.Bitmap(Math.Min(maxWidth,rect.Right-rect.Left),Math.Min(maxHeight,rect.Bottom-rect.Top));using var g=System.Drawing.Graphics.FromImage(bmp);var dc=g.GetHdc();
        try{if(!PrintWindow(window,dc,0))throw new Exception("Panel capture failed");}finally{g.ReleaseHdc(dc);}bmp.Save("artifacts/"+name+".png");
    }
    static IntPtr Find(IApp app,string title) {
        GetWindowThreadProcessId(new IntPtr(app.MainFrameHWND),out var process);IntPtr found=IntPtr.Zero;
        EnumWindows((window,_)=>{GetWindowThreadProcessId(window,out var id);var text=new System.Text.StringBuilder(256);GetWindowText(window,text,256);if(id==process&&text.ToString()==title)found=window;return true;},IntPtr.Zero);
        if(found==IntPtr.Zero)EnumChildWindows(new IntPtr(app.MainFrameHWND),(window,_)=>{var text=new System.Text.StringBuilder(256);GetWindowText(window,text,256);if(text.ToString()==title&&IsWindowVisible(window))found=window;return true;},IntPtr.Zero);
        return found;
    }
    static bool Until(Func<bool> predicate) {
        for(int i=0;i<60;i++){
            try{if(predicate())return true;}catch(System.Windows.Automation.ElementNotAvailableException){}
            Thread.Sleep(100);
        }
        return false;
    }
    static System.Windows.Automation.AutomationElement? Element(IntPtr window,string text,bool prefix=false,bool id=false) {
        if(window==IntPtr.Zero)return null;
        var root=System.Windows.Automation.AutomationElement.FromHandle(window);
        var property=id?System.Windows.Automation.AutomationElement.AutomationIdProperty:System.Windows.Automation.AutomationElement.NameProperty;
        if(!prefix)return root.FindFirst(System.Windows.Automation.TreeScope.Descendants,new System.Windows.Automation.PropertyCondition(property,text));
        return root.FindAll(System.Windows.Automation.TreeScope.Descendants,System.Windows.Automation.Condition.TrueCondition)
            .Cast<System.Windows.Automation.AutomationElement>().FirstOrDefault(e=>e.Current.Name?.StartsWith(text,StringComparison.Ordinal)==true);
    }
    static void ClickButton(IntPtr window,string id) {
        var button=Element(window,id,id:true)??throw new Exception("Button unavailable: "+id);
        ((System.Windows.Automation.InvokePattern)button.GetCurrentPattern(System.Windows.Automation.InvokePattern.Pattern)).Invoke();
    }
    static void ClickPreview(IntPtr window)=>ClickButton(window,"PreviewButton");
    public static int Run(IApp app) {
        PartDocument? doc=null;bool passed=false;string? error=null;string? loadedLocation=null;
        try {
            app.ApplicationAddIns.UpdateAddInList();var addin=app.ApplicationAddIns.ItemById[FeatureWriter.ClientId];
            if(!addin.Activated)addin.Activate();
            if(!addin.Activated)throw new Exception("Native addin loader did not activate plugin");
            loadedLocation=addin.Location;Console.WriteLine("Loaded "+loadedLocation);
            var descriptions=new HashSet<string>();
            foreach(string name in new[]{"DogBone.Relief","DogBone.Tabs","DogBone.Fingers","DogBone.Edit"})
                if(app.CommandManager.ControlDefinitions[name] is not ButtonDefinition b)throw new Exception("Missing button: "+name);
                // IPictureDisp cannot be marshalled reliably across the Inventor process boundary.
                // Inspect rendered ribbon art separately; validate distinct help through its text API.
                else {descriptions.Add(b.ToolTipText);if(b.ProgressiveToolTip.Description.Length==0)throw new Exception("Missing help: "+name);}
            if(descriptions.Count!=4)throw new Exception("Command descriptions are duplicated");
            foreach(var ribbon in new[]{"Part","Assembly"}) {
                var panels=app.UserInterfaceManager.Ribbons[ribbon].RibbonTabs["DogBone.Tools"].RibbonPanels.Cast<RibbonPanel>().Select(p=>p.InternalName).ToList();
                if(panels.Contains("DogBone.Commands")||new[]{"DogBone.Reliefs","DogBone.Joints","DogBone.History"}.Except(panels).Any())throw new Exception("Ribbon spacing migration failed");
            }
            doc=Fixtures.Board(app,"hole");doc.Activate();var before=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);int count=doc.ComponentDefinition.Features.Count;
            void ExecuteRelief() {
                doc.SelectSet.Clear();foreach(SurfaceBody body in doc.ComponentDefinition.SurfaceBodies)doc.SelectSet.Select(body);
                ((ButtonDefinition)app.CommandManager.ControlDefinitions["DogBone.Relief"]).Execute();
            }
            var tabs=app.UserInterfaceManager.Ribbons["Part"].RibbonTabs;
            var previous=tabs.Cast<RibbonTab>().FirstOrDefault(t=>t.Active);
            tabs["DogBone.Tools"].Active=true;Thread.Sleep(300);
            Capture(new IntPtr(app.MainFrameHWND),"native-ribbon",1500,320);
            if(previous!=null)previous.Active=true;
            ExecuteRelief();
            if(!Until(()=>Find(app,"狗骨头")!=IntPtr.Zero))throw new Exception("Command did not open the modeless preview form");
            var window=Find(app,"狗骨头");
            ClickPreview(window);
            if(!Until(()=>Element(window,"启用 4 处水口",true)!=null))throw new Exception("Preview did not finish recognition/drawing");
            var pane=app.UserInterfaceManager.DockableWindows["DogBone.Properties"];
            if(!pane.Visible)throw new Exception("Property panel is not visible");
            if(!GetClientRect(new IntPtr(pane.HWND),out var hostBounds)||!GetWindowRect(window,out var contentBounds))throw new Exception("Cannot read docked bounds");
            Console.WriteLine($"Dock content: host={hostBounds.Right}x{hostBounds.Bottom}, form={contentBounds.Right-contentBounds.Left}x{contentBounds.Bottom-contentBounds.Top}");
            if(Math.Abs(hostBounds.Right-(contentBounds.Right-contentBounds.Left))>2||Math.Abs(hostBounds.Bottom-(contentBounds.Bottom-contentBounds.Top))>2)throw new Exception("Docked content does not fit its parent");
            foreach(var key in new[]{"PreviewButton","Apply","ApplyNext","Cancel"}) {
                var button=Element(window,key,id:true)??throw new Exception("Missing footer: "+key);
                var bounds=button.Current.BoundingRectangle;
                if(bounds.IsEmpty||button.Current.IsOffscreen||bounds.Left<contentBounds.Left-1||bounds.Top<contentBounds.Top-1||
                    bounds.Right>contentBounds.Right+1||bounds.Bottom>contentBounds.Bottom+1)throw new Exception("Clipped footer: "+key);
            }
            var advanced=Element(window,"高级特性")??throw new Exception("Advanced section missing");
            var expand=(System.Windows.Automation.ExpandCollapsePattern)advanced.GetCurrentPattern(System.Windows.Automation.ExpandCollapsePattern.Pattern);
            expand.Expand();
            if(!Until(()=>Element(window,"附加余量")!=null))throw new Exception("Advanced section did not expand");
            expand.Collapse();
            if(!Until(()=>expand.Current.ExpandCollapseState==System.Windows.Automation.ExpandCollapseState.Collapsed))throw new Exception("Advanced section did not collapse");
            Capture(new IntPtr(pane.HWND),"native-properties-relief");
            if(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=before||doc.ComponentDefinition.Features.Count!=count)throw new Exception("Preview changed native model");
            PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero);
            if(!Until(()=>Find(app,"狗骨头")==IntPtr.Zero))throw new Exception("Preview did not close");
            if(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=before||doc.ComponentDefinition.Features.Count!=count)throw new Exception("Cancel changed native model");
            ExecuteRelief();
            if(!Until(()=>Find(app,"狗骨头")!=IntPtr.Zero))throw new Exception("Second preview did not open");
            window=Find(app,"狗骨头");
            ClickPreview(window);
            if(!Until(()=>Element(window,"启用 4 处水口",true)!=null))throw new Exception("Second recognition failed");
            ClickButton(window,"Apply");
            if(!Until(()=>Find(app,"狗骨头")==IntPtr.Zero))throw new Exception("Generate did not finish");
            if(doc.ComponentDefinition.Features.ClientFeatures.Count!=1||History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])==before)throw new Exception("Loaded plugin failed to commit geometry/history");
            app.TransactionManager.UndoTransaction();
            if(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=before)throw new Exception("Loaded plugin commit undo failed");
            app.TransactionManager.RedoTransaction();
            var output=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);
            ((ButtonDefinition)app.CommandManager.ControlDefinitions["DogBone.Edit"]).Execute();
            if(!Until(()=>Find(app,"编辑 · 狗骨头")!=IntPtr.Zero))throw new Exception("Explicit edit did not load original operation");
            window=Find(app,"编辑 · 狗骨头");ClickPreview(window);
            if(!Until(()=>Element(window,"启用 4 处水口",true)!=null))throw new Exception("Explicit edit recognition failed");
            pane.Visible=false;
            if(!Until(()=>Find(app,"编辑 · 狗骨头")==IntPtr.Zero))throw new Exception("Hiding panel did not cancel preview");
            if(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=output)throw new Exception("Edit cancel changed model");
            ((ButtonDefinition)app.CommandManager.ControlDefinitions["DogBone.Edit"]).Execute();
            if(!Until(()=>Find(app,"编辑 · 狗骨头")!=IntPtr.Zero))throw new Exception("Edit without tree selection failed");
            window=Find(app,"编辑 · 狗骨头");ClickPreview(window);
            if(!Until(()=>Element(window,"启用 4 处水口",true)!=null))throw new Exception("Edit recognition failed");
            ClickButton(window,"Apply");
            if(!Until(()=>Find(app,"编辑 · 狗骨头")==IntPtr.Zero)||doc.ComponentDefinition.Features.ClientFeatures.Count!=1)throw new Exception("Edit stacked history or failed to finish");
            app.TransactionManager.UndoTransaction();if(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=output)throw new Exception("Edit GUI undo failed");
            Fixtures.Cut(app,doc,7,2,8.5,4);doc.SelectSet.Clear();var afterCut=History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1]);
            ExecuteRelief();
            if(!Until(()=>Find(app,"狗骨头")!=IntPtr.Zero))throw new Exception("Append preview did not open after native cut");
            window=Find(app,"狗骨头");ClickPreview(window);
            if(!Until(()=>Element(window,"启用 4 处水口",true)!=null))throw new Exception("Append did not isolate new corners");
            PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero);
            if(!Until(()=>Find(app,"狗骨头")==IntPtr.Zero)||History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=afterCut)throw new Exception("Append cancel changed model");
            ExecuteRelief();
            if(!Until(()=>Find(app,"狗骨头")!=IntPtr.Zero))throw new Exception("Append preview did not reopen");
            window=Find(app,"狗骨头");ClickPreview(window);
            if(!Until(()=>Element(window,"启用 4 处水口",true)!=null))throw new Exception("Append recognition failed");
            ClickButton(window,"Apply");
            if(!Until(()=>Find(app,"狗骨头")==IntPtr.Zero)||doc.ComponentDefinition.Features.ClientFeatures.Count!=2)throw new Exception("Append failed to preserve both batches");
            app.TransactionManager.UndoTransaction();if(History.Fingerprint(doc.ComponentDefinition.SurfaceBodies[1])!=afterCut||doc.ComponentDefinition.Features.ClientFeatures.Count!=1)throw new Exception("Append GUI undo lost earlier geometry");
            app.TransactionManager.RedoTransaction();if(doc.ComponentDefinition.Features.ClientFeatures.Count!=2)throw new Exception("Append GUI redo failed");
            doc.Close(true);doc=Fixtures.Board(app,"plain");Fixtures.SecondBoard(app,doc,5.4,0);doc.Activate();
            doc.SelectSet.Clear();
            ((ButtonDefinition)app.CommandManager.ControlDefinitions["DogBone.Fingers"]).Execute();
            if(!Until(()=>Find(app,"指接")!=IntPtr.Zero))throw new Exception("Finger command did not open");window=Find(app,"指接");
            if(!Until(()=>Element(window,"请选择至少一块被插板。",true)!=null))throw new Exception("Finger anchor picker did not start");
            app.CommandManager.DoSelect(doc.ComponentDefinition.SurfaceBodies[1].Faces[1]);
            if(!Until(()=>Element(window,"请选择至少一块插板。",true)!=null))throw new Exception("Finger anchor selection failed");
            ClickButton(window,"JointInsertSelect");
            if(!Until(()=>Element(window,"↖  选择中 · 0 块")!=null))throw new Exception("Finger insert picker did not start");
            app.CommandManager.DoSelect(doc.ComponentDefinition.SurfaceBodies[2].Faces[1]);
            if(!Until(()=>Element(window,"设置完成后，按 Enter 预览。",true)!=null))throw new Exception("Finger selection must wait for Preview");
            ClickPreview(window);
            if(!Until(()=>Element(window,"启用 ",true)!=null))throw new Exception("Finger preview failed");
            // Recognition can finish before the new PictureBox receives its first paint.
            Thread.Sleep(300);Capture(new IntPtr(pane.HWND),"native-properties-fingers");
            ClickButton(window,"Apply");
            if(!Until(()=>Find(app,"指接")==IntPtr.Zero)||doc.ComponentDefinition.Features.ClientFeatures.Count!=1||doc.ComponentDefinition.SurfaceBodies.Count!=2)throw new Exception("GUI fingers failed");
            if(doc.ComponentDefinition.Features.ExtrudeFeatures.Cast<ExtrudeFeature>().Any(e=>e.HealthStatus!=HealthStatusEnum.kUpToDateHealth))throw new Exception("GUI fingers produced unhealthy feature");
            passed=true;Console.WriteLine("PASS Native loader, distinct help, three ribbon panels, docked properties, cancel, GUI generate/undo/redo, append after native cut, explicit edit and fully overlapping fingers");
        }catch(Exception e){error=e.ToString();Console.WriteLine("FAIL "+error);}
        finally {
            foreach(var title in new[]{"狗骨头","编辑 · 狗骨头","指接"}){var window=Find(app,title);if(window!=IntPtr.Zero){PostMessage(window,0x10,IntPtr.Zero,IntPtr.Zero);Until(()=>Find(app,title)==IntPtr.Zero);}}
            doc?.Close(true);
            File.WriteAllText("artifacts/loader-tests.json",JsonSerializer.Serialize(new{passed,version=app.SoftwareVersion.DisplayVersion,loadedLocation,utc=DateTime.UtcNow,error,scope="Native loader, four distinct help texts, three ribbon groups, docked property panel, recognition/drawing, cancel/hide, GUI confirm, undo/redo, append after native cut, explicit edit, fully overlapping fingers. Icons require visual inspection: IPictureDisp getter fails across processes. Real mouse add/exclude not automated."},new JsonSerializerOptions{WriteIndented=true}));
        }
        return passed?0:1;
    }
}
internal static class Fixtures {
    public static PartDocument Board(IApp app,string shape) {
        var doc=(PartDocument)app.Documents.Add(DocumentTypeEnum.kPartDocumentObject,app.FileManager.GetTemplateFile(DocumentTypeEnum.kPartDocumentObject),true);
        try {
            var def=doc.ComponentDefinition;var tg=app.TransientGeometry;var s=def.Sketches.Add(def.WorkPlanes[3]);
            s.SketchLines.AddAsTwoPointRectangle(tg.CreatePoint2d(0,0),tg.CreatePoint2d(10,6));
            var e=def.Features.ExtrudeFeatures.CreateExtrudeDefinition(s.Profiles.AddForSolid(),PartFeatureOperationEnum.kNewBodyOperation);
            e.SetDistanceExtent(0.6,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);def.Features.ExtrudeFeatures.Add(e);
            if(shape=="notch")Cut(app,doc,4,3.5,6,7);
            else if(shape!="plain")Cut(app,doc,3,2,6,4,shape=="blind"?0.4:null);
            doc.Update();return doc;
        }catch{doc.Close(true);throw;}
    }
    public static void Cut(IApp app,PartDocument doc,double x0,double y0,double x1,double y1,double? depth=null) {
        var def=doc.ComponentDefinition;var tg=app.TransientGeometry;var h=def.Sketches.Add(def.WorkPlanes[3]);
        h.SketchLines.AddAsTwoPointRectangle(tg.CreatePoint2d(x0,y0),tg.CreatePoint2d(x1,y1));
        var cut=def.Features.ExtrudeFeatures.CreateExtrudeDefinition(h.Profiles.AddForSolid(),PartFeatureOperationEnum.kCutOperation);
        if(depth.HasValue)cut.SetDistanceExtent(depth.Value,PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        else cut.SetThroughAllExtent(PartFeatureExtentDirectionEnum.kPositiveExtentDirection);
        def.Features.ExtrudeFeatures.Add(cut);doc.Update();
    }
    public static void SecondBoard(IApp app,PartDocument doc,double baseY=6,double baseZ=0.6,double thickness=0.6,double length=10) {
        // First board: X=0..100, Y=0..60, Z=0..6 mm.
        // Second: X=0..100, Y=60..66, Z=6..66. Two perpendicular endpoints touch.
        var def=doc.ComponentDefinition;var tg=app.TransientGeometry;
        var plane=def.WorkPlanes.AddFixed(tg.CreatePoint(0,baseY,baseZ),tg.CreateUnitVector(1,0,0),tg.CreateUnitVector(0,0,1));
        var s=def.Sketches.Add(plane,false);
        s.SketchLines.AddAsTwoPointRectangle(s.ModelToSketchSpace(tg.CreatePoint(0,baseY,baseZ)),s.ModelToSketchSpace(tg.CreatePoint(length,baseY,baseZ+6)));
        var ex=def.Features.ExtrudeFeatures.CreateExtrudeDefinition(s.Profiles.AddForSolid(),PartFeatureOperationEnum.kNewBodyOperation);
        ex.SetDistanceExtent(thickness,PartFeatureExtentDirectionEnum.kNegativeExtentDirection);def.Features.ExtrudeFeatures.Add(ex);doc.Update();
    }
}
