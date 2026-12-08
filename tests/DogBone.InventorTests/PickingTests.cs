using System.Reflection;
using System.Text.Json;
using DogBone.AddIn;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
using Path=System.IO.Path;
using File=System.IO.File;
using Directory=System.IO.Directory;

internal static class PickingTests {
    public static int Run(IApp app) {
        var results=new List<object>();int failed=0;
        void Check(bool condition,string message){if(!condition)throw new Exception(message);}
        void Test(string name,Action action) {
            try{action();results.Add(new{name,passed=true});Console.WriteLine("PASS "+name);}
            catch(Exception e){failed++;results.Add(new{name,passed=false,error=e.ToString()});Console.WriteLine("FAIL "+name+": "+e.Message);}
        }
        const BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic;
        void ClickBody(Preview preview,object entity,bool ctrl=false)=>
            typeof(Preview).GetMethod("SelectTarget",fields)!.Invoke(preview,[entity,ctrl]);
        // Use Inventor's selection protocol and receive the actual COM callback; no physical mouse input.
        void Pick(Preview preview,object entity) {
            var select=(SelectEvents)typeof(Preview).GetField("select",fields)!.GetValue(preview)!;
            int delivered=0;string? error=null;void Changed()=>delivered++;void Failed(string message)=>error=message;
            preview.TargetsChanged+=Changed;
            preview.Failed+=Failed;
            try {
                app.CommandManager.DoSelect(entity);
                var deadline=DateTime.UtcNow.AddSeconds(3);
                while(delivered==0&&error==null&&DateTime.UtcNow<deadline){System.Windows.Forms.Application.DoEvents();Thread.Sleep(20);}
                Check(delivered==1,$"One selection must change the list exactly once (received {delivered}; error: {error})");
                Check(select.SelectedEntities.Count==0,"Native selection was not reset for repeated clicks");
            }finally{preview.TargetsChanged-=Changed;preview.Failed-=Failed;}
        }
        PartDocument? part=null;
        var scratch=Path.Combine(Path.GetTempPath(),"DogBonePicking-"+Guid.NewGuid());Directory.CreateDirectory(scratch);
        try {
            part=Fixtures.Board(app,"hole");Fixtures.SecondBoard(app,part);part.SelectSet.Clear();
            var bodies=part.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().ToArray();var before=bodies.Select(History.Fingerprint).ToArray();
            Test("Preview circle click toggles one relief without changing the selected boards",()=> {
                var session=new Session{App=app,Root=(Document)part,Plates=Targets.Read(app,(Document)part)};session.Refresh();
                var candidate=session.Plan.Candidates[0];
                using var preview=new Preview(session);
                var world=Coordinates.Point(app,Coordinates.World(app,candidate.Plate,candidate.Plate.Frame.World(candidate.PreviewRelief(session.Options).Center,candidate.Plate.Top)));
                var point=app.ActiveView.Camera.ModelToViewSpace(world);
                void Click(ShiftStateEnum shift)=>typeof(Preview).GetMethod("Click",fields)!.Invoke(preview,[MouseButtonEnum.kLeftMouseButton,shift,world,point,app.ActiveView]);
                Click((ShiftStateEnum)0);Check(!session.State.Enabled(candidate.Id),"Click ignored or did not exclude the enabled relief");
                Check(session.Plates.Count==2,"Relief click removed its board");
                Click((ShiftStateEnum)0);Check(session.State.Enabled(candidate.Id),"Click did not restore excluded relief");
                Click(ShiftStateEnum.kShiftStateCtrl);Click(ShiftStateEnum.kShiftStateCtrl);
                Check(!session.State.Enabled(candidate.Id),"Ctrl click must remain an explicit exclusion");
                Check(session.Manual.Count==0,"Automatic preview toggles became manual corners");
                Check(bodies.Select(History.Fingerprint).SequenceEqual(before),"Preview edit modified geometry");
            });
            Test("Preview joint center click cancels and restores a pair",()=> {
                var session=new Session{App=app,Root=(Document)part,Plates=Targets.Read(app,(Document)part),Joints=true};
                session.Options.WithDogBones=false;session.Refresh();
                using var preview=new Preview(session);
                var op=session.Plan.JointPreviews.First();var center=op.Points.Aggregate(default(V2),(sum,p)=>sum+p)*0.25;
                var world=Coordinates.Point(app,Coordinates.World(app,op.Plate,op.Plate.Frame.World(center,op.Plate.Top)));
                var point=app.ActiveView.Camera.ModelToViewSpace(world);
                void Click(ShiftStateEnum shift)=>typeof(Preview).GetMethod("Click",fields)!.Invoke(preview,[MouseButtonEnum.kLeftMouseButton,shift,world,point,app.ActiveView]);
                Click((ShiftStateEnum)0);Check(session.Options.ExcludedJoints.SetEquals([op.JointId]),"Click failed to exclude exactly one paired joint");
                Check(session.Plates.Count==2&&session.Plan.JointPreviews.Count==6,"Click removed a board or excluded preview marker");
                Click((ShiftStateEnum)0);Check(session.Options.ExcludedJoints.Count==0,"Second click did not restore joint");
                Click(ShiftStateEnum.kShiftStateCtrl);Click(ShiftStateEnum.kShiftStateCtrl);Check(session.Options.ExcludedJoints.Count==1,"Ctrl click must keep joint excluded");
                Check(bodies.Select(History.Fingerprint).SequenceEqual(before),"Joint preview click modified geometry");
            });
            Test("New part command starts empty and immediately activates model picking",()=> {
                var session=CommandSessions.Open(app,(Document)part,false,JointKind.Tabs);
                Check(session.Plates.Count==0,"Unselected bodies were automatically included");
                using var form=new CommandForm(session,false){TopLevel=false,FormBorderStyle=FormBorderStyle.None};form.Show();System.Windows.Forms.Application.DoEvents();
                var button=(Button)form.Controls.Find("BoardSelect",true).Single();
                Check(button.Text.Contains("选择中"),"Model picking requires an extra activation click");
                Check(button.Text.Contains("0 块")&&form.Controls.Find("BoardList",true).Length==0,"Picker should display only the count");
                Check(!form.Controls.Cast<Control>().SelectMany(All).OfType<Button>().Single(b=>b.Text=="确定").Enabled,"Empty selection permits commit");
                form.Close();
            });
            Test("Part selection callbacks add, remove and re-add the clicked body",()=> {
                part.Activate();
                var session=new Session{App=app,Root=(Document)part,Plates=[]};session.Refresh();
                using var preview=new Preview(session);preview.PickingMode=BoardPickingMode.Boards;
                preview.TargetsChanged+=session.Refresh;
                Pick(preview,bodies[0]);Check(session.Plates.Count==1&&session.Plan.Candidates.Count==4,"Clicked body not included in preview");
                Pick(preview,bodies[0]);Check(session.Plates.Count==0&&session.Plan.Candidates.Count==0,"Repeated click did not remove body");
                Pick(preview,bodies[0]);Pick(preview,bodies[1]);Check(session.Plates.Count==2,"Body selection did not add both bodies");
                Check(bodies.Select(History.Fingerprint).SequenceEqual(before),"Picking changed source geometry");
            });
            Test("Preselected part body is preserved without including other bodies",()=> {
                part.SelectSet.Clear();part.SelectSet.Select(bodies[1]);
                var session=CommandSessions.Open(app,(Document)part,false,JointKind.Tabs);
                Check(session.Plates.Count==1&&session.Plates[0].BodyName==bodies[1].Name,"Preselection ignored or expanded");part.SelectSet.Clear();
            });
            Test("Live panel calculates only on Preview and invalidates changed settings",()=> {
                part.Activate();part.SelectSet.Clear();
                var session=CommandSessions.Open(app,(Document)part,false,JointKind.Tabs);
                using var form=new CommandForm(session){TopLevel=false,FormBorderStyle=FormBorderStyle.None};form.Show();System.Windows.Forms.Application.DoEvents();
                var preview=(Preview)typeof(CommandForm).GetField("preview",fields)!.GetValue(form)!;
                var button=(Button)form.Controls.Find("BoardSelect",true).Single();
                var apply=form.Controls.Cast<Control>().SelectMany(All).OfType<Button>().Single(b=>b.Text=="确定");
                var previewButton=(Button)form.Controls.Find("PreviewButton",true).Single();
                var diameter=(NumericUpDown)typeof(CommandForm).GetField("diameter",fields)!.GetValue(form)!;
                Pick(preview,bodies[0]);
                Check(button.Text.Contains("1 块")&&previewButton.Enabled&&!apply.Enabled&&session.Plan.Candidates.Count==0,"Picking should update the count without calculating");
                Check(session.Plates.Single().BaselineSnapshot.Length==0,"Picking saved a body snapshot");
                previewButton.PerformClick();
                Check(preview.PickingMode==BoardPickingMode.None&&apply.Enabled&&session.Plan.Candidates.Count==4,"Preview did not calculate or finish picking");
                diameter.Value+=0.1m;
                Check(!apply.Enabled&&session.Plan.Candidates.Count==0,"Parameter change left a stale preview available");
                previewButton.PerformClick();Check(apply.Enabled&&session.Plan.Candidates.Count==4,"New settings did not reach preview");
                button.PerformClick();Pick(preview,bodies[0]);
                Check(button.Text.Contains("0 块")&&!previewButton.Enabled&&!apply.Enabled,"Removing the board did not update the controls");
                form.Close();Check(bodies.Select(History.Fingerprint).SequenceEqual(before),"Cancel modified model");
            });
            part.SaveAs(Path.Combine(scratch,"boards.ipt"),false);
            AssemblyDocument? assembly=null;
            try {
                assembly=(AssemblyDocument)app.Documents.Add(DocumentTypeEnum.kAssemblyDocumentObject,app.FileManager.GetTemplateFile(DocumentTypeEnum.kAssemblyDocumentObject),true);
                var first=assembly.ComponentDefinition.Occurrences.Add(part.FullFileName,app.TransientGeometry.CreateMatrix());
                var matrix=app.TransientGeometry.CreateMatrix();matrix.SetTranslation(app.TransientGeometry.CreateVector(20,0,0));
                var second=assembly.ComponentDefinition.Occurrences.Add(part.FullFileName,matrix);assembly.SelectSet.Clear();
                Test("Assembly command picks one body proxy at a time",()=> {
                    assembly.Activate();
                    var session=CommandSessions.Open(app,(Document)assembly,false,JointKind.Tabs);Check(session.Plates.Count==0,"Assembly starts with unwanted instances");
                    using var preview=new Preview(session);preview.PickingMode=BoardPickingMode.Boards;
                    first.CreateGeometryProxy(bodies[0],out var firstBody);
                    second.CreateGeometryProxy(bodies[0],out var secondBody);
                    Pick(preview,firstBody);Check(session.Plates.Count==1&&session.Plates[0].Instance==first.Name,"First proxy did not identify a single body");
                    Pick(preview,secondBody);Check(session.Plates.Count==2,"Same-source occurrence identity was lost");
                    Pick(preview,firstBody);Check(session.Plates.Count==1&&session.Plates[0].Instance==second.Name,"Removing first body proxy removed its peer");
                });
                Test("Assembly face preselection and callback identify the correct occurrence",()=> {
                    first.CreateGeometryProxy(bodies[0].Faces[1],out var face);assembly.SelectSet.Select(face);
                    var session=CommandSessions.Open(app,(Document)assembly,false,JointKind.Tabs);
                    Check(session.Plates.Count==1&&session.Plates[0].Instance==first.Name,"Face preselection not resolved");
                    using var preview=new Preview(session);preview.PickingMode=BoardPickingMode.Boards;Pick(preview,face);Check(session.Plates.Count==0,"Proxy click did not remove the selected body");
                    Check(bodies.Select(History.Fingerprint).SequenceEqual(before),"Assembly selection changed source geometry");
                });
                Test("Editing a reused part in place selects its active instance",()=> {
                    // Inventor activates an already visible part tab instead of
                    // entering in-place edit. Use a source with no separate view.
                    string copy=Path.Combine(scratch,"in-place-source.ipt");
                    File.Copy(part.FullFileName,copy);
                    AssemblyDocument? host=null;
                    PartDocument? source=null;
                    try {
                        host=(AssemblyDocument)app.Documents.Add(DocumentTypeEnum.kAssemblyDocumentObject,
                            app.FileManager.GetTemplateFile(DocumentTypeEnum.kAssemblyDocumentObject),true);
                        var active=host.ComponentDefinition.Occurrences.Add(copy,app.TransientGeometry.CreateMatrix());
                        host.ComponentDefinition.Occurrences.Add(copy,matrix);
                        source=(PartDocument)active.Definition.Document;
                        Check(source.FullFileName==copy,"The test occurrence did not reference its private source");
                        active.Edit();
                        Check(app.ActiveDocument?.InternalName==host.InternalName&&app.ActiveEditDocument?.FullFileName==copy,
                            "The part did not enter in-place edit");
                        var parts=source.ComponentDefinition.SurfaceBodies;
                        var session=CommandSessions.Open(app,(Document)host,true,JointKind.Tabs);
                        session.Options.WithDogBones=false;
                        Check(session.PickJointAnchor(parts[1].Faces[1],false)&&session.PickJointInsert(parts[2].Faces[1],false),
                            "Native in-place part faces were not recognized");
                        Check(session.Plates.All(p=>p.Instance==active.Name),"The same-source peer was selected");
                        session.Refresh();
                        Check(session.HasPreview&&session.Plan.JointPreviews.Count>0,"The active part could not preview a joint");
                        active.ExitEdit(ExitTypeEnum.kExitToParent);
                    }finally {
                        host?.Close(true);
                        foreach(var document in app.Documents.Cast<Document>().Where(d=>d.FullFileName==copy).ToArray())
                            document.Close(true);
                    }
                });
                Test("Joint panel uses separate roles and selects individual bodies in an assembly",()=> {
                    assembly.Activate();assembly.SelectSet.Clear();
                    first.CreateGeometryProxy(bodies[0].Faces[1],out var anchorFace);
                    second.CreateGeometryProxy(bodies[0].Faces[1],out var otherAnchorFace);
                    first.CreateGeometryProxy(bodies[1].Faces[1],out var insertFace);
                    second.CreateGeometryProxy(bodies[1].Faces[1],out var otherInsertFace);
                    assembly.SelectSet.Select(anchorFace);
                    var session=CommandSessions.Open(app,(Document)assembly,true,JointKind.Tabs);
                    Check(session.Plates.Count==0,"Preselection was assigned a joint role");
                    assembly.SelectSet.Clear();
                    session.Options.WithDogBones=false;
                    using var form=new CommandForm(session){TopLevel=false,FormBorderStyle=FormBorderStyle.None};
                    form.Show();System.Windows.Forms.Application.DoEvents();
                    var preview=(Preview)typeof(CommandForm).GetField("preview",fields)!.GetValue(form)!;
                    var anchor=(Button)form.Controls.Find("JointAnchorSelect",true).Single();
                    var inserts=(Button)form.Controls.Find("JointInsertSelect",true).Single();
                    var previewButton=(Button)form.Controls.Find("PreviewButton",true).Single();
                    var apply=form.Controls.Cast<Control>().SelectMany(All).OfType<Button>().Single(b=>b.Text=="确定");
                    Check(preview.PickingMode==BoardPickingMode.JointAnchor,"Initial picker is not the anchor");
                    inserts.PerformClick();
                    Pick(preview,insertFace);Pick(preview,otherInsertFace);
                    Check(inserts.Text.Contains("2 块")&&session.JointAnchor==null&&session.Plan.JointPreviews.Count==0&&!previewButton.Enabled&&!apply.Enabled,"Insert-only selection produced a preview or lost an insert");
                    ClickBody(preview,insertFace);
                    Check(inserts.Text.Contains("2 块"),"A repeated plain click removed an insert");
                    ClickBody(preview,insertFace,ctrl:true);
                    Check(inserts.Text.Contains("1 块"),"Ctrl click did not remove a selected insert");
                    ClickBody(preview,insertFace,ctrl:true);
                    Check(inserts.Text.Contains("2 块"),"Ctrl click did not add an unselected insert");
                    anchor.PerformClick();Pick(preview,anchorFace);Pick(preview,otherAnchorFace);
                    Check(anchor.Text.Contains("2 块")&&inserts.Text.Contains("2 块"),"Second receiving board replaced the first");
                    ClickBody(preview,anchorFace);
                    Check(anchor.Text.Contains("2 块"),"Repeated plain click removed a receiving board");
                    ClickBody(preview,otherAnchorFace,ctrl:true);
                    Check(session.JointAnchor?.BodyName==bodies[0].Name&&session.JointAnchor?.Instance==first.Name&&anchor.Text.Contains("1 块")&&inserts.Text.Contains("2 块"),"Anchor selection changed the inserts or selected the entire occurrence");
                    Check(previewButton.Enabled&&!apply.Enabled&&session.Plan.JointPreviews.Count==0,"Picking calculated a joint before Preview");
                    previewButton.PerformClick();
                    Check(session.Plan.JointPreviews.Count==0&&!apply.Enabled,"Selected instances of the same source body accepted different cuts");
                    if(preview.PickingMode!=BoardPickingMode.JointAnchor)anchor.PerformClick();
                    Pick(preview,otherAnchorFace);
                    previewButton.PerformClick();
                    Check(session.Plan.JointPreviews.Select(p=>p.Plate.Instance).ToHashSet().SetEquals([first.Name,second.Name]),
                        "The two matching instance pairs were not included in the preview");
                    Check(session.Plan.JointPreviews.GroupBy(op=>op.ConnectionId).All(group=>group.Select(op=>op.Plate.Instance).Distinct().Count()==1),
                        "Disjoint occurrences were paired");
                    inserts.PerformClick();ClickBody(preview,anchorFace);
                    Check(session.JointAnchor!=null&&session.Plates.Count==4&&inserts.Text.Contains("2 块"),"Anchor also became an insert");
                    anchor.PerformClick();ClickBody(preview,anchorFace,ctrl:true);
                    ClickBody(preview,otherAnchorFace,ctrl:true);
                    Check(session.JointAnchor==null&&inserts.Text.Contains("2 块")&&session.Plan.JointPreviews.Count==0&&!apply.Enabled,"Clearing the anchor did not clear just the anchor and preview");
                    Pick(preview,insertFace);
                    Check(session.JointAnchor?.BodyName==bodies[1].Name&&session.JointAnchor?.Instance==first.Name&&inserts.Text.Contains("1 块"),"Changing an insert to the anchor did not remove it from the inserts");
                    form.Close();
                });
                AssemblyDocument? nestedRoot=null;AssemblyDocument? nestedDefinition=null;
                try {
                    nestedDefinition=(AssemblyDocument)app.Documents.Add(DocumentTypeEnum.kAssemblyDocumentObject,app.FileManager.GetTemplateFile(DocumentTypeEnum.kAssemblyDocumentObject),false);
                    var child=nestedDefinition.ComponentDefinition.Occurrences.Add(part.FullFileName,app.TransientGeometry.CreateMatrix());
                    var nestedFile=Path.Combine(scratch,"nested.iam");nestedDefinition.SaveAs(nestedFile,false);
                    nestedRoot=(AssemblyDocument)app.Documents.Add(DocumentTypeEnum.kAssemblyDocumentObject,app.FileManager.GetTemplateFile(DocumentTypeEnum.kAssemblyDocumentObject),true);
                    var placement=app.TransientGeometry.CreateMatrix();
                    placement.SetToRotation(0.73,app.TransientGeometry.CreateVector(1,2,3),app.TransientGeometry.CreatePoint());
                    placement.SetTranslation(app.TransientGeometry.CreateVector(8,-4,3));
                    var parent=nestedRoot.ComponentDefinition.Occurrences.Add(nestedFile,placement);
                    var suppressed=nestedRoot.ComponentDefinition.Occurrences.Add(nestedFile,app.TransientGeometry.CreateMatrix());
                    suppressed.Suppress(true);
                    Test("Nested assembly face proxy resolves its leaf part",()=> {
                        nestedRoot.Activate();nestedRoot.SelectSet.Clear();
                        parent.CreateGeometryProxy(child,out var childProxyObject);var childProxy=(ComponentOccurrenceProxy)childProxyObject;
                        childProxy.CreateGeometryProxy(bodies[0].Faces[1],out var nestedFace);
                        var session=CommandSessions.Open(app,(Document)nestedRoot,false,JointKind.Tabs);
                        using var preview=new Preview(session);preview.PickingMode=BoardPickingMode.Boards;Pick(preview,nestedFace);
                        Check(session.Plates.Count==1&&session.Plates[0].Instance.Contains("/",StringComparison.Ordinal),"Nested face proxy did not resolve to a leaf occurrence");
                        var plate=session.Plates.Single();
                        Check(plate.Document.InternalName==part.InternalName,"Nested face proxy resolved the wrong source document");
                        var vertex=bodies[0].Vertices[1];
                        childProxy.CreateGeometryProxy(vertex,out var vertexProxy);
                        var point=Coordinates.World(app,plate,Coordinates.Mm(vertex.Point));
                        Check((point-Coordinates.Mm(((VertexProxy)vertexProxy).Point)).Length<0.001,"Placement was applied twice to the nested leaf");
                        session.Refresh();
                        Check(session.HasPreview&&session.Plan.Candidates.Count==4,"Suppressed branch blocked preview of the selected leaf");
                    });
                    Test("Editing a subassembly in place supports selection and joint preview",()=> {
                        nestedRoot.Activate();
                        parent.Edit();
                        try {
                            Check(app.ActiveEditDocument?.InternalName==nestedDefinition.InternalName,"The subassembly did not enter in-place edit");
                            child.CreateGeometryProxy(bodies[0].Faces[1],out var receiverFace);
                            child.CreateGeometryProxy(bodies[1].Faces[1],out var insertFace);
                            var session=CommandSessions.Open(app,(Document)nestedRoot,true,JointKind.Tabs);
                            session.Options.WithDogBones=false;
                            Check(Targets.Find((Document)nestedRoot,receiverFace).Count==1&&
                                Targets.Find((Document)nestedRoot,insertFace).Count==1,"The local edit geometry did not resolve");
                            parent.CreateGeometryProxy(child,out var parentScopedChild);
                            var contextualChild=(ComponentOccurrenceProxy)parentScopedChild;
                            contextualChild.CreateGeometryProxy(bodies[0].Faces[1],out var receiverInView);
                            contextualChild.CreateGeometryProxy(bodies[1].Faces[1],out var insertInView);
                            using var preview=new Preview(session);
                            preview.PickingMode=BoardPickingMode.JointAnchor;
                            Pick(preview,receiverInView);
                            preview.PickingMode=BoardPickingMode.JointInserts;
                            Pick(preview,insertInView);
                            session.Refresh();
                            Check(session.HasPreview&&session.Plan.JointPreviews.Count>0,"The selected subassembly pair could not be previewed");
                            Check(session.Plates.All(plate=>plate.Instance.StartsWith(parent.Name+"/",StringComparison.Ordinal)),
                                "Selection was assigned to the wrong occurrence");
                        }finally{parent.ExitEdit(ExitTypeEnum.kExitToTop);}
                    });
                }finally{nestedRoot?.Close(true);nestedDefinition?.Close(true);}
            }finally{assembly?.Close(true);}
        }finally{part?.Close(true);Directory.Delete(scratch,true);}
        File.WriteAllText("artifacts/picking-tests.json",JsonSerializer.Serialize(new{status=failed==0?"passed":"failed",addInVersion=typeof(Session).Assembly.GetName().Version?.ToString(),results,scope="Independent scratch models. Body and assembly proxy picking uses DoSelect and COM callbacks. Modifier behavior and preview clicks invoke the handlers directly. Physical mouse picking and highlight appearance require manual verification."},new JsonSerializerOptions{WriteIndented=true}));
        return failed==0?0:1;
    }
    static IEnumerable<Control> All(Control control)=>new[]{control}.Concat(control.Controls.Cast<Control>().SelectMany(All));
}
