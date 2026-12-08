using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

// Generate commands append from current geometry; only explicit edit restores a saved batch.
public static class CommandSessions {
    public static Session Open(IApp app,Document root,bool joints,JointKind kind) {
        if(root.DocumentType is not (DocumentTypeEnum.kPartDocumentObject or DocumentTypeEnum.kAssemblyDocumentObject))
            throw new ArgumentException("请打开板件零件或部件文档。");
        List<Plate> plates=joints?[]:root.SelectSet.Cast<object>().Where(e=>e is not ClientFeature).ToList()
            .SelectMany(e=>Targets.Find(root,e)).DistinctBy(p=>(p.Id,p.Instance)).ToList();
        var session=new Session{App=app,Root=root,Plates=plates,Joints=joints,RequiresJointRoles=joints};
        session.Options.Margin=0;session.Options.Diameter=2;
        session.Options.Kind=kind;session.Options.AutoSide=true;
        if(joints)session.Options.Style=ReliefStyle.SideSemicircle;
        return session;
    }
    internal static Session NextBatch(Session previous)=>new() {
        App=previous.App,Root=previous.Root,Joints=previous.Joints,Plates=[],
        RequiresJointRoles=previous.Joints,Options=previous.Options.ForNextBatch()
    };
    public static Session Edit(IApp app,Document root) {
        var session=Resolve(app,root);
        if(session.Editing.Count==0)throw new ArgumentException("未找到可编辑的连接。请选择已加工的板件或模型树中的插件节点。");
        if(session.Notice.Length==0)session.Notice="已载入原操作和整批板件。修改参数后生成，替换原节点。";
        return session;
    }
    static Session Resolve(IApp app,Document root) {
        var selected=root.SelectSet.Cast<object>().OfType<ClientFeature>().FirstOrDefault(History.Ours);
        if(selected!=null)return History.Edit(app,root,selected);
        var plates=Targets.Read(app,root);
        var nodes=plates.SelectMany(p=>p.Document.ComponentDefinition.Features.ClientFeatures.Cast<ClientFeature>()
            .Where(f=>History.Ours(f)&&History.Read(f).Plates.Any(s=>s.BodyName==p.BodyName)))
            .DistinctBy(f=>History.Read(f).Batch).ToList();
        if(nodes.Count==0)return new(){App=app,Root=root,Plates=plates};
        if(nodes.Count>1)throw new ArgumentException("所选板件属于多个独立操作。请选择其中一组板件，或双击要修改的插件节点。");
        var edit=History.Edit(app,root,nodes[0]);
        if(plates.Any(p=>!edit.Plates.Any(e=>e.Id==p.Id)))
            throw new ArgumentException("选择中同时包含已加工和未加工板件。请只选择原连接的板件进行编辑，或单独选择新板件。");
        return edit;
    }
}
