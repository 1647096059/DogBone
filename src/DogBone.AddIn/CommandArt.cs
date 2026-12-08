using System.Drawing;
using System.Drawing.Drawing2D;
namespace DogBone.AddIn;

public enum CommandSymbol { Relief, Tabs, Fingers, Edit }

// Shared CAD drawings for the ribbon, hover help and parameter dialog.
public static class CommandArt {
    public static readonly Color Blue=Color.FromArgb(54,123,178),Ink=Color.FromArgb(58,70,82),Orange=Color.FromArgb(201,135,62);
    static readonly Dictionary<(CommandSymbol,int),Bitmap> icons=[];
    public static Bitmap Icon(CommandSymbol symbol,int size) {
        if(icons.TryGetValue((symbol,size),out var cached))return cached;
        var bmp=new Bitmap(size,size);using var g=Graphics.FromImage(bmp);
        g.Clear(Color.FromArgb(240,240,240));g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(size/64f,size/64f);
        Draw(g,symbol);icons[(symbol,size)]=bmp;return bmp;
    }
    public static Bitmap Diagram(CommandSymbol symbol) {
        var bmp=new Bitmap(144,112);using var g=Graphics.FromImage(bmp);
        g.Clear(Color.White);g.SmoothingMode=SmoothingMode.AntiAlias;g.TranslateTransform(16,0);g.ScaleTransform(1.75f,1.75f);Draw(g,symbol);return bmp;
    }
    public static Bitmap ReliefOption(DogBone.Core.ReliefStyle style,bool reverse=false) {
        var bmp=new Bitmap(28,28);using var g=Graphics.FromImage(bmp);g.Clear(Color.Transparent);g.SmoothingMode=SmoothingMode.AntiAlias;
        using var fill=new SolidBrush(Color.FromArgb(239,211,166));using var edge=new Pen(Ink,1);using var accent=new Pen(Blue,1.4f);
        PointF[] outline=[new(3,3),new(25,3),new(25,10),new(12,10),new(12,25),new(3,25)];g.FillPolygon(fill,outline);g.DrawPolygon(edge,outline);
        float x=style==DogBone.Core.ReliefStyle.Bisector?10:reverse?12:8,y=style==DogBone.Core.ReliefStyle.Bisector?8:reverse?6:10;
        g.FillEllipse(Brushes.White,x-4,y-4,8,8);g.DrawEllipse(accent,x-4,y-4,8,8);return bmp;
    }
    static void Draw(Graphics g,CommandSymbol symbol) {
        using var edge=new Pen(Ink,1.5f){LineJoin=LineJoin.Round};
        using var blue=new SolidBrush(Color.FromArgb(168,205,233));using var amber=new SolidBrush(Color.FromArgb(239,211,166));
        using var side=new SolidBrush(Color.FromArgb(117,162,195));using var accent=new Pen(Blue,2);
        void Poly(Brush fill,params PointF[] points){g.FillPolygon(fill,points);g.DrawPolygon(edge,points);}
        if(symbol==CommandSymbol.Relief) {
            Poly(side,new(7,20),new(54,20),new(54,54),new(7,54));
            Poly(blue,new(7,14),new(54,14),new(54,48),new(7,48));
            g.FillRectangle(Brushes.White,22,25,18,14);g.DrawRectangle(edge,22,25,18,14);
            foreach(var p in new PointF[]{new(22,25),new(40,25),new(22,39),new(40,39)}) {g.FillEllipse(Brushes.White,p.X-3,p.Y-3,6,6);g.DrawEllipse(accent,p.X-3,p.Y-3,6,6);}
            using var cutter=new Pen(Orange,2);g.DrawLine(cutter,46,4,46,18);g.DrawEllipse(cutter,42,15,8,4);
        }else if(symbol==CommandSymbol.Tabs) {
            Poly(amber,new(36,10),new(57,10),new(57,53),new(36,53));
            foreach(int y in new[]{19,38}){g.FillRectangle(Brushes.White,42,y,7,7);g.DrawRectangle(edge,42,y,7,7);}
            Poly(blue,new(6,16),new(24,16),new(24,20),new(34,20),new(34,27),new(24,27),new(24,39),new(34,39),new(34,46),new(24,46),new(24,51),new(6,51));
            using var arrow=new Pen(Blue,1.5f){EndCap=LineCap.ArrowAnchor};g.DrawLine(arrow,26,9,37,9);
        }else if(symbol==CommandSymbol.Fingers) {
            Poly(blue,new(6,9),new(35,9),new(35,18),new(25,18),new(25,27),new(35,27),new(35,36),new(25,36),new(25,45),new(35,45),new(35,54),new(6,54));
            Poly(amber,new(39,9),new(57,9),new(57,54),new(39,54),new(39,45),new(29,45),new(29,36),new(39,36),new(39,27),new(29,27),new(29,18),new(39,18));
        }else {
            Poly(blue,new(9,11),new(45,11),new(45,52),new(9,52));
            g.DrawLines(edge,new PointF[]{new(17,20),new(21,20),new(21,39),new(27,39)});
            g.FillRectangle(Brushes.White,25,17,12,7);g.DrawRectangle(edge,25,17,12,7);
            g.FillRectangle(Brushes.White,25,35,12,7);g.DrawRectangle(edge,25,35,12,7);
            Poly(amber,new(30,48),new(49,22),new(56,27),new(37,53),new(28,57));
            g.DrawLine(edge,31,48,37,53);
        }
    }
    public static object Picture(Image image)=>PictureHost.Convert(image);
    sealed class PictureHost:AxHost {
        PictureHost():base(""){}
        public static object Convert(Image image)=>GetIPictureDispFromPicture(image);
    }
}
