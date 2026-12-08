using System.Runtime.InteropServices;
using Inventor;
using IApp=Inventor.Application;

namespace DogBone.AddIn;

internal record StockRepair(string Keep,string Remove,string Partner,string Fingerprint,double OutsideMm3) {
    internal static StockRepair? Identify(IApp app,Plate keep,Plate partner,SurfaceBody other) {
        if(keep.Placement!=null||partner.Placement!=null||other.Parent is not PartComponentDefinition parent||
            ((Document)parent.Document).InternalName!=keep.Document.InternalName)return null;
        try {
            var stock=keep.Baseline??keep.Body;
            if(other.FaceShells.Cast<FaceShell>().Count(s=>!s.IsVoid)!=1)return null;
            var overlap=app.TransientBRep.Copy(stock);
            app.TransientBRep.DoBoolean(overlap,app.TransientBRep.Copy(other),BooleanTypeEnum.kBooleanTypeIntersect);
            if(overlap.Faces.Count==0)return null;
            double shared=overlap.Volume[1e-6],candidate=other.Volume[1e-6];
            // Local contact alone cannot establish that a whole body is redundant.
            if(shared<candidate*0.99||shared<stock.Volume[1e-6]*0.95||shared<=0)return null;
            return new(keep.BodyName,other.Name,partner.BodyName,History.Fingerprint(other),Math.Max(0,candidate-shared)*1000);
        }catch(COMException){return null;}
    }

    internal SurfaceBody Validate(PartDocument doc) {
        var body=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().SingleOrDefault(b=>b.Name==Remove);
        if(body==null||body.Faces.Count==0||History.Fingerprint(body)!=Fingerprint)
            throw new ArgumentException("重叠实体已改变，请恢复自动识别并重新预览："+Remove);
        return body;
    }
    internal void Apply(PartDocument doc) {
        var body=Validate(doc);
        var lump=body.FaceShells.Cast<FaceShell>().Single(s=>!s.IsVoid);
        var feature=doc.ComponentDefinition.Features.DeleteFaceFeatures.Add(lump,false);
        feature.Name=$"移除重叠板 · {Remove}（保留{Keep}） · {feature.Name}";
        doc.Update();
        var remaining=doc.ComponentDefinition.SurfaceBodies.Cast<SurfaceBody>().FirstOrDefault(b=>b.Name==Remove);
        if(feature.HealthStatus!=HealthStatusEnum.kUpToDateHealth||(remaining!=null&&remaining.Faces.Count>0))
            throw new InvalidOperationException("移除重叠实体失败："+Remove);
    }
}

internal sealed class StockRepairException(string message,StockRepair repair):ArgumentException(message) {
    internal StockRepair Repair {get;}=repair;
}
