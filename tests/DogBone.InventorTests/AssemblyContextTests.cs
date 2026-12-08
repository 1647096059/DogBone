using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using DogBone.AddIn;
using Inventor;

internal static class AssemblyContextTests {
    public static int Run() {
        try {
            var fixture=new AssemblyFixture();
            Check(Targets.FindOccurrence(fixture.Root,"Sub:1/Board:1","board")==fixture.Leaf,
                "Targeted lookup did not resolve the leaf in its parent context");
            Check(Targets.FindOccurrence(fixture.Root,"Sub:1/Board:1","other")==null,
                "A replaced document was accepted");
            Check(Targets.FindOccurrence(fixture.Root,"Suppressed:1/Board:1","board")==null,
                "A suppressed ancestor was accepted");
            Check(Targets.FindOccurrence(fixture.Root,"Sub:1/Renamed:1","board")==null,
                "An invalid Inventor item name was accepted");
            Check(fixture.BrokenReads==0,"Target validation inspected an unrelated branch");
            Console.WriteLine("PASS Target validation follows the full path and skips unrelated branches");

            int previousContextReads=fixture.ContextReads;
            var leaves=Targets.LeafOccurrences(fixture.Root).ToArray();
            Check(leaves.SequenceEqual([fixture.Leaf,fixture.Direct]),"The broken branch discarded usable parts");
            Check(fixture.BrokenReads==1&&fixture.ContextReads==previousContextReads+1,"Unavailable branch handling was not exercised");
            Console.WriteLine("PASS Obstacle enumeration survives suppressed branches and restores children when SubOccurrences fails");

            var local=Targets.Find(fixture.Root,fixture.LocalFace).Single();
            Check(local.Instance=="Sub:1/Board:1"&&local.Placement==fixture.RootPlacement,
                "In-place selection lost its parent placement or used the local occurrence");
            Check(Targets.ProxyFor(fixture.Leaf,local.Body)==fixture.BodyInRoot,
                "Highlighting the leaf did not use its root context");
            Check(Targets.Find(fixture.Root,new object()).Count==0,"An unrelated entity selected board geometry");
            Console.WriteLine("PASS In-place subassembly selection and highlight use the contextual leaf");

            Check(Targets.ObstacleOccurrences(fixture.Root,[local]).SequenceEqual([fixture.Leaf]),
                "In-place preview copied contextual obstacles from the surrounding assembly");
            fixture.Active=null;
            Check(Targets.ObstacleOccurrences(fixture.Root,[local]).SequenceEqual(leaves),
                "Top-level preview discarded a real neighbor");
            Console.WriteLine("PASS In-place preview scans the edit subtree and top-level preview scans the assembly");

            fixture.Active=fixture.Direct;
            var inPlace=Targets.Find(fixture.Root,fixture.Body).Single();
            Check(inPlace.Instance=="Board:2"&&inPlace.Placement==fixture.DirectPlacement,
                "A native face/body pick matched a different instance of the edited part");
            fixture.Active=null;
            Check(Targets.Find(fixture.Root,fixture.Body).Count==0,"A native body pick was ambiguous");
            Console.WriteLine("PASS In-place part selection resolves the active instance even with a shared source");
            return 0;
        }catch(Exception e){Console.WriteLine("FAIL "+e);return 1;}
    }

    static void Check(bool condition,string reason) {
        if(!condition)throw new InvalidOperationException(reason);
    }

    static T Mock<T>(Func<string,object?[],object?> handler) where T:class {
        var value=DispatchProxy.Create<T,AssemblyContextProxy>();
        ((AssemblyContextProxy)(object)value).Handler=handler;
        return value;
    }
    static ComponentOccurrencesEnumerator Path(params ComponentOccurrence[] items)=>Mock<ComponentOccurrencesEnumerator>((name,args)=>name switch {
        "get_Count"=>items.Length,
        "GetEnumerator"=>((IEnumerable)items).GetEnumerator(),
        _=>throw new NotSupportedException(name)
    });
    static ComponentOccurrences Occurrences(params ComponentOccurrence[] items)=>Mock<ComponentOccurrences>((name,args)=>name switch {
        "get_ItemByName"=>items.SingleOrDefault(item=>item.Name==(string)args[0]!)??throw new ArgumentException("Object name missing"),
        "GetEnumerator"=>((IEnumerable)items).GetEnumerator(),
        _=>throw new NotSupportedException(name)
    });
    static Matrix Placement() {
        Matrix? matrix=null;
        matrix=Mock<Matrix>((name,args)=>name=="Copy"?matrix:throw new NotSupportedException(name));
        return matrix;
    }
    static COMException Unavailable()=>new("Unavailable occurrence branch",unchecked((int)0x80004005));

    sealed class AssemblyFixture {
        public TestAssemblyDocument Root {get;}
        public ComponentOccurrence Leaf {get;}
        public ComponentOccurrence Direct {get;}
        public ComponentOccurrence? Active {get;set;}
        public FaceProxy LocalFace {get;}
        public SurfaceBody Body {get;}
        public object BodyInRoot {get;}=new();
        public Matrix RootPlacement {get;}=Placement();
        public Matrix DirectPlacement {get;}=Placement();
        public int BrokenReads {get;private set;}
        public int ContextReads {get;private set;}

        internal AssemblyFixture() {
            TestAssemblyDefinition rootDefinition=null!,subDefinition=null!;
            TestPartDefinition partDefinition=null!;
            ComponentOccurrence subOccurrence=null!;
            ComponentOccurrences topItems=null!,subItems=null!;
            var sub=Mock<TestAssemblyDocument>((name,args)=>name=="get_InternalName"?"sub":throw new NotSupportedException(name));
            var part=Mock<TestPartDocument>((name,args)=>name=="get_InternalName"?"board":throw new NotSupportedException(name));
            Root=Mock<TestAssemblyDocument>((name,args)=>name switch {
                "get_InternalName"=>"root",
                "get_DocumentType"=>DocumentTypeEnum.kAssemblyDocumentObject,
                "get_ComponentDefinition"=>rootDefinition,
                _=>throw new NotSupportedException(name)
            });
            rootDefinition=Mock<TestAssemblyDefinition>((name,args)=>name switch {
                "get_Document"=>Root,
                "get_Occurrences"=>topItems,
                "get_ActiveOccurrence"=>Active,
                _=>throw new NotSupportedException(name)
            });
            subDefinition=Mock<TestAssemblyDefinition>((name,args)=>name switch {
                "get_Document"=>sub,
                "get_Occurrences"=>subItems,
                _=>throw new NotSupportedException(name)
            });
            Body=Mock<SurfaceBody>((name,args)=>name switch {
                "get_Name"=>"Sheet",
                "get_Parent"=>partDefinition,
                "get_IsSolid"=>true,
                _=>throw new NotSupportedException(name)
            });
            var stock=Mock<SurfaceBodies>((name,args)=>name=="GetEnumerator"?
                new SurfaceBody[]{Body}.GetEnumerator():throw new NotSupportedException(name));
            partDefinition=Mock<TestPartDefinition>((name,args)=>name switch {
                "get_Document"=>part,
                "get_SurfaceBodies"=>stock,
                _=>throw new NotSupportedException(name)
            });
            ComponentOccurrence NewPart(string displayName,TestAssemblyDefinition context,Matrix matrix,bool nested) {
                ComponentOccurrence? instance=null;
                instance=Mock<ComponentOccurrence>((name,args)=>name switch {
                    "get_Name"=>displayName,
                    "get_Suppressed"=>false,
                    "get_DefinitionDocumentType"=>DocumentTypeEnum.kPartDocumentObject,
                    "get_Definition"=>partDefinition,
                    "get_ContextDefinition"=>context,
                    "get_OccurrencePath"=>nested?Path(subOccurrence,instance!):Path(instance!),
                    "get_Transformation"=>matrix,
                    "CreateGeometryProxy"=>Proxy(args,BodyInRoot),
                    _=>throw new NotSupportedException(name)
                });
                return instance;
            }
            var nativeLeaf=NewPart("Board:1",subDefinition,Placement(),false);
            Leaf=NewPart("Board:1",rootDefinition,RootPlacement,true);
            Direct=NewPart("Board:2",rootDefinition,DirectPlacement,false);
            subOccurrence=Mock<ComponentOccurrence>((name,args)=>{
                if(name=="get_SubOccurrences"){ContextReads++;throw Unavailable();}
                return name switch {
                    "get_Name"=>"Sub:1",
                    "get_Suppressed"=>false,
                    "get_DefinitionDocumentType"=>DocumentTypeEnum.kAssemblyDocumentObject,
                    "get_Definition"=>subDefinition,
                    "get_OccurrencePath"=>Path(subOccurrence),
                    "CreateGeometryProxy"=>ReferenceEquals(args[0],nativeLeaf)?Proxy(args,Leaf):throw Unavailable(),
                    _=>throw new NotSupportedException(name)
                };
            });
            var broken=Mock<ComponentOccurrence>((name,args)=>{
                if(name=="get_SubOccurrences"){BrokenReads++;throw Unavailable();}
                return name switch {
                    "get_Name"=>"Unavailable:1",
                    "get_Suppressed"=>false,
                    "get_DefinitionDocumentType"=>DocumentTypeEnum.kAssemblyDocumentObject,
                    "get_Definition"=>throw Unavailable(),
                    _=>throw new NotSupportedException(name)
                };
            });
            var suppressed=Mock<ComponentOccurrence>((name,args)=>name switch {
                "get_Name"=>"Suppressed:1",
                "get_Suppressed"=>true,
                _=>throw new InvalidOperationException("A suppressed occurrence was accessed: "+name)
            });
            var face=Mock<Face>((name,args)=>name=="get_SurfaceBody"?Body:throw new NotSupportedException(name));
            LocalFace=Mock<FaceProxy>((name,args)=>name switch {
                "get_NativeObject"=>face,
                "get_ContainingOccurrence"=>nativeLeaf,
                _=>throw new NotSupportedException(name)
            });
            topItems=Occurrences(broken,suppressed,subOccurrence,Direct);
            subItems=Occurrences(nativeLeaf);
            Active=subOccurrence;
        }

        static object? Proxy(object?[] args,object target) {
            args[1]=target;
            return null;
        }
    }
}

public interface TestAssemblyDocument:AssemblyDocument,Document {}
public interface TestPartDocument:PartDocument,Document {}
public interface TestAssemblyDefinition:AssemblyComponentDefinition,ComponentDefinition {}
public interface TestPartDefinition:PartComponentDefinition,ComponentDefinition {}

public class AssemblyContextProxy:DispatchProxy {
    internal Func<string,object?[],object?> Handler {get;set;}=null!;
    protected override object? Invoke(MethodInfo? method,object?[]? args)=>Handler(method!.Name,args??[]);
}
