using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
using File=System.IO.File;
using Path=System.IO.Path;
namespace DogBone.AddIn;

public record SavedCorner(string Id,Corner Corner);
public record SavedPlate(string BodyName,Frame Frame,double Bottom,double Top,double[]? Placement,string Instance,string Baseline,string Fingerprint,List<SavedCorner> Manual);
public record SavedParticipant(string DocumentId,SavedPlate Plate);
public record SavedNode(string Batch,string RootId,List<string> DocumentIds,bool Joints,Options Options,SelectionState State,List<SavedPlate> Plates) {
    public List<SavedParticipant> Context {get;init;}=[];
    public bool SplitTabSeams {get;init;}
    public bool ObliqueEnds {get;init;}
    public bool WholeTabSeam {get;init;}
}
public static class History {
    const string FingerprintVersion="v2:";
    public static bool Ours(ClientFeature f)=>f.ClientId.Equals(FeatureWriter.ClientId,StringComparison.OrdinalIgnoreCase)&&f.AttributeSets.NameIsUsed["DogBoneV1"];
    public static SavedNode Read(ClientFeature f)=>JsonSerializer.Deserialize<SavedNode>((string)f.AttributeSets["DogBoneV1"]["Recipe"].Value)??throw new InvalidOperationException("操作参数损坏。");
    public static string Fingerprint(SurfaceBody body) {
        var vertices=body.Vertices.Cast<Vertex>().Select(v=>Coordinates.Mm(v.Point))
            .Select(v=>Quantized(v.X)+","+Quantized(v.Y)+","+Quantized(v.Z))
            .Distinct().Order(StringComparer.Ordinal);
        var faceAreas=body.Faces.Cast<Face>().Select(f=>Quantized(f.Evaluator.Area*100))
            .Distinct().Order(StringComparer.Ordinal);
        return FingerprintVersion+Hash(vertices.Concat(faceAreas).Append(body.Faces.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Append(Quantized(body.Volume[0.001]*1000)));
    }
    static string Quantized(double value) {
        double rounded=Math.Round(value,3);
        return (rounded==0?0:rounded).ToString("F3",System.Globalization.CultureInfo.InvariantCulture);
    }
    static string LegacyFingerprint(SurfaceBody body) {
        var parts=body.Vertices.Cast<Vertex>().Select(v=>Coordinates.Mm(v.Point)).Select(v=>FormattableString.Invariant($"{v.X:F5},{v.Y:F5},{v.Z:F5}")).Order().ToList();
        parts.AddRange(body.Faces.Cast<Face>().Select(f=>f.Evaluator.Area.ToString("F7",System.Globalization.CultureInfo.InvariantCulture)).Order());
        parts.Add(body.Volume[0.001].ToString("F7",System.Globalization.CultureInfo.InvariantCulture));
        return Hash(parts);
    }
    static string Hash(IEnumerable<string> parts)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(";",parts))));
    static string CheckSavedFingerprint(SurfaceBody body,SavedPlate saved,HashSet<string> changed) {
        string current=Fingerprint(body);
        string comparable=saved.Fingerprint.StartsWith(FingerprintVersion,StringComparison.Ordinal)?current:LegacyFingerprint(body);
        if(comparable!=saved.Fingerprint)changed.Add(saved.BodyName);
        return current;
    }
    public static string SaveBody(IApp app,SurfaceBody body) {
        var file=Path.Combine(Path.GetTempPath(),"DogBone-"+Guid.NewGuid()+".sat");
        try {var bodies=app.TransientObjects.CreateObjectCollection();bodies.Add(body);app.TransientBRep.WriteToFile(bodies,file,"ACIS SAT");return Convert.ToBase64String(File.ReadAllBytes(file));}
        finally{if(File.Exists(file))File.Delete(file);}
    }
    public static SurfaceBody LoadBody(IApp app,string data) {
        var file=Path.Combine(Path.GetTempPath(),"DogBone-"+Guid.NewGuid()+".sat");
        try{File.WriteAllBytes(file,Convert.FromBase64String(data));var bodies=app.TransientBRep.ReadFromFile(file);if(bodies.Count!=1)throw new InvalidOperationException("基准实体快照无效。");return bodies[1];}
        finally{if(File.Exists(file))File.Delete(file);}
    }
    // New recipes omit SAT data for context-only plates. Their current native
    // body is still the baseline until that plate becomes an edit target.
    static (SurfaceBody Body,string Snapshot) Baseline(IApp app,SurfaceBody body,string snapshot) {
        if(!string.IsNullOrWhiteSpace(snapshot))return (LoadBody(app,snapshot),snapshot);
        return (body,SaveBody(app,body));
    }
    public static double[]? MatrixData(Matrix? matrix) {
        if(matrix==null)return null;double[] values=new double[16];matrix.GetMatrixData(ref values);return values;
    }
    public static Matrix? MatrixFrom(IApp app,double[]? values) {
        if(values==null)return null;var m=app.TransientGeometry.CreateMatrix();m.PutMatrixData(ref values);return m;
    }
    public static Session Edit(IApp app,Document root,ClientFeature node) {
        var seed=Read(node);var nodes=new List<ClientFeature>();var plates=new List<Plate>();var manual=new List<Candidate>();
        var changed=new HashSet<string>();
        if(root.InternalName!=seed.RootId)throw new ArgumentException("请从生成该操作的原零件或原部件文档中编辑。");
        var foundDocuments=new HashSet<string>();
        foreach(Document document in app.Documents) {
            if(document.DocumentType!=DocumentTypeEnum.kPartDocumentObject)continue;
            var doc=(PartDocument)document;var def=doc.ComponentDefinition;
            foreach(ClientFeature feature in def.Features.ClientFeatures) {
                if(!Ours(feature))continue;var saved=Read(feature);if(saved.Batch!=seed.Batch)continue;
                if(root.DocumentType!=DocumentTypeEnum.kAssemblyDocumentObject&&nodes.Count>0)throw new ArgumentException("该操作跨多个零件。请从原部件中编辑整个批次。");
                nodes.Add(feature);
                foundDocuments.Add(doc.InternalName);
                foreach(var item in saved.Plates) {
                    var body=def.SurfaceBodies.Cast<SurfaceBody>().SingleOrDefault(b=>b.Name==item.BodyName)??throw new ArgumentException("找不到原板件实体："+item.BodyName);
                    string fingerprint=CheckSavedFingerprint(body,item,changed);
                    var baseline=Baseline(app,body,item.Baseline);
                    var p=new Plate{Document=doc,Body=body,BodyName=item.BodyName,InputFingerprint=fingerprint,BaselineSnapshot=baseline.Snapshot,Frame=item.Frame,Bottom=item.Bottom,Top=item.Top,Placement=MatrixFrom(app,item.Placement),Instance=item.Instance,Baseline=baseline.Body};
                    plates.Add(p);
                    foreach(var c in item.Manual)manual.Add(new(c.Id,p,c.Corner,null));
                }
            }
        }
        if(nodes.Count==0)throw new ArgumentException("未找到可编辑的插件节点。");
        if(!foundDocuments.SetEquals(seed.DocumentIds))throw new ArgumentException("同一批次的配合零件未全部打开或节点已缺失，请打开原部件并检查配合侧节点。");
        // A fully excluded connection may leave a selected plate unmodified, with no
        // feature node of its own. Keep it available when that connection is restored.
        foreach(var context in seed.Context) {
            var item=context.Plate;
            if(plates.Any(p=>p.Document.InternalName==context.DocumentId&&p.BodyName==item.BodyName&&p.Instance==item.Instance))continue;
            var doc=app.Documents.Cast<Document>().OfType<PartDocument>().SingleOrDefault(d=>d.InternalName==context.DocumentId)
                ??throw new ArgumentException("请打开被排除连接的原板件后编辑。");
            var body=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().SingleOrDefault(b=>b.Name==item.BodyName)
                ??throw new ArgumentException("找不到被排除连接的原板件实体："+item.BodyName);
            string fingerprint=CheckSavedFingerprint(body,item,changed);
            var baseline=Baseline(app,body,item.Baseline);
            var p=new Plate{Document=doc,Body=body,BodyName=item.BodyName,InputFingerprint=fingerprint,BaselineSnapshot=baseline.Snapshot,Frame=item.Frame,Bottom=item.Bottom,Top=item.Top,Placement=MatrixFrom(app,item.Placement),Instance=item.Instance,Baseline=baseline.Body};
            plates.Add(p);foreach(var c in item.Manual)manual.Add(new(c.Id,p,c.Corner,null));
        }
        // Preserve the geometry-based joint and dogbone IDs in pre-split recipes.
        seed.Options.SplitTabSeams=seed.SplitTabSeams;
        seed.Options.ObliqueEnds=seed.ObliqueEnds;
        seed.Options.WholeTabSeam=seed.WholeTabSeam;
        var session=new Session{App=app,Root=root,Plates=plates,Joints=seed.Joints,Options=seed.Options,State=seed.State,Editing=nodes,Batch=seed.Batch};
        if(changed.Count>0)
            session.Notice="以下板件的几何与保存时有差异，替换原节点可能影响后续特征。请检查预览后决定是否继续。\n"+string.Join("、",changed.Order(StringComparer.Ordinal));
        session.EnsureJointAnchor();
        foreach(var c in manual)session.Manual[c.Id]=c;
        session.ValidateTargets();
        return session;
    }
}
