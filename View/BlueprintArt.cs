using System.Globalization;
using System.Windows.Media.Imaging;
using System.Windows.Input;
namespace KismetStudio;

public static class BlueprintArt
{
    static readonly Dictionary<string,Brush> brushes=[];
    public static Brush Ink(string hex){
        if(!brushes.TryGetValue(hex,out var b)){
            b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));b.Freeze();brushes.Add(hex,b);
        }return b;
    }
    public static string ColorFor(string type)=>type.Split(' ','[','<')[0] switch {
        "Exec"=>"#E4E4E4", "Bool"=>"#CF8584", "Byte" or "Enum"=>"#8BBDAF", "Int" or "Int64" or "Number"=>"#87B9BB",
        "Float" or "Double" or "Real"=>"#ABBF86", "Name"=>"#B9A3C8", "String"=>"#C38DAE", "Text"=>"#D8A5AB",
        "Class" or "SoftClass"=>"#A6A2CE", "Object" or "Interface" or "SoftObject"=>"#85ADC8", "Map"=>"#B4A6CB", "Struct"=>"#96B1BF", "Delegate"=>"#C9807D",_=>"#B8B8B8"};
    static readonly FontFamily family=new(new Uri("pack://application:,,,/"),"./Fonts/#Inter, ./Fonts/#MiSans, MiSans, PingFang SC, Microsoft YaHei UI");
    static readonly Typeface normal=new(family,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal);
    static readonly Typeface bold=new(family,FontStyles.Normal,FontWeights.SemiBold,FontStretches.Normal);
    public static void Text(DrawingContext d,string s,double x,double y,double size,string color,double max=600,bool strong=false,bool right=false){
        if(s==""||max<=2)return;
        var f=new FormattedText(s.Replace('\n',' '),CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,strong?bold:normal,size,Ink(color),1){MaxTextWidth=max,MaxLineCount=1,Trimming=TextTrimming.CharacterEllipsis};
        d.DrawText(f,new(right?x-Math.Min(max,f.Width):x,y-f.Height/2));
    }
    static void Glyph(DrawingContext d,Point p,Pin pin,bool linked){
        var brush=Ink(ColorFor(pin.Type));var pen=new Pen(brush,1.5);
        d.PushTransform(new TranslateTransform(p.X,p.Y));
        if(pin.Type=="Exec")d.DrawGeometry(linked?brush:Ink("#242424"),pen,Geometry.Parse("M-5,-6 H0 L6,0 L0,6 H-5Z"));
        else if(pin.Type.EndsWith("[]")||pin.Type.StartsWith("Map")){
            for(int x=-1;x<=1;x++)for(int y=-1;y<=1;y++)d.DrawRectangle(brush,null,new Rect(4*x-1.5,4*y-1.5,3,3));
        }else if(pin.Ref)d.DrawGeometry(linked?brush:Ink("#242424"),pen,Geometry.Parse("M-6,0 L0,-6 6,0 0,6Z"));
        else d.DrawEllipse(linked?brush:Ink("#242424"),pen,new(0,0),4.8,4.8);
        d.Pop();
    }
    static void Icon(DrawingContext dc,string kind){
        string path=kind switch{
            "Event"=>"M11 1L4 10H9L7 17L16 7H11Z",
            "Entry"=>"M2 9H14M9 4L14 9L9 14M16 2V16",
            "Return"=>"M15 3V9Q15 12 12 12H3M7 8L3 12L7 16",
            "SwitchEnum"=>"M1 9H6M6 9V3H16M6 9H16M6 9V15H16M14 1L16 3L14 5M14 7L16 9L14 11M14 13L16 15L14 17",
            "Branch"=>"M1 9H6L11 4H17M6 9L11 14H17M14 1L17 4L14 7M14 11L17 14L14 17",
            "Loop"=>"M16 7A7 7 0 1 0 16 12M16 2V7H11",
            "Sequence"=>"M2 4H16M2 9H12M2 14H8",
            "Cast"=>"M2 5H12L9 2M16 13H6L9 16",
            "MakeStruct"=>"M2 5L9 1L16 5V13L9 17L2 13ZM2 5L9 9L16 5M9 9V17",
            "Select"=>"M2 3H6L12 9H16M2 15H6L12 9M13 6L16 9L13 12",
            "Latent"=>"M9 2A7 7 0 1 1 8.99 2M9 5V9L12 11",
            "Set"=>"M3 14L4 10L13 1L17 5L8 14L3 15ZM11 3L15 7",
            "Get"=>"M2 3H16V15H2ZM5 7H13M5 11H9",
            _=>"M6 2L2 9L6 16M12 2L16 9L12 16"};
        dc.PushTransform(new TranslateTransform(15,11));
        dc.DrawGeometry(null,new Pen(Ink(kind is "Event" or "Entry"?"#D9AC70":"#B7B7B7"),1.5){LineJoin=PenLineJoin.Round,StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},Geometry.Parse(path));dc.Pop();
    }
    static void LiteralBox(DrawingContext dc,string value,double x,double y,double w){
        if(w<16)return;
        dc.DrawRoundedRectangle(Ink("#1B1B1B"),new Pen(Ink("#515151"),1),new Rect(x,y-12,w,24),5,5);
        Text(dc,value,x+8,y,12,"#E1E1E1",w-12);
    }
    static void DrawLinearColor(DrawingContext dc,Node node,ISet<string> connected){
        Span<float> rgba=stackalloc float[4];
        for(int i=0;i<4;i++){
            var pin=node.Inputs[i];
            if(connected.Contains(pin.Id)||!float.TryParse(pin.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out float channel)||!float.IsFinite(channel))return;
            rgba[i]=Math.Clamp(channel,0f,1f);
        }
        // WPF converts linear scRGB to the display space. Only the preview is clamped.
        var brush=new SolidColorBrush(Color.FromScRgb(rgba[3],rgba[0],rgba[1],rgba[2]));
        var area=new Rect(node.Width-96,80,64,72);
        dc.PushClip(new RectangleGeometry(area,4,4));
        if(rgba[3]<1)for(int row=0;row<9;row++)for(int col=0;col<8;col++)
            dc.DrawRectangle(Ink((row+col)%2==0?"#707070":"#494949"),null,new Rect(area.X+col*8,area.Y+row*8,8,8));
        dc.DrawRectangle(brush,null,area);dc.Pop();
        dc.DrawRoundedRectangle(null,new Pen(Ink("#525252"),1),area,4,4);
    }
    public static void DrawNode(DrawingContext d,Node n,ISet<string> connected){
        double w=n.Width,h=n.Height;const double r=14;
        Rect outer=new(.5,.5,w-1,h-1);
        d.DrawRoundedRectangle(Ink("#41000000"),null,new Rect(0,3,w,h),r,r);
        d.DrawRoundedRectangle(Ink("#292929"),new Pen(Ink("#4A4A4A"),1),outer,r,r);
        if(n.Kind=="Operator"){
            double extra=Operators.ValueSpace(n);
            for(int k=0;k<n.Inputs.Count;k++){
                var p=n.Inputs[k];Glyph(d,new(16,n.Row(k)),p,connected.Contains(p.Id));
                if(p.Value.Length>0)LiteralBox(d,p.Value,32,n.Row(k),extra-4);
            }
            Glyph(d,new(w-16,h/2),n.Outputs[0],connected.Contains(n.Outputs[0].Id));
            var symbol=new FormattedText(n.Title,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,bold,n.Title.Length==1?23:14,Ink("#F1F1F1"),1);
            d.DrawText(symbol,new Point((w+extra-symbol.Width)/2,(h-symbol.Height)/2));return;
        }
        if(!n.Compact){
            d.PushClip(new RectangleGeometry(new Rect(1,1,w-2,h-2),r,r));
            d.DrawRectangle(Ink(n.Kind=="Event"?"#393733":"#333333"),null,new Rect(0,0,w,40));
            d.DrawLine(new Pen(Ink("#424242"),1),new(0,40),new(w,40));d.Pop();
            Icon(d,n.Kind);Text(d,n.Title,40,20,13,"#F1F1F1",w-56,true);
        }
        if(n.LinearColor)DrawLinearColor(d,n,connected);
        if(n.Kind=="SwitchEnum")d.DrawLine(new Pen(Ink("#464646"),1),new(16,h-44),new(w-16,h-44));
        for(int i=0;i<Math.Max(n.Inputs.Count,n.Outputs.Count);i++){
            double y=n.Row(i);var left=n.Inputs.ElementAtOrDefault(i);var right=n.Outputs.ElementAtOrDefault(i);
            double space=right==null?0:Math.Min(w*.56,32+right.Label.Length*7.2);
            if(n.LinearColor)space=Math.Max(space,96);
            if(n.Kind=="SwitchEnum"&&right!=null)space=w-(i==1?104:48);
            if(left!=null){
                Glyph(d,new(16,y),left,connected.Contains(left.Id));
                double room=w-40-space;double name=left.Value==""?room:Math.Min(room*.55,left.Label.Length*7.2+4);
                if(n.LinearColor)name=24;
                Text(d,left.Label,32,y,12,"#DADADA",name);
                if(left.Value!="")LiteralBox(d,left.Value,32+name,y,n.LinearColor?room-name-4:Math.Min(room-name-4,left.Value.Length*7.2+24));
            }
            if(right!=null){
                Glyph(d,new(w-16,y),right,connected.Contains(right.Id));
                Text(d,right.Label,w-32,y,12,"#DEDEDE",left==null?w-48:space-24,n.Compact,true);
            }
        }
    }
    public static Geometry Route(Point a,Point b,bool fan=false){
        var g=new StreamGeometry();using(var c=g.Open()){
            c.BeginFigure(a,false,false);
            double dx=b.X-a.X,dy=b.Y-a.Y;
            if(fan&&dx>320){
                c.BezierTo(new(a.X+128,a.Y),new(a.X+96,b.Y),new(a.X+224,b.Y),true,false);
                c.LineTo(b,true,false);
            }else if(dx>=0){double h=Math.Clamp(.46*dx,25,420);c.BezierTo(new(a.X+h,a.Y),new(b.X-h,b.Y),b,true,false);}
            else {double y=Math.Max(a.Y,b.Y)+80+Math.Min(160,-dx*.14);
                c.BezierTo(new(a.X+110,a.Y),new(a.X+100,y),new(a.X-20,y),true,false);
                c.LineTo(new(b.X+16,y),true,false);c.BezierTo(new(b.X-105,y),new(b.X-92,b.Y),b,true,false);}
        }g.Freeze();return g;
    }
    public static void Export(Graph g,string file,bool opening){
        var pins=g.Nodes.SelectMany(n=>n.Inputs.Concat(n.Outputs).Select(p=>(p.Id,point:n.Anchor(p)))).ToDictionary(p=>p.Id,p=>p.point);
        var linked=g.Wires.SelectMany(w=>new[]{w.From,w.To}).ToHashSet();
        var switchPins=g.Nodes.Where(n=>n.Kind=="SwitchEnum").SelectMany(n=>n.Outputs).Select(p=>p.Id).ToHashSet();
        var selection=opening?g.Nodes.Where(n=>n.X<1800&&n.Y<475).ToArray():g.Nodes.ToArray();
        if(selection.Length==0)selection=g.Nodes.ToArray();
        double l=selection.Min(n=>n.X)-76,t=selection.Min(n=>n.Y)-88;
        double w=selection.Max(n=>n.X+n.Width)-l+76,h=selection.Max(n=>n.Y+n.Height)-t+108;
        double scale=Math.Min(opening?1.35:1.15,Math.Min(12500/w,7200/h));
        int width=Math.Max(1,(int)Math.Ceiling(w*scale)),height=Math.Max(1,(int)Math.Ceiling(h*scale));
        var drawing=new DrawingVisual();
        using(var d=drawing.RenderOpen()){
            d.PushTransform(new ScaleTransform(scale,scale));d.PushTransform(new TranslateTransform(-l,-t));
            d.DrawRectangle(Ink("#202020"),null,new Rect(l,t,w,h));
            for(int i=(int)Math.Floor(l/16);i*16<l+w;i++)d.DrawLine(new Pen(Ink(i%8==0?"#303030":"#262626"),1),new(i*16,t),new(i*16,t+h));
            for(int i=(int)Math.Floor(t/16);i*16<t+h;i++)d.DrawLine(new Pen(Ink(i%8==0?"#303030":"#262626"),1),new(l,i*16),new(l+w,i*16));
            foreach(var e in g.Wires){var pen=new Pen(Ink(ColorFor(e.Type)),e.Type=="Exec"?2.4:1.8);if(e.Role=="Latent")pen.DashStyle=DashStyles.Dash;d.DrawGeometry(null,pen,Route(pins[e.From],pins[e.To],switchPins.Contains(e.From)));}
            foreach(var n in g.Nodes){d.PushTransform(new TranslateTransform(n.X,n.Y));DrawNode(d,n,linked);d.Pop();}
            d.Pop();d.Pop();
        }
        var bmp=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bmp.Render(drawing);
        var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));using var fs=File.Create(file);enc.Save(fs);
    }
}
public class NodeFace:FrameworkElement
{
    public NodeFace(){DataContextChanged+=(_,_)=>InvalidateVisual();ToolTipServiceFix();}
    void ToolTipServiceFix(){System.Windows.Controls.ToolTipService.SetInitialShowDelay(this,380);}
    protected override void OnRender(DrawingContext dc){if(DataContext is Node n)BlueprintArt.DrawNode(dc,n,n.Linked);}
    protected override void OnMouseMove(MouseEventArgs e){
        base.OnMouseMove(e);if(DataContext is not Node n)return;
        var point=e.GetPosition(this);
        var pin=n.Inputs.Concat(n.Outputs).FirstOrDefault(p=>(n.Anchor(p)-n.Location-(Vector)point).Length<14);
        string label=pin==null?n.Title+"   ·   "+string.Join(", ",n.Offsets.Select(i=>"L"+i))+"\n"+n.Detail:pin.Label+"   ·   "+pin.Type+(pin.Ref?" &":"")+(pin.Value==""?"":" = "+pin.Value);
        if(ToolTip as string!=label)ToolTip=label;
    }
}
public class LinkView:INotifyPropertyChanged
{
    readonly Node source,target;readonly Pin a,b;
    public Brush Stroke {get;}
    public DoubleCollection? Dash {get;}
    public double Thickness {get;}
    public Geometry Curve=>BlueprintArt.Route(source.Anchor(a),target.Anchor(b),source.Kind=="SwitchEnum");
    public LinkView(Edge edge,Dictionary<string,Node> by){
        source=by[edge.From];target=by[edge.To];a=source.Outputs.First(p=>p.Id==edge.From);b=target.Inputs.First(p=>p.Id==edge.To);
        source.Linked.Add(a.Id);target.Linked.Add(b.Id);
        Stroke=BlueprintArt.Ink(BlueprintArt.ColorFor(edge.Type));Thickness=edge.Type=="Exec"?2.4:1.8;Dash=edge.Role=="Latent"?new DoubleCollection{4,4}:null;
        PropertyChangedEventManager.AddHandler(source,OnMove,nameof(Node.Location));PropertyChangedEventManager.AddHandler(target,OnMove,nameof(Node.Location));
    }
    void OnMove(object? sender,PropertyChangedEventArgs e)=>PropertyChanged?.Invoke(this,new(nameof(Curve)));
    public event PropertyChangedEventHandler? PropertyChanged;
}
