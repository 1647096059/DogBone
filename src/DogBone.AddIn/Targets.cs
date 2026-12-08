using Inventor;
using IApp=Inventor.Application;
using System.Runtime.InteropServices;
namespace DogBone.AddIn;

public static class Targets {
    // Resolve the entity without walking its geometry or exporting a SAT snapshot.
    public static List<Plate> FromEntity(IApp app,Document root,object entity)=>Find(root,entity).Select(p=>ReadPlate(app,p)).ToList();
    internal static List<Plate> Find(Document root,object entity) {
        SurfaceBody? body=NativeBody(entity);
        if(root.DocumentType==DocumentTypeEnum.kPartDocumentObject) {
            var doc=(PartDocument)root;
            if(body==null||!body.IsSolid||body.Parent is not PartComponentDefinition parent||((Document)parent.Document).InternalName!=doc.InternalName)return [];
            return [Pending(doc,body)];
        }
        if(root is not AssemblyDocument assembly)return [];
        bool pickedOccurrence=entity is ComponentOccurrence or ComponentOccurrenceProxy;
        if(body==null&&!pickedOccurrence)return [];
        var result=new List<Plate>();
        foreach(var occurrence in AssemblyOccurrences(assembly,entity,body)) {
            if(PartDefinition(occurrence) is not {} definition)continue;
            if(body!=null&&!BodyMatches(body,definition))continue;
            var bodies=body==null?definition.SurfaceBodies.Cast<SurfaceBody>():[body];
            result.AddRange(bodies.Where(b=>b.IsSolid).Select(b=>Pending((PartDocument)definition.Document,b,occurrence)));
        }
        return result;
    }
    internal static SurfaceBody? NativeBody(object entity) {
        try {
            return entity switch {
                SurfaceBodyProxy b=>NativeBody(b.NativeObject),
                FaceProxy f=>NativeBody(f.NativeObject)??NativeBody(f.SurfaceBody),
                EdgeProxy e=>NativeBody(e.NativeObject)??NativeBody(e.Parent),
                SurfaceBody b=>b,
                Face f=>f.SurfaceBody,
                Edge e=>e.Parent as SurfaceBody,
                _=>null
            };
        }catch(COMException){return null;}
    }
    internal static Edge? NativeEdge(object entity) {
        try {
            return entity switch {
                EdgeProxy e=>NativeEdge(e.NativeObject),
                Edge e=>e,
                _=>null
            };
        }catch(COMException){return null;}
    }
    static ComponentOccurrence? Occurrence(object entity) {
        if(entity is ComponentOccurrence occurrence)return occurrence;
        try {
            return entity switch {
                SurfaceBodyProxy b=>b.ContainingOccurrence,
                FaceProxy f=>f.ContainingOccurrence,
                EdgeProxy e=>e.ContainingOccurrence,
                _=>null
            };
        }catch(COMException){return null;}
    }
    internal static object? PickBody(Document root,object entity) {
        var body=NativeBody(entity);
        if(body==null||!body.IsSolid)return null;
        if(root is not AssemblyDocument)return body;
        // Inventor's selection filters act in the current edit context. Keep
        // the picked proxy there and resolve its assembly path after the click.
        try {
            if(entity is FaceProxy face&&face.SurfaceBody is SurfaceBodyProxy bodyProxy)return bodyProxy;
        }catch(COMException) {}
        return entity;
    }
    static Plate Pending(PartDocument doc,SurfaceBody body,ComponentOccurrence? occurrence=null)=>new(){
        Document=doc,Body=body,BodyName=body.Name,Instance=occurrence==null?"":InstanceKey(occurrence),Placement=occurrence==null?null:Placement(occurrence),
        InputFingerprint="",BaselineSnapshot="",Frame=null!,NeedsReading=true
    };
    internal static Plate ReadPlate(IApp app,Plate target) {
        var plate=PlateReader.Read(app,target.Document,target.Body,target.Placement,target.Instance);
        plate.Baseline=app.TransientBRep.Copy(target.Body);
        return plate;
    }
    public static List<Plate> Read(IApp app,Document root) {
        var plates=new List<Plate>();
        foreach(object item in root.SelectSet) {
            if(item is ClientFeature)continue;
            var pending=Find(root,item);
            if(pending.Count==0)throw new ArgumentException("请先选择板件实体或板面。");
            plates.AddRange(pending.Select(p=>ReadPlate(app,p)));
        }
        if(plates.Count==0) {
            if(root.DocumentType==DocumentTypeEnum.kPartDocumentObject) {
                var doc=(PartDocument)root;
                plates.AddRange(doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().Where(b=>b.IsSolid).Select(b=>PlateReader.Read(app,doc,b)));
            } else if(root.DocumentType!=DocumentTypeEnum.kAssemblyDocumentObject)
                throw new ArgumentException("请打开板件零件或部件文档。");
            else throw new ArgumentException("请先在部件中选择要加工的板件零件或子部件。");
        }
        plates=plates.DistinctBy(p=>Session.PlateKey(p)).ToList();
        if(plates.Count==0)throw new ArgumentException("未找到实心板件。");
        foreach(var p in plates) {
            p.Baseline=app.TransientBRep.Copy(p.Body);
        }
        return plates;
    }

    internal static IEnumerable<ComponentOccurrence> LeafOccurrences(AssemblyDocument assembly)=>
        assembly.ComponentDefinition.Occurrences.Cast<ComponentOccurrence>().SelectMany(LeafOccurrences);

    internal static IEnumerable<ComponentOccurrence> ObstacleOccurrences(AssemblyDocument assembly,IReadOnlyList<Plate> selected) {
        var active=ActiveOccurrence(assembly.ComponentDefinition);
        if(active!=null&&selected.Count>0) {
            // In-place editing ghosts the surrounding assembly. Its geometry is
            // outside the edit, even though the preview uses top-level coordinates.
            string path=InstanceKey(active);
            if(selected.All(p=>p.Instance==path||p.Instance.StartsWith(path+"/",StringComparison.Ordinal)))
                return LeafOccurrences(active);
        }
        return LeafOccurrences(assembly);
    }

    static IEnumerable<ComponentOccurrence> LeafOccurrences(ComponentOccurrence occurrence) {
        var kind=AvailableKind(occurrence);
        if(kind==DocumentTypeEnum.kPartDocumentObject) {
            yield return occurrence;
            yield break;
        }
        if(kind!=DocumentTypeEnum.kAssemblyDocumentObject)yield break;
        foreach(var child in Children(occurrence))
            foreach(var leaf in LeafOccurrences(child))yield return leaf;
    }

    static IEnumerable<ComponentOccurrence> AssemblyOccurrences(AssemblyDocument assembly,object entity,SurfaceBody? body) {
        var root=assembly.ComponentDefinition;
        if(Occurrence(entity) is {} containing) {
            var scoped=InRootContext(root,containing);
            return scoped==null?[]:LeafOccurrences(scoped);
        }
        if(entity is ComponentOccurrenceProxy or SurfaceBodyProxy or FaceProxy or EdgeProxy||body==null)return [];
        // In a part edited in place Inventor may return native faces and
        // bodies. The active occurrence identifies which instance was picked.
        var active=ActiveOccurrence(root);
        var leaves=active==null?LeafOccurrences(assembly):LeafOccurrences(active);
        return leaves.Where(o=>PartDefinition(o) is {} definition&&BodyMatches(body,definition)).Take(2).ToArray() switch {
            [var match]=>[match],
            _=>[]
        };
    }

    static ComponentOccurrence? InRootContext(AssemblyComponentDefinition root,ComponentOccurrence occurrence) {
        if(occurrence.ContextDefinition.Document is not Document context)return null;
        if(SameDocument(root.Document,context))return occurrence;
        var active=ActiveOccurrence(root);
        return active?.Definition is AssemblyComponentDefinition edited&&SameDocument(edited.Document,context)
            ?CreateOccurrenceProxy(active,occurrence):null;
    }

    static ComponentOccurrence? ActiveOccurrence(AssemblyComponentDefinition root) {
        try{return root.ActiveOccurrence;}
        catch(COMException){return null;}
    }

    static bool SameDocument(object? candidate,Document context)=>
        candidate is Document document&&document.InternalName==context.InternalName;

    static DocumentTypeEnum? AvailableKind(ComponentOccurrence occurrence) {
        try{return occurrence.Suppressed?null:occurrence.DefinitionDocumentType;}
        catch(COMException){return null;}
    }

    static PartComponentDefinition? PartDefinition(ComponentOccurrence occurrence) {
        try{return occurrence.Definition as PartComponentDefinition;}
        catch(COMException){return null;}
    }

    static ComponentOccurrence[]? ContextChildren(ComponentOccurrence parent) {
        try{return parent.SubOccurrences.Cast<ComponentOccurrence>().ToArray();}
        catch(COMException){return null;}
    }

    static IEnumerable<ComponentOccurrence> Children(ComponentOccurrence parent) {
        var scoped=ContextChildren(parent);
        if(scoped!=null)return scoped;
        // Some in-place edit/model states cannot enumerate a contextual branch.
        // Lift the native children of that definition into the parent context.
        try {
            if(parent.Definition is AssemblyComponentDefinition definition)
                return definition.Occurrences.Cast<ComponentOccurrence>()
                    .Where(child=>AvailableKind(child)!=null)
                    .Select(child=>CreateOccurrenceProxy(parent,child)).OfType<ComponentOccurrence>().ToArray();
        }catch(COMException) {}
        return [];
    }

    static ComponentOccurrence? CreateOccurrenceProxy(ComponentOccurrence parent,ComponentOccurrence child) {
        try {
            parent.CreateGeometryProxy(child,out var proxy);
            return proxy as ComponentOccurrence;
        }catch(COMException){return null;}
    }

    static ComponentOccurrence? FindChild(ComponentOccurrence parent,string name) {
        try {
            if(parent.Definition is AssemblyComponentDefinition definition&&
                FindNamed(definition.Occurrences,name) is {} child&&AvailableKind(child)!=null&&
                CreateOccurrenceProxy(parent,child) is {} scoped)return scoped;
        }catch(COMException) {}
        return ContextChildren(parent)?.SingleOrDefault(child=>child.Name==name);
    }

    static ComponentOccurrence? FindNamed(ComponentOccurrences occurrences,string name) {
        try{return occurrences.ItemByName[name];}
        catch(COMException){return null;}
        catch(ArgumentException){return null;} // Inventor returns E_INVALIDARG for a missing name.
    }

    internal static ComponentOccurrence? FindOccurrence(AssemblyDocument root,string instance,string documentId) {
        try {
            var names=instance.Split('/');
            var occurrence=FindNamed(root.ComponentDefinition.Occurrences,names[0]);
            for(int i=1;i<names.Length;i++) {
                if(occurrence==null||AvailableKind(occurrence)!=DocumentTypeEnum.kAssemblyDocumentObject)return null;
                occurrence=FindChild(occurrence,names[i]);
            }
            if(occurrence!=null&&AvailableKind(occurrence)==DocumentTypeEnum.kPartDocumentObject&&
                occurrence.Definition.Document is Document document&&document.InternalName==documentId)return occurrence;
        }catch(COMException) {}
        return null;
    }

    static bool BodyMatches(SurfaceBody body,PartComponentDefinition definition) {
        if(body.Parent is not PartComponentDefinition parent||((Document)parent.Document).InternalName!=((Document)definition.Document).InternalName)return false;
        return definition.SurfaceBodies.Cast<SurfaceBody>().Any(candidate=>candidate.Name==body.Name);
    }

    internal static string InstanceKey(ComponentOccurrence occurrence) {
        var path=occurrence.OccurrencePath;
        return path==null||path.Count<=1?occurrence.Name:string.Join("/",path.Cast<ComponentOccurrence>().Select(item=>item.Name));
    }

    // A contextual occurrence already supplies the placement in its assembly.
    internal static Matrix Placement(ComponentOccurrence occurrence)=>occurrence.Transformation.Copy();

    internal static object ProxyFor(ComponentOccurrence occurrence,SurfaceBody body) {
        occurrence.CreateGeometryProxy(body,out var proxy);
        return proxy;
    }
}
