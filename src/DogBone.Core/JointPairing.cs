namespace DogBone.Core;

public static class JointPairing {
    public static List<(int Anchor,int Other)> AnchorPairs(int count,int anchorIndex)=>AnchorPairs(count,[anchorIndex]);

    public static List<(int Anchor,int Other)> AnchorPairs(int count,IEnumerable<int> anchorIndices) {
        var anchors=anchorIndices.ToHashSet();
        if(count<0||anchors.Any(index=>index<0||index>=count))
            throw new ArgumentOutOfRangeException();
        var inserts=Enumerable.Range(0,count).Where(index=>!anchors.Contains(index)).ToArray();
        return anchors.Order().SelectMany(anchor=>inserts.Select(insert=>(anchor,insert))).ToList();
    }
}
