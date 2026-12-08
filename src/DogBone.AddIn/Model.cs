using DogBone.Core;
using Inventor;
using IApp=Inventor.Application;
namespace DogBone.AddIn;

public class Options {
    public double Diameter {get;set;}=3;
    public double Extra {get;set;}=0.05;
    public double MinWall {get;set;}=0.5;
    public ReliefStyle Style {get;set;}
    public bool SideReverse {get;set;}
    public bool AutoSide {get;set;}
    public Dictionary<string,bool> SideOverrides {get;set;}=[];
    public bool SideFor(string id)=>SideOverrides.TryGetValue(id,out var reverse)?reverse:SideReverse;
    public int Count {get;set;}=3;
    public bool UseMaxSegmentLength {get;set;}
    public double MaxSegmentLength {get;set;}=30;
    public double Margin {get;set;}=6;
    public double Clearance {get;set;}=0.1;
    public bool WithDogBones {get;set;}=true;
    public bool Swap {get;set;}
    public JointKind Kind {get;set;}
    public HashSet<string> ExcludedJoints {get;set;}=[];
    // Stable key of the board used as the inserted/base board for automatic joints.
    // Older saved recipes deserialize this as null and fall back to the first board.
    public string? JointAnchorKey {get;set;}
    public HashSet<string> JointAnchorKeys {get;set;}=[];
    internal bool IsJointAnchor(string key)=>key==JointAnchorKey||JointAnchorKeys.Contains(key);
    internal Options ForNextBatch() {
        var next=(Options)MemberwiseClone();
        next.JointAnchorKey=null;
        next.JointAnchorKeys=[];
        next.ExcludedJoints=[];
        next.SideOverrides=[];
        next.SplitTabSeams=true;
        next.ObliqueEnds=true;
        next.WholeTabSeam=true;
        return next;
    }
    internal bool SplitTabSeams {get;set;}=true;
    internal bool ObliqueEnds {get;set;}=true;
    internal bool WholeTabSeam {get;set;}=true;
    internal bool UseWholeTabSeam=>Kind==JointKind.Tabs&&WholeTabSeam;
}
public class Plate {
    public required PartDocument Document {get;init;}
    public required SurfaceBody Body {get;set;}
    public required string BodyName {get;init;}
    public required string InputFingerprint {get;set;}
    public required Frame Frame {get;init;}
    public double Bottom {get;init;}
    public double Top {get;init;}
    public double Thickness=>Top-Bottom;
    public string Id=>Document.InternalName+"/"+BodyName;
    public Matrix? Placement {get;init;}
    public string Instance {get;init;}="";
    public SurfaceBody? Baseline {get;set;}
    public required string BaselineSnapshot {get;init;}
    public SurfaceBody? PreviewBody {get;set;}
    internal bool NeedsReading {get;init;}
}
public record Candidate(string Id,Plate Plate,Corner Corner,Relief? Relief,string? Invalid=null) {
    public V3 World=>Plate.Frame.World(Corner.Point,Plate.Top);
    public Relief? Attempted {get;init;}
    public Relief PreviewRelief(Options options)=>Relief??Attempted??Geometry.ReliefShape(Corner,options.Diameter,options.Extra,options.Style,options.SideFor(Id));
}
public record RectCut(Plate Plate,bool Join,V2[] Points) {
    public string ConnectionId {get;init;}="";
    public string JointId {get;init;}="";
    internal BlockedShoulder? Shoulder {get;init;}
    // An angled tongue has a nominal mating footprint, but only missing stock beyond its end needs adding.
    internal V2[]? Addition {get;init;}
    internal V2? PreferredReliefAxis {get;init;}
    internal bool OpenEndTab {get;init;}
    internal bool InsertEndTrim {get;init;}
}
internal record BlockedShoulder(string Receiver,string Blocker,int EndEdge,V2 ThroughBlocker,V2 IntoInsert);
internal record ThirdPlateCheckFailure(Plate First,Plate Second,Plate Blocker,string Message);
public class Plan {
    public List<RectCut> Rectangles {get;set;}=[];
    public List<RectCut> JointPreviews {get;set;}=[];
    public List<Candidate> Candidates {get;set;}=[];
    public List<string> Notes {get;set;}=[];
    internal List<string> InterferenceFailures {get;}=[];
    internal List<ThirdPlateCheckFailure> FailedThirdPlateChecks {get;}=[];
    internal List<StockRepair> RepairChoices {get;}=[];
    internal List<StockRepair> StockRemovals {get;}=[];
}
