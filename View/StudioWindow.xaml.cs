using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
namespace KismetStudio;
public partial class StudioWindow:Window
{
    Blueprint? document;Package? package;Graph? graph;int pane,index=-1;bool busy;
    Node? chosen;
    record Row(string Title,string Subtitle,string Text,Brush Color,string? Function=null);
    List<Row> items=[];
    public StudioWindow(string[] args){
        Nodify.NodifyEditor.EnableDraggingContainersOptimizations=false;
        InitializeComponent();
        StateChanged+=(_,_)=>Frame.Margin=new Thickness(WindowState==WindowState.Maximized?7:0);
        var grid=((DrawingBrush)FindResource("CanvasGrid")).Clone();
        Editor.Background=grid;
        System.Windows.Data.BindingOperations.SetBinding(grid,Brush.TransformProperty,new System.Windows.Data.Binding("ViewportTransform"){Source=Editor});
        Closing+=(_,args)=>{if(busy)args.Cancel=true;};
        Closed+=(_,_)=>session?.Dispose();
        Loaded+=async(_,_)=>await Start(args);
    }
    void ShowGraph(Graph g,ViewState? state=null){
        var offset=chosen?.Offsets.FirstOrDefault();
        NoGraph.Visibility=g.Nodes.Count==0?Visibility.Visible:Visibility.Collapsed;
        NoGraphText.Text=g.Notes.FirstOrDefault()??"没有可显示的脚本。请在右侧查看资产和类默认值。";
        GraphName.Text=(document?.Function==Events.All?"统一事件图":document?.Function)+"   /   "+(g==document?.Recommended?"还原图":"展开图");
        graph=g;chosen=null;index=-1;
        var by=g.Owners();var links=g.Wires.Select(w=>new LinkView(w,by)).ToArray();
        Editor.Connections=Array.Empty<LinkView>();Editor.ItemsSource=null;Editor.ItemsSource=g.Nodes;Editor.Connections=links;
        if(state!=null){
            if(state.Selected!=null)Editor.SelectedItem=g.Nodes.Find(n=>n.Id==state.Selected);
            pane=state.Pane;Filter.Text=state.Filter;
        }
        Highlight(BestButton,g==document?.Recommended);Highlight(RawButton,g==document?.Expanded);
        Count.Text=(document?.Events.Count>0?$"{document.Events.Count} 事件    ":"")+$"{g.Nodes.Count} 节点    {g.Wires.Count} 连线    {document?.Script.Length} 语句    {g.Folds.Count} 折叠    {g.Notes.Count} 提示";
        Status.Text=document?.Function==Events.All?"双击事件入口单独追踪    虚线表示潜伏恢复":"滚轮缩放    右键平移    F 全图";
        if(package?.Info.Warnings.Count>0)Status.Text=$"有 {package.Info.Warnings.Count} 条导入提示，请在资产面板查看";
        Refresh();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>{
            if(g!=graph||g.Nodes.Count==0)return;
            if(state!=null){Editor.ViewportZoom=state.Zoom;Editor.ViewportLocation=state.Position;return;}
            if(offset.HasValue&&g.Nodes.FirstOrDefault(n=>n.Offsets.Contains(offset.Value)) is Node target)Go(target);
            else HomeView(this,new());
        });
    }
    void Highlight(Button b,bool on){b.Background=on?BlueprintArt.Ink("#393939"):Brushes.Transparent;b.Foreground=BlueprintArt.Ink(on?"#F4F4F4":"#BEBEBE");}
    void HomeView(object sender,RoutedEventArgs e){
        if(graph==null||graph.Nodes.Count==0)return;
        var first=graph.Nodes.First();double z=Math.Clamp(Editor.ActualWidth/1500,.57,1);
        Editor.ViewportZoom=z;Editor.ViewportLocation=new Point(first.X-68/z,first.Y-Math.Max(75,Editor.ActualHeight*.28)/z);
    }
    void Go(Node n){
        Editor.SelectedItem=n;Editor.ViewportZoom=Math.Clamp(Editor.ViewportZoom,.85,1.35);
        Editor.ViewportLocation=new(n.X+n.Width/2-Editor.ActualWidth/Editor.ViewportZoom/2,n.Y+n.Height/2-Editor.ActualHeight/Editor.ViewportZoom/2);
        chosen=n;pane=1;Filter.Clear();Refresh();
    }
    void Refresh(){
        if(graph==null||document==null)return;
        Highlight(CdoButton,pane==0);Highlight(NodeButton,pane==1);Highlight(FnButton,pane==2);
        items.Clear();
        if(pane==0){
            PanelTitle.Text="类默认值   ·   "+document.Asset;
            PanelSub.Text=$"{document.Defaults.Count} 个已序列化字段    /    父类 {document.Parent}";
            foreach(var f in document.Defaults.OrderBy(x=>x.Value.StartsWith('{')||x.Value.StartsWith('[')).ThenBy(x=>x.Name)){
                string v=f.Value;
                if(v.StartsWith('{')||v.StartsWith('[')){
                    using var data=JsonDocument.Parse(v);v=JsonSerializer.Serialize(data.RootElement,Blueprint.Options);
                }
                items.Add(new(f.Name,f.Type+"   ·   "+f.Value.ReplaceLineEndings(" "),f.Name+"\n"+f.Type+"\n\n"+v,BlueprintArt.Ink(BlueprintArt.ColorFor(f.Type))));
            }
        }else if(pane==1){
            PanelTitle.Text=chosen?.Title??"还原记录";
            PanelSub.Text=chosen==null?"选择节点查看引脚和字节码":chosen.Kind+"   ·   "+chosen.Detail;
            if(chosen!=null){
                if(chosen.NativePath is string path){
                    var sym=session?.Cpp?.Find(path);
                    items.Add(new("C++ 原生函数",sym==null?"参考索引中没有可用入口":sym.Offset+"   ·   双击节点打开",path+"\n"+(sym?.Boundary??session?.CppError??"请检查参考程序及映射"),BlueprintArt.Ink("#D9AC70")));
                }
                if(chosen.Declaration is string origin)items.Add(new("函数声明",origin,chosen.Detail+"\n"+origin,BlueprintArt.Ink("#CFCFCF")));
                if(chosen.EventName!=null&&document.Events.FirstOrDefault(x=>x.Name==chosen.EventName) is {} ev){
                    items.Add(new("事件分派",ev.Dispatcher+" · L"+ev.Target,ev.Name+"  L"+ev.CallOffset+"\n"+ev.Dispatcher+"  L"+ev.Target+"\n\n"+string.Join("\n",ev.Wrapper.Select(x=>x.Expression)),BlueprintArt.Ink("#D9AC70")));
                }
                foreach(var p in chosen.Inputs.Concat(chosen.Outputs)){
                    string label=(chosen.Inputs.Contains(p)?"输入   ":"输出   ")+(p.Label==""?p.Type:p.Label);
                    items.Add(new(label,p.Type+(p.Ref?" &":"")+(p.Value==""?"":"   ·   "+p.Value),label+"\n"+p.Type+"\n"+p.Value,BlueprintArt.Ink(BlueprintArt.ColorFor(p.Type))));
                }
                foreach(var op in document.Script.Where(o=>chosen.Offsets.Contains(o.Offset))){
                    using var raw=JsonDocument.Parse(op.Expression);
                    items.Add(new("L"+op.Offset,"EX_"+op.Opcode,JsonSerializer.Serialize(raw.RootElement,Blueprint.Options),BlueprintArt.Ink("#A3A3A3")));
                }
            }
            foreach(var f in graph.Folds.Where(f=>chosen==null||chosen.Offsets.Intersect(f.Owned).Any()))items.Insert(0,new(f.Rule,"推断  ·  "+f.Reason,f.Reason+"\n"+string.Join("\n",f.Checks)+"\n"+string.Join(", ",f.Owned.Select(i=>"L"+i)),BlueprintArt.Ink("#D9AC70")));
            foreach(var note in graph.Notes)items.Add(new("保留原始信息",note,note,BlueprintArt.Ink("#D9AC70")));
        }else AssetRows();
        FilterChanged(this,null);
    }
    void Selection(object sender,SelectionChangedEventArgs e){
        if(!IsLoaded||graph==null)return;
        chosen=Editor.SelectedItem as Node;
        if(chosen!=null){Status.Text=(chosen.NativePath!=null?"双击查看 C++ 伪代码    ":chosen.TargetFile!=null?"双击查看蓝图函数    ":"")+chosen.Title+"    ·    "+string.Join("  ",chosen.Offsets.Select(i=>"L"+i));pane=1;Filter.Clear();}
        if(pane==1)Refresh();
    }
    void Tab(int mode){pane=mode;Filter.Clear();Refresh();}
    void Cdo(object s,RoutedEventArgs e)=>Tab(0);
    void Details(object s,RoutedEventArgs e)=>Tab(1);
    void Functions(object s,RoutedEventArgs e)=>Tab(2);
    void FilterChanged(object s,TextChangedEventArgs? e){
        if(Rows==null)return;
        var q=Filter.Text.Trim();FilterHint.Visibility=q==""?Visibility.Visible:Visibility.Collapsed;Rows.ItemsSource=items.Where(r=>(r.Title+" "+r.Subtitle+" "+r.Text).Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();Rows.SelectedIndex=0;
        if(Rows.Items.Count==0)Inspector.Text="没有可显示的条目";
    }
    void RowChanged(object s,SelectionChangedEventArgs e){if(Inspector!=null){Inspector.Text=(Rows.SelectedItem as Row)?.Text??"";Inspector.ScrollToHome();}}
    void SearchChanged(object s,TextChangedEventArgs e){index=-1;if(SearchPrompt!=null)SearchPrompt.Visibility=Query.Text==""?Visibility.Visible:Visibility.Collapsed;}
    void FindNext(object s,RoutedEventArgs e){
        if(active?.Native!=null){FindCode();return;}
        if(graph==null)return;string q=Query.Text.Trim();if(q=="")return;
        var results=graph.Nodes.Where(n=>(n.Title+" "+n.Detail+" "+string.Join(" ",n.Inputs.Concat(n.Outputs).Select(p=>p.Label+" "+p.Value))).Contains(q,StringComparison.OrdinalIgnoreCase)||n.Offsets.Any(i=>q.Equals("L"+i,StringComparison.OrdinalIgnoreCase))).ToArray();
        if(results.Length==0){Status.Text="未找到匹配节点";return;}
        index=(index+1)%results.Length;Go(results[index]);Status.Text=$"{index+1} / {results.Length}    {results[index].Title}";
    }
    void Keys(object s,KeyEventArgs e){
        if(busy){e.Handled=true;return;}
        if(e.Key==Key.S&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){
            SaveSettings(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));e.Handled=true;return;
        }
        if(ImportPage.IsVisible){
            if(e.Key==Key.Escape)Back(s,e);
            else if(e.Key==Key.Enter&&RunImport.IsEnabled)ImportNow(s,e);
            else if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.O)BrowseProject(s,e);
            else return;
            e.Handled=true;return;
        }
        if(e.Key==Key.System&&e.SystemKey==Key.Left&&Keyboard.Modifiers==ModifierKeys.Alt&&active?.Native!=null)BackCall(s,e);
        else if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)&&e.Key==Key.Tab)Cycle(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?-1:1);
        else if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.W)CloseTab(active);
        else if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.F){Query.Focus();Query.SelectAll();}
        else if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.O)OpenFile(s,e);
        else if(e.Key==Key.Enter&&Query.IsKeyboardFocusWithin)FindNext(s,e);
        else if(e.Key==Key.Escape&&active?.Native!=null)CodeList.Focus();
        else if(e.Key==Key.Escape)Editor.Focus();
        else if(e.Key==Key.F12&&chosen?.NativePath is string path)_=OpenNative(path);
        else if(Keyboard.FocusedElement is TextBox)return;
        else if(active?.Native is {GraphMode:true}&&e.Key==Key.F)FlowFit(s,e);
        else if(active?.Native is {GraphMode:true}&&e.Key==Key.Home)FlowHome(s,e);
        else if(e.Key==Key.F)Fit(s,e);else if(e.Key==Key.Home)HomeView(s,e);else return;
        e.Handled=true;
    }
    void ShowBest(object s,RoutedEventArgs e){if(active?.Native!=null)ChangeCode(false);else if(document!=null)ShowGraph(document.Recommended);}
    void ShowRaw(object s,RoutedEventArgs e){if(active?.Native!=null)ChangeCode(true);else if(document!=null)ShowGraph(document.Expanded);}
    void Reflow(object s,RoutedEventArgs e){if(graph==null)return;KismetStudio.Arrange.Apply(graph);ShowGraph(graph);}
    void ZoomIn(object s,RoutedEventArgs e)=>Editor.ZoomIn();
    void ZoomOut(object s,RoutedEventArgs e)=>Editor.ZoomOut();
    void ResetZoom(object s,RoutedEventArgs e)=>Editor.ZoomAtPosition(1/Editor.ViewportZoom,new Point(Editor.ViewportLocation.X+Editor.ViewportSize.Width/2,Editor.ViewportLocation.Y+Editor.ViewportSize.Height/2));
    void Fit(object s,RoutedEventArgs e){if(graph?.Nodes.Count>0)Editor.FitToScreen();}
    void Exit(object s,RoutedEventArgs e)=>Close();
    void Maximize(object s,RoutedEventArgs e)=>WindowState=WindowState==WindowState.Normal?WindowState.Maximized:WindowState.Normal;
    void Minimize(object s,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    void SaveFile(object s,RoutedEventArgs e){if(active?.Native!=null)ExportCode();else Save(false);}
    void Picture(object s,RoutedEventArgs e)=>Save(true);
    void Save(bool image){
        if(document==null||graph==null||graph.Nodes.Count==0)return;
        var d=new SaveFileDialog{FileName=document.Function,Filter=image?"图像|*.png":"蓝图|*.k2graph"};if(d.ShowDialog(this)!=true)return;
        try{if(image)BlueprintArt.Export(graph,d.FileName,false);else document.Save(d.FileName);Status.Text="已保存 "+d.FileName;}
        catch(Exception ex){MessageBox.Show(this,ex.Message,"保存失败");}
    }
}
