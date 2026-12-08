using System.Globalization;
using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

public static class ManualPicking {
    public static Candidate? Try(Session session,object? entity,V3 worldClick) {
        if(entity==null||Targets.NativeEdge(entity) is not {} edge)return null;
        var targets=Targets.Find(session.Root,entity);
        if(targets.Count!=1)return null;
        string key=Session.PlateKey(targets[0]);
        Candidate? uncertain=null;
        foreach(var p in session.Plates) {
            if(Session.PlateKey(p)!=key)continue;
            var click=Coordinates.Local(session.App,p,worldClick);
            var vertices=new[]{edge.StartVertex,edge.StopVertex}.Where(v=>v!=null).OrderBy(v=>(Coordinates.Mm(v.Point)-click).Length);
            foreach(var vertex in vertices) {
                var point=p.Frame.Project(Coordinates.Mm(vertex.Point));
                var rays=new List<V2>();
                foreach(Edge other in vertex.Edges) {
                    if(other.GeometryType!=CurveTypeEnum.kLineSegmentCurve)continue;
                    var a=p.Frame.Project(Coordinates.Mm(other.StartVertex.Point))-point;
                    var b=p.Frame.Project(Coordinates.Mm(other.StopVertex.Point))-point;
                    var ray=a.Length>b.Length?a:b;if(ray.Length>0.1)rays.Add(ray);
                }
                // A thickness edge can supply both planar rays at either endpoint.
                for(int i=0;i<rays.Count;i++)for(int j=i+1;j<rays.Count;j++) {
                    var a=rays[i];var b=rays[j];if(Math.Abs(a.Unit.Dot(b.Unit))>1e-4)continue;
                    var bis=(a.Unit+b.Unit).Unit;double d=Math.Min(0.1,Math.Min(a.Length,b.Length)*0.1);
                    var stock=p.PreviewBody??p.Baseline??p.Body;double z=(p.Bottom+p.Top)/2;
                    bool? opening=Coordinates.InsideOrUnknown(stock,p.Frame.World(point+bis*d,z));
                    bool? root=Coordinates.InsideOrUnknown(stock,p.Frame.World(point-bis*d,z));
                    if(opening==true||root==false)continue;
                    var c=new Corner(point,a.Unit,b.Unit,a.Length,b.Length);
                    if(opening==null||root==null) {
                        uncertain??=PlateReader.Validate(p,c,session.Options,d);
                        continue;
                    }
                    return PlateReader.Validate(p,c,session.Options);
                }
            }
        }
        return uncertain;
    }
}
