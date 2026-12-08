using System.Text.Json;
using DogBone.AddIn;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;

internal static class JointDiagnostics {
    public static int Run(IApp app,string[] args) {
        if(args.Contains("--documents")) {
            Console.WriteLine(JsonSerializer.Serialize(app.Documents.Cast<Document>().Select(d=>new{d.DisplayName,d.FullFileName,d.DocumentType}),new JsonSerializerOptions{WriteIndented=true}));return 0;
        }
        var name=args.FirstOrDefault(a=>a.StartsWith("--document="))?[11..];
        var root=name==null?app.ActiveDocument:app.Documents.Cast<Document>().Single(d=>d.DisplayName==name);
        if(root==null){Console.WriteLine("No active document; no model changes attempted.");return 2;}
        root.Activate();
        if(args.Contains("--history-preview")) {
            var doc=(PartDocument)root;
            var node=doc.ComponentDefinition.Features.ClientFeatures.Cast<ClientFeature>().First(History.Ours);
            var session=History.Edit(app,root,node);
            var recipe=History.Read(node);
            var historyBefore=session.Plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
            var planned=JointPlanner.Build(app,session.Plates,recipe.Options,new());
            double Intersection(RectCut r) {
                var body=app.TransientBRep.Copy(r.Plate.Baseline??r.Plate.Body);
                app.TransientBRep.DoBoolean(body,SolidOps.Tool(app,r),BooleanTypeEnum.kBooleanTypeIntersect);
                return body.Faces.Count==0?0:body.Volume[0.001]*1000;
            }
            var operations=planned.Select(r=>new{r.Plate.BodyName,r.Join,r.ConnectionId,r.JointId,intersectionMm3=Intersection(r)}).ToArray();
            var historyVariants=new List<object>();
            double originalMargin=session.Options.Margin;
            foreach(double margin in new[]{6.0,1.0,0.0}) {
                session.Options.Margin=margin;
                try {session.Refresh();historyVariants.Add(new{margin,operations=session.Plan.Rectangles.Count,candidates=session.Plan.Candidates.Select(c=>new{c.Plate.BodyName,c.Corner.Point,c.Invalid})});}
                catch(Exception e){historyVariants.Add(new{margin,error=e.ToString()});}
            }
            session.Options.Margin=originalMargin;
            var report=new{recipe.Options,unchanged=historyBefore.SequenceEqual(session.Plates.Select(p=>History.Fingerprint(p.Body))),boards=session.Plates.Select(p=>new{p.BodyName,p.Thickness,vertices=(p.Baseline??p.Body).Vertices.Cast<Vertex>().Select(v=>Coordinates.Mm(v.Point))}),operations,variants=historyVariants};
            System.IO.File.WriteAllText("artifacts/history-joint-diagnostic.json",JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine(JsonSerializer.Serialize(new{report.unchanged,operations,report.variants},new JsonSerializerOptions{WriteIndented=true}));
            return 0;
        }
        var plates=Targets.Read(app,root);
        var selected=args.FirstOrDefault(a=>a.StartsWith("--boards="))?[9..]?.Split(',');
        if(selected!=null)plates=plates.Where(p=>selected.Contains(p.BodyName)).ToList();
        var before=plates.Select(p=>History.Fingerprint(p.Body)).ToArray();
        var options=new Options{AutoSide=true};
        var notes=new List<string>();var pairs=new List<object>();
        for(int i=0;i<plates.Count;i++)for(int j=i+1;j<plates.Count;j++) {
            var a=plates[i];var b=plates[j];
            V3 Normal(Plate p)=>(Coordinates.World(app,p,p.Frame.N)-Coordinates.World(app,p,default)).Unit;
            List<V3> Vertices(Plate p)=>(p.Baseline??p.Body).Vertices.Cast<Vertex>().Select(v=>Coordinates.World(app,p,Coordinates.Mm(v.Point))).ToList();
            (double Lo,double Hi) Range(List<V3> v,V3 n)=>(v.Min(p=>p.Dot(n)),v.Max(p=>p.Dot(n)));
            int End((double Lo,double Hi) r,(double Lo,double Hi) slab) {
                bool pos=r.Lo>=slab.Lo-0.1&&r.Lo<=slab.Hi+0.1&&r.Hi>slab.Hi+0.1;
                bool neg=r.Hi>=slab.Lo-0.1&&r.Hi<=slab.Hi+0.1&&r.Lo<slab.Lo-0.1;
                return pos==neg?0:pos?1:-1;
            }
            var na=Normal(a);var nb=Normal(b);var va=Vertices(a);var vb=Vertices(b);
            var aa=Range(va,na);var bb=Range(vb,nb);var ba=Range(vb,na);var ab=Range(va,nb);
            int source=End(ba,aa),receiver=End(ab,bb);
            if(source==0&&receiver!=0){(a,b)=(b,a);(na,nb)=(nb,na);(va,vb)=(vb,va);(aa,bb)=(bb,aa);(ba,ab)=(ab,ba);(source,receiver)=(receiver,source);}
            var s=na.Cross(nb).Unit;var sa=Range(va,s);var sb=Range(vb,s);
            double start=Math.Max(sa.Lo,sb.Lo),end=Math.Min(sa.Hi,sb.Hi);
            object Probe(double t,double depth) {
                var pa=na*((aa.Lo+aa.Hi)/2)+nb*(receiver==0?(bb.Lo+bb.Hi)/2:receiver>0?bb.Hi+depth:bb.Lo-depth)+s*t;
                var pb=na*(source>0?aa.Hi+depth:aa.Lo-depth)+nb*((bb.Lo+bb.Hi)/2)+s*t;
                var la=Coordinates.Local(app,a,pa);var lb=Coordinates.Local(app,b,pb);
                return new {t,depth,pa,pb,la,lb,aInside=Coordinates.Inside(a.Baseline??a.Body,la),bInside=Coordinates.Inside(b.Baseline??b.Body,lb)};
            }
            var samples=new List<object>();
            for(int k=0;k<=32;k++) {
                double t=start+(end-start)*(0.001+0.998*k/32);
                var depths=new List<object>();
                foreach(double d in new[]{0.05,0.5,1,2,3,4,6,10}) {
                    var pa=na*((aa.Lo+aa.Hi)/2)+nb*(receiver==0?(bb.Lo+bb.Hi)/2:receiver>0?bb.Hi+d:bb.Lo-d)+s*t;
                    var pb=na*(source>0?aa.Hi+d:aa.Lo-d)+nb*((bb.Lo+bb.Hi)/2)+s*t;
                    depths.Add(new{depth=d,a=Coordinates.Inside(a.Baseline??a.Body,Coordinates.Local(app,a,pa)),b=Coordinates.Inside(b.Baseline??b.Body,Coordinates.Local(app,b,pb))});
                }
                samples.Add(new{t,depths});
            }
            pairs.Add(new{a=a.BodyName,b=b.BodyName,source,receiver,na,nb,s,aa=new[]{aa.Lo,aa.Hi},bb=new[]{bb.Lo,bb.Hi},ba=new[]{ba.Lo,ba.Hi},ab=new[]{ab.Lo,ab.Hi},start,end,probe=Probe(start+(end-start)*0.5,0.5),samples});
        }
        string? error=null;int rectangles=0,candidates=0,invalid=0;
        try {var session=new Session{App=app,Root=root,Plates=plates,Joints=true,Options=options};session.Refresh();rectangles=session.Plan.Rectangles.Count;candidates=session.Plan.Candidates.Count;invalid=session.Plan.Candidates.Count(c=>c.Invalid!=null);notes=session.Plan.Notes;}
        catch(Exception e){error=e.Message;}
        bool unchanged=plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before);
        var variants=new List<object>();
        if(args.Contains("--relief-variants")) {
            var baseline=new Session{App=app,Root=root,Plates=plates,Joints=true,Options=new Options{AutoSide=true}};baseline.Refresh();
            var ids=baseline.Plan.JointPreviews.Select(r=>r.JointId).Distinct().Order().ToArray();
            foreach(var style in new[]{ReliefStyle.Bisector,ReliefStyle.SideSemicircle})
            foreach(var excluded in new string?[]{null}.Concat(ids)) {
                var o=new Options{AutoSide=true,Style=style};if(excluded!=null)o.ExcludedJoints.Add(excluded);
                var s=new Session{App=app,Root=root,Plates=plates,Joints=true,Options=o};s.Refresh();
                variants.Add(new{style=style.ToString(),excluded,rectangles=s.Plan.Rectangles.Count,candidates=s.Plan.Candidates.Select(c=>new{c.Id,c.Plate.BodyName,c.Corner,c.Invalid,shape=c.PreviewRelief(o)})});
            }
        }
        unchanged=plates.Select(p=>History.Fingerprint(p.Body)).SequenceEqual(before);
        var history=plates.Select(p=>new{p.BodyName,nodes=p.Document.ComponentDefinition.Features.ClientFeatures.Cast<ClientFeature>().Where(History.Ours).Select(History.Read).Select(n=>new{n.Joints,n.Options.Kind,n.Options.Count,plates=n.Plates.Select(x=>x.BodyName)})});
        System.IO.File.WriteAllText("artifacts/joint-diagnostic.json",JsonSerializer.Serialize(new{document=root.DisplayName,addInVersion=typeof(Session).Assembly.GetName().Version?.ToString(),utc=DateTime.UtcNow,geometryUnchanged=unchanged,plates=plates.Select(p=>new{p.BodyName,p.Thickness}),options,rectangles,candidates,invalid,error,notes,pairs,history,variants},new JsonSerializerOptions{WriteIndented=true,NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals}));
        Console.WriteLine($"Read-only joint preview: {root.DisplayName}, {plates.Count} boards, {rectangles} operations, {candidates} reliefs, {invalid} invalid, geometry unchanged={unchanged}. {error}");
        return unchanged?0:1;
    }
}
