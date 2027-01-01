using KismetStudio.Native;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using static KismetStudio.BlueprintArt;
using ShapePath=System.Windows.Shapes.Path;

namespace KismetStudio;
public partial class StudioWindow
{
    const double BlockWidth=424,ColumnStride=496;
    readonly Dictionary<ulong,(Border Box,TextBlock Line)> flowBoxes=[];
    readonly Dictionary<ulong,Brush> flowBorders=[];
    ulong? flowSelected;
    Point? dragPoint;
    Vector dragOffset;
    void ShowStaticFlow(object s,RoutedEventArgs e){
        if(active?.Native is not {} v)return;
        v.GraphMode=true;v.Overlay=false;DrawFlow(v,true);
        if(CodeList.SelectedItem is NativeLine line)SelectFlowInstruction(line.Va,true);
    }
    static Dictionary<ulong,Rect> BlockLayout(NativeBlock[] blocks,ulong entry,bool overlay){
        // Exclude DFS back edges before ranking. A join follows all of its forward predecessors.
        var by=blocks.ToDictionary(b=>b.Start);
        var ends=new List<ulong>();var seen=new HashSet<ulong>();var open=new HashSet<ulong>();
        HashSet<(ulong,ulong)> feedback=[];
        void Visit(ulong at){
            if(!by.TryGetValue(at,out var block)||!seen.Add(at))return;
            open.Add(at);
            foreach(var edge in block.Next){
                if(open.Contains(edge.To))feedback.Add((at,edge.To));else Visit(edge.To);
            }
            open.Remove(at);ends.Add(at);
        }
        Visit(entry);foreach(var b in blocks)Visit(b.Start);
        ends.Reverse();var ranks=by.Keys.ToDictionary(k=>k,_=>0);
        foreach(var key in ends)foreach(var arc in by[key].Next)
            if(by.ContainsKey(arc.To)&&!feedback.Contains((key,arc.To)))ranks[arc.To]=Math.Max(ranks[arc.To],ranks[key]+1);
        var groups=ends.GroupBy(k=>ranks[k]).OrderBy(g=>g.Key).ToArray();
        int widest=groups.Max(g=>g.Count());double y=48;
        Dictionary<ulong,Rect> boxes=[];
        foreach(var row in groups){
            double x=64+(widest-row.Count())*ColumnStride/2;double bottom=y;
            foreach(ulong key in row){
                var b=by[key];double height=80+24*b.Body.Length+(overlay?24:0);
                boxes[key]=new(x,y,BlockWidth,height);bottom=Math.Max(bottom,y+height);x+=ColumnStride;
            }
            y=bottom+88;
        }
        return boxes;
    }
    void DrawFlow(NativeView view,bool focus){
        RefreshModes(view);FlowSurface.Children.Clear();flowBoxes.Clear();flowBorders.Clear();flowSelected=null;
        var blocks=view.Code.Flow;
        if(blocks.Length==0)return;
        var rects=BlockLayout(blocks,view.Code.Target.Va,view.Overlay);
        FlowSurface.Width=rects.Values.Max(r=>r.Right)+112;FlowSurface.Height=rects.Values.Max(r=>r.Bottom)+80;
        FlowSurface.LayoutTransform=new ScaleTransform(view.Scale,view.Scale);
        VmFrame[] frames=view.Overlay?view.Timeline?.Frames??[]:[];
        var touched=frames.ToLookup(f=>f.Va);
        var links=frames.Where(f=>f.Next.HasValue).ToLookup(f=>(f.Va,f.Next!.Value));
        var pseudo=view.Code.Lines.GroupBy(l=>l.Va).ToDictionary(g=>g.Key,g=>string.Join("  ",g.Where(l=>l.Text.Trim() is not ("{" or "}")).Select(l=>l.Text.Trim())));
        int channel=0;
        foreach(var b in blocks){
            var r=rects[b.Start];
            for(int i=0;i<b.Next.Length;i++){
                var arc=b.Next[i];if(!rects.TryGetValue(arc.To,out var to))continue;
                int count=links[(b.Tail,arc.To)].Count();
                double sx=r.Left+r.Width*(i+1)/(b.Next.Length+1),tx=to.Left+to.Width/2;
                bool simple=to.Top>r.Bottom&&to.Top-r.Bottom<=88;
                var path=new StreamGeometry();
                using(var c=path.Open()){
                    c.BeginFigure(new(sx,r.Bottom),false,false);
                    if(simple)c.BezierTo(new(sx,r.Bottom+48),new(tx,to.Top-48),new(tx,to.Top-8),true,false);
                    else{
                        double rail=to.Top<r.Bottom?24+8*(channel%4):FlowSurface.Width-24-8*(channel%6);
                        double bend=24+8*(channel++%4);
                        c.LineTo(new(sx,r.Bottom+bend),true,false);c.LineTo(new(rail,r.Bottom+bend),true,false);
                        c.LineTo(new(rail,to.Top-24),true,false);c.LineTo(new(tx,to.Top-24),true,false);c.LineTo(new(tx,to.Top-8),true,false);
                    }
                    c.BeginFigure(new(tx-5,to.Top-10),true,true);c.LineTo(new(tx+5,to.Top-10),true,false);c.LineTo(new(tx,to.Top-2),true,false);
                }
                path.Freeze();var stroke=Ink(count>0?"#D9AC70":view.Overlay?"#565656":"#A3A3A3");
                var shape=new ShapePath{Data=path,Stroke=stroke,StrokeThickness=count>0?2:1.5,Fill=stroke,IsHitTestVisible=false};
                if(view.Overlay&&count==0)shape.StrokeDashArray=new DoubleCollection{4,3};
                FlowSurface.Children.Add(shape);
            }
        }
        foreach(var b in blocks){
            var r=rects[b.Start];int visits=touched[b.Start].Count();
            var panel=new StackPanel();var border=new Border{Width=r.Width,Height=r.Height,CornerRadius=new CornerRadius(14),
                BorderBrush=Ink(visits>0?"#96805F":"#494949"),BorderThickness=new Thickness(1),Background=Ink("#242424"),Child=panel};
            Canvas.SetLeft(border,r.X);Canvas.SetTop(border,r.Y);FlowSurface.Children.Add(border);
            var heading=new DockPanel{Height=40,Margin=new Thickness(16,0,16,0)};
            var count=new TextBlock{Text=view.Overlay?(visits>0?$"访问 {visits} 次":"未访问"):$"{b.Body.Length} 条指令",Foreground=Ink(visits>0?"#D9AC70":"#ADADAD"),VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(count,Dock.Right);heading.Children.Add(count);
            heading.Children.Add(new TextBlock{Text=$"{(b.Start==view.Code.Target.Va?"入口   ":"")}0x{b.Start:X}",Foreground=Ink("#EEEEEE"),FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            panel.Children.Add(heading);
            heading.MouseLeftButtonDown+=(_,e)=>FlowSelect(b.Body[0],e);
            if(view.Overlay){
                var observed=b.Body.SelectMany(l=>touched[l.Va]).ToArray();
                int accesses=observed.Sum(f=>f.Accesses.Length);
                var changes=observed.SelectMany(f=>f.Registers).Where(c=>c.Changed).Select(c=>c.Name).Distinct();
                string note=observed.Length>0?$"访存 {accesses} 次    {string.Join("  ",changes.Take(8))}":"无模拟记录";
                bool stopped=observed.Any(f=>f.Stop!=null&&f.Next==null);
                if(stopped)note="停止 · "+observed.Last(f=>f.Stop!=null).Stop;
                panel.Children.Add(new TextBlock{Text=note,ToolTip=note,Height=24,Foreground=Ink(stopped?"#D9AC70":"#BDBDBD"),Margin=new Thickness(16,0,16,0),TextTrimming=TextTrimming.CharacterEllipsis});
            }
            foreach(var line in b.Body){
                var text=new TextBlock{Height=24,Padding=new Thickness(16,3,8,0),Background=Brushes.Transparent,
                    FontFamily=new FontFamily("Cascadia Mono, Consolas"),FontSize=13,TextTrimming=TextTrimming.CharacterEllipsis,
                    Opacity=view.Overlay&&!touched.Contains(line.Va) ? .54 : 1,ToolTip=$"{line.Address}   {line.Text}"};
                text.Inlines.Add(new System.Windows.Documents.Run($"{line.Va-b.Start,4:X2}   "){Foreground=Ink("#959595")});
                bool useCode=view.FlowPseudo&&!string.IsNullOrWhiteSpace(pseudo.GetValueOrDefault(line.Va));
                var display=useCode?line with{Text=pseudo[line.Va]}:line;
                WriteTokens(text,display,!useCode);
                if(useCode)text.ToolTip=display.Text+"\n"+text.ToolTip;
                text.MouseLeftButtonDown+=(_,e)=>FlowSelect(line,e,text);panel.Children.Add(text);
                flowBoxes[line.Va]=(border,text);flowBorders[line.Va]=border.BorderBrush;
            }
            var footer=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Height=32};
            foreach(var arc in b.Next){
                int n=links[(b.Tail,arc.To)].Count();var known=rects.ContainsKey(arc.To);
                string caption=(known?arc.Kind:"出口")+$"  {arc.To:X}"+(n>0?$"  ×{n}":"");
                var target=new Button{Content=caption,Foreground=Ink(n>0?"#D9AC70":"#BDBDBD"),FontSize=11,ToolTip=caption};
                target.Click+=(_,_)=>{if(known)SelectFlowInstruction(arc.To,true);else Status.Text=$"未覆盖出口 0x{arc.To:X}";};
                footer.Children.Add(target);
            }
            if(b.Next.Length==0)footer.Children.Add(new TextBlock{Text=b.End,Foreground=Ink("#ABABAB"),Margin=new Thickness(16,8,0,0)});
            panel.Children.Add(footer);
        }
        LineOrigin.Text=view.Overlay?"实线为已执行路径    虚线为未观测分支    双击返回代码":"双击指令定位代码    滚轮缩放    右键平移";
        if(focus)SelectFlowInstruction(view.Code.Target.Va,true);
    }
    async void FlowSelect(NativeLine line,MouseButtonEventArgs e,TextBlock? block=null){
        if(active?.Native is not {} view)return;
        e.Handled=true;
        if(HitCall(block,line,e)){await FollowCall(line);return;}
        if(e.ClickCount==2){JumpLine(line.Va);return;}
        SelectFlowInstruction(line.Va,false);LineOrigin.Text=line.Address+"    "+line.Text;
        if(view.Context&&view.Timeline is {} trace){
            int index=MatchFrame(trace,view.Step,line.Va);
            if(index>=0){view.Step=index;PresentVm(view,false);}else Status.Text="此指令没有模拟记录";
        }
    }
    void SelectFlowInstruction(ulong va,bool focus){
        if(!flowBoxes.TryGetValue(va,out var row))return;
        if(flowSelected is ulong old&&flowBoxes.TryGetValue(old,out var prev)){
            prev.Box.BorderBrush=flowBorders[old];prev.Line.Background=Brushes.Transparent;
        }
        flowSelected=va;row.Box.BorderBrush=Ink("#D9AC70");row.Line.Background=Ink("#453D32");
        if(focus)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{
            if(flowSelected!=va||!row.Line.IsVisible)return;
            var p=row.Line.TranslatePoint(new Point(0,0),FlowSurface);
            double scale=active?.Native?.Scale??1;
            FlowScroll.ScrollToHorizontalOffset((p.X+BlockWidth/2)*scale-FlowScroll.ViewportWidth/2);
            FlowScroll.ScrollToVerticalOffset(p.Y*scale-FlowScroll.ViewportHeight*.32);
        });
    }
    void ToggleFlowText(object s,RoutedEventArgs e){
        if(active?.Native is not {} view)return;
        var previous=flowSelected;view.FlowPseudo=!view.FlowPseudo;DrawFlow(view,false);
        if(previous!=null)SelectFlowInstruction(previous.Value,false);
    }
    void FlowHome(object s,RoutedEventArgs e){if(active?.Native is {} v){ScaleFlow(1);SelectFlowInstruction(v.Code.Target.Va,true);}}
    void FlowFit(object s,RoutedEventArgs e){ScaleFlow(Math.Min(FlowScroll.ViewportWidth/FlowSurface.Width,FlowScroll.ViewportHeight/FlowSurface.Height));FlowScroll.ScrollToHome();}
    void FlowMinus(object s,RoutedEventArgs e)=>ScaleFlow((active?.Native?.Scale??1)/1.2);
    void FlowPlus(object s,RoutedEventArgs e)=>ScaleFlow((active?.Native?.Scale??1)*1.2);
    void FlowWheel(object s,MouseWheelEventArgs e){ScaleFlow((active?.Native?.Scale??1)*(e.Delta>0?1.12:1/1.12),e.GetPosition(FlowScroll));e.Handled=true;}
    void ScaleFlow(double value,Point? anchor=null){
        if(active?.Native is not {} view||!double.IsFinite(value))return;
        double previous=view.Scale;view.Scale=Math.Clamp(value,.005,2.5);
        Point p=anchor??new(FlowScroll.ViewportWidth/2,FlowScroll.ViewportHeight/2);
        double x=(FlowScroll.HorizontalOffset+p.X)*view.Scale/previous-p.X,y=(FlowScroll.VerticalOffset+p.Y)*view.Scale/previous-p.Y;
        FlowSurface.LayoutTransform=new ScaleTransform(view.Scale,view.Scale);FlowScroll.UpdateLayout();
        FlowScroll.ScrollToHorizontalOffset(x);FlowScroll.ScrollToVerticalOffset(y);
    }
    void FlowGrab(object s,MouseButtonEventArgs e){dragPoint=e.GetPosition(FlowScroll);dragOffset=new(FlowScroll.HorizontalOffset,FlowScroll.VerticalOffset);FlowScroll.CaptureMouse();e.Handled=true;}
    void FlowRelease(object s,MouseButtonEventArgs e){dragPoint=null;FlowScroll.ReleaseMouseCapture();e.Handled=true;}
    void FlowPan(object s,MouseEventArgs e){
        if(dragPoint is not Point p||e.RightButton!=MouseButtonState.Pressed)return;
        var offset=dragOffset+(p-e.GetPosition(FlowScroll));FlowScroll.ScrollToHorizontalOffset(offset.X);FlowScroll.ScrollToVerticalOffset(offset.Y);
    }
}
