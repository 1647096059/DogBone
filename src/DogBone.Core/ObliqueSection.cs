namespace DogBone.Core;

// Cross section perpendicular to the line where the two plate midplanes meet. All dimensions are mm.
public sealed class ObliqueSection {
    public V3 Origin {get;}
    public V3 Along {get;}
    public V3 NormalA {get;}
    public V3 AcrossA {get;}
    public V3 AcrossB {get;}
    public double Sine {get;}
    readonly double cosine,thicknessA,thicknessB;
    public double NormalAngleDegrees=>Math.Atan2(Sine,cosine)*180/Math.PI;
    public double HalfA=>(thicknessB+Math.Abs(cosine)*thicknessA)/(2*Sine);
    public double HalfB=>(thicknessA+Math.Abs(cosine)*thicknessB)/(2*Sine);

    public ObliqueSection(V3 pointA,V3 normalA,double thicknessA,V3 pointB,V3 normalB,double thicknessB) {
        NormalA=normalA.Unit;
        var nB=normalB.Unit;
        var cross=NormalA.Cross(nB);
        Sine=cross.Length;cosine=NormalA.Dot(nB);
        if(Sine<1e-6||!(thicknessA>0&&thicknessB>0))throw new ArgumentException("需要两块有厚度且板面相交的板件。");
        this.thicknessA=thicknessA;this.thicknessB=thicknessB;
        var along=cross.Unit;
        double sign=Math.Abs(along.X)>Math.Abs(along.Y)?along.X:along.Y;
        if(Math.Abs(along.Z)>Math.Abs(sign))sign=along.Z;
        Along=sign<0?along*-1:along;
        AcrossA=(nB-NormalA*cosine)*(1/Sine);
        AcrossB=(NormalA-nB*cosine)*(1/Sine);
        var center=pointA+AcrossA*((pointB-pointA).Dot(nB)/Sine);
        Origin=center-Along*center.Dot(Along);
    }

    // Intersect both thickness bands and both square end faces. The result may collapse
    // to a point in this section, which represents a finite edge of contact in 3D.
    public V3? ContactPoint(double endA,int rootA,double endB,int rootB) {
        V2 At(double da,double db)=>new((db-cosine*da)/Sine,da);
        double a=thicknessA/2,b=thicknessB/2;
        var polygon=new List<V2>{At(-a,-b),At(-a,b),At(a,b),At(a,-b)};
        polygon=Clip(polygon,p=>rootA*(p.X-endA));
        polygon=Clip(polygon,p=>rootB*(Sine*p.Y-cosine*p.X-endB));
        if(polygon.Count==0)return null;
        var inside=polygon.Aggregate(default(V2),(sum,p)=>sum+p)*(1.0/polygon.Count);
        return Origin+AcrossA*inside.X+NormalA*inside.Y;
    }
    static List<V2> Clip(List<V2> points,Func<V2,double> signedDistance) {
        var result=new List<V2>();
        if(points.Count==0)return result;
        var prev=points[^1];double p=signedDistance(prev);
        foreach(var next in points) {
            double q=signedDistance(next);
            if((p< -1e-7)!=(q< -1e-7))
                result.Add(prev+(next-prev)*Math.Clamp(p/(p-q),0,1));
            if(q>=-1e-7)result.Add(next);
            prev=next;p=q;
        }
        return result;
    }
}
