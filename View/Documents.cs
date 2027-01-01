using KismetStudio.Native;
using System.Windows.Controls;
using System.Windows.Input;
using static KismetStudio.StudioProject;
namespace KismetStudio;

public partial class StudioWindow
{
    sealed class DocumentTab(string file,Package? package,Blueprint? snapshot,Blueprint? doc,NativeView? native=null)
    {
        public string File {get;}=file;
        public Package? Package {get;}=package;
        public Blueprint? Snapshot {get;}=snapshot;
        public Blueprint? Doc {get;}=doc;
        public NativeView? Native {get;}=native;
        public string Function=>Native?.Report.Symbol.Path??Doc!.Function;
        public ViewState? State {get;set;}
        public bool Expanded {get;set;}
        public string Caption=>Native?.Report.Symbol.Name??(Function==Events.All?"统一事件图":Function);
        public string Asset=>Native!=null?"C++   /   "+Native.Report.Symbol.Owner:(IsReference(File)?"参考   /   ":"")+(Doc!.Asset.EndsWith("_C")?Doc.Asset[..^2]:Doc.Asset);
        public string Hint=>Native?.Report.Symbol.Path??File+"\n"+Function;
        public ProjectTab Save()=>Native!=null?new(File,Function,Native.Assembly):new(File,Function,State?.Expanded??Expanded,State?.Zoom,State?.Position.X??0,
            State?.Position.Y??0,State?.Selected,State?.Pane??0);
    }
    sealed record AssetItem(string Path){public string Caption=>System.IO.Path.GetFileNameWithoutExtension(Path);}
    ProjectSession? session;
    string? projectFile;
    string ProjectName=>projectFile==null?"未命名工程":Path.GetFileNameWithoutExtension(projectFile);
    readonly List<DocumentTab> tabs=[];
    DocumentTab? active;
    bool changingAssets;
    void Capture(){
        if(active?.Native is {} code){if(code.Context)code.DraftInputs=VmArgs.Text;code.Query=Query.Text;code.Selected=CodeList.SelectedIndex;return;}
        if(active==null||document==null||active.Doc!=document)return;
        active.State=new(graph==document.Expanded,Editor.ViewportLocation,Editor.ViewportZoom,chosen?.Id,pane,Query.Text,Filter.Text);
    }
    static DocumentTab ReadTab(ProjectSession project,string file,string? function,IProgress<string>? progress,Blueprint? saved=null){
        if(file==NativeFile){
            var backend=project.Cpp??throw new InvalidDataException(project.CppError??"请为工程配置参考 EXE 和原生映射");
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(25));
            progress?.Report("解析 UE 包装入口 · "+function);
            var report=backend.Resolve(function!,budget.Token);
            progress?.Report("B2R2 · 还原 "+report.Symbol.Display);
            var code=backend.Render(report,report.Preferred,budget.Token);
            return new(file,null,null,null,new NativeView(report,code));
        }
        if(IsGraph(file)){
            var snapshot=saved??Blueprint.Load(file);
            if(snapshot.Recommended==null||snapshot.Expanded==null||snapshot.Script==null||snapshot.Defaults==null||string.IsNullOrEmpty(snapshot.Function))throw new InvalidDataException("图文件缺少必要的数据");
            if(saved==null){Operators.Upgrade(snapshot.Recommended);Operators.Upgrade(snapshot.Expanded);}
            var doc=snapshot.Function==Events.All&&snapshot.Events.Any(e=>e.Name==function)?Decompiler.Extract(snapshot,function!):snapshot;
            return new(file,null,snapshot,doc);
        }
        var pkg=project.Open(file,progress);
        if(!string.IsNullOrEmpty(function)&&function!=Events.All&&function!="类概览"&&pkg.Functions.All(f=>f.Name()!=function))
            throw new InvalidDataException("找不到可读取的函数体 · "+pkg.Asset+"."+function);
        progress?.Report("还原蓝图   ·   "+(function??pkg.Asset));
        return new(file,pkg,null,ReadFunction(pkg,function));
    }
    static (List<DocumentTab> Tabs,DocumentTab? Active) Restore(ProjectSession scope,IProgress<string> progress){
        var config=scope.Project;
        List<DocumentTab> opened=[];DocumentTab? focused=null;
        var requests=config.Tabs.Where(t=>config.CanRestore(t.Asset)).ToList();
        foreach(var asset in config.Assets.Where(f=>requests.All(t=>!Paths.Equals(t.Asset,f))))requests.Add(new(asset,""));
        Exception? last=null;
        for(int i=0;i<requests.Count;i++){
            if(i>=config.Tabs.Length&&opened.Count!=0)break;
            var request=requests[i];
            try{
                var tab=ReadTab(scope,request.Asset,request.Function==""?null:request.Function,progress,opened.Find(x=>Paths.Equals(x.File,request.Asset))?.Snapshot);
                var duplicate=opened.Find(x=>Paths.Equals(x.File,tab.File)&&x.Function==tab.Function);
                if(i==config.Active)focused=duplicate??tab;
                if(duplicate!=null)continue;
                if(tab.Native!=null)tab.Native.Assembly=request.Expanded||tab.Native.Code.Lines.Length==0;
                tab.Expanded=request.Expanded;
                if(request.Zoom is >=.003 and <=2.5&&Math.Abs(request.X)<1e9&&Math.Abs(request.Y)<1e9)
                    tab.State=new(request.Expanded,new(request.X,request.Y),request.Zoom.Value,request.Selected,Math.Clamp(request.Pane,0,2));
                opened.Add(tab);
            }catch(Exception e) when(e is not OutOfMemoryException){last=e;scope.Note(Path.GetFileName(request.Asset)+" · "+e.Message);}
        }
        if(opened.Count==0&&last!=null&&config.Assets.Length!=0&&scope.Cpp==null)throw new InvalidDataException(last.Message,last);
        return (opened,focused??opened.FirstOrDefault());
    }
    async Task Navigate(string file,string? function=null){
        if(busy||session==null)return;
        var cached=tabs.LastOrDefault(t=>Paths.Equals(t.File,file)&&(function==null||function==t.Function));
        if(cached!=null){Activate(cached);return;}
        SetBusy(true,"打开   ·   "+(function??Path.GetFileName(file)));
        try{
            var previous=tabs.Find(t=>Paths.Equals(t.File,file))?.Snapshot;
            var progress=new Progress<string>(s=>LoadingText.Text=s);
            var tab=await Task.Run(()=>ReadTab(session,file,function,progress,previous));
            tabs.Add(tab);Activate(tab);
        }catch(Exception ex){Status.Text=ex.Message;NarrowFunctions(null,null);SelectAsset();}
        finally{SetBusy(false);}
    }
    void SelectAsset(){
        changingAssets=true;
        try{
            AssetList.SelectedItem=AssetList.Items.Cast<AssetItem>().FirstOrDefault(t=>Paths.Equals(t.Path,active?.File));
            if(AssetList.SelectedItem!=null)AssetList.ScrollIntoView(AssetList.SelectedItem);
        }finally{changingAssets=false;}
    }
    async void ChooseAsset(object sender,SelectionChangedEventArgs e){
        if(!changingAssets&&!busy&&AssetList.SelectedItem is AssetItem asset)await Navigate(asset.Path);
    }
    void Activate(DocumentTab? next){
        if(active!=null&&active==next)return;
        Capture();
        var old=active;active=next;
        TabStrip.ItemsSource=null;TabStrip.ItemsSource=tabs;
        SelectAsset();
        ProjectLabel.Text=ProjectName;ProjectLabel.ToolTip=projectFile??"Ctrl+S 保存工程";
        ShowDocumentMode(next?.Native!=null);
        if(next==null){
            document=null;graph=null;package=null;savedMap=null;chosen=null;source="";
            Editor.Connections=Array.Empty<LinkView>();Editor.ItemsSource=null;functions=[];NarrowFunctions(null,null);
            items.Clear();Rows.ItemsSource=null;PanelTitle.Text="工程";PanelSub.Text="";Inspector.Clear();
            Count.Text=NavAsset.Text=NavEngine.Text=GraphName.Text="";
            NoGraphText.Text="从左侧选择资产，或打开工程设置添加蓝图";
            NoGraph.Visibility=Visibility.Visible;ReturnMap.Visibility=Visibility.Collapsed;
            Title=Crumb.Text=ProjectName;Status.Text=session?.CppError??"Ctrl+O 工程设置    Ctrl+S 保存工程";
            if(session?.Cpp!=null){NoGraphText.Text="从左侧选择原生函数查看 C++ 伪代码";ShowNativeIndex(true);}
            else if(session?.CppError!=null)NoGraphText.Text="原生参考不可用 · "+session.CppError;
            return;
        }
        source=next.File;package=next.Package;
        if(next.Native!=null){PresentNative(next.Native);ScrollToTab(next);return;}
        if(old==null||!Paths.Equals(old.File,source))BindNavigation(next.Doc!,next.Snapshot);
        Present(next.Doc!,next.State);
        if(next.State==null&&next.Expanded)ShowGraph(next.Doc!.Expanded);
        if(session?.Locked==true)Status.Text="参考包待解锁    在工程设置中输入密钥";
        else if(session?.Diagnostics.Count>0)Status.Text=$"{session.Diagnostics.Count} 条参考提示    在资产面板查看";
        ScrollToTab(next);
    }
    void ScrollToTab(DocumentTab next){
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,()=>{
            if(active!=next)return;
            if(TabStrip.ItemContainerGenerator.ContainerFromItem(next) is FrameworkElement item)item.BringIntoView();
        });
    }
    void HeaderLoaded(object sender,RoutedEventArgs e){
        if(sender is Border {DataContext:DocumentTab tab} border){
            border.Background=BlueprintArt.Ink(active==tab?"#303030":"#202020");
            border.BorderBrush=active==tab?BlueprintArt.Ink("#D9AC70"):Brushes.Transparent;
        }
    }
    void PickTab(object sender,RoutedEventArgs e){if(sender is Button {DataContext:DocumentTab tab}&&tab!=active)Activate(tab);}
    void CloseClick(object sender,RoutedEventArgs e){if(sender is Button {DataContext:DocumentTab tab})CloseTab(tab);}
    void TabMouse(object sender,MouseButtonEventArgs e){
        if(e.ChangedButton==MouseButton.Middle&&sender is Border {DataContext:DocumentTab tab}){CloseTab(tab);e.Handled=true;}
    }
    void TabWheel(object sender,MouseWheelEventArgs e){TabScroll.ScrollToHorizontalOffset(TabScroll.HorizontalOffset-e.Delta);e.Handled=true;}
    void CloseTab(DocumentTab? tab){
        if(tab==null)return;
        int previous=tabs.IndexOf(tab);tabs.Remove(tab);
        callHistory.RemoveAll(entry=>entry.Tab==tab);
        if(active==tab)Activate(tabs.Count==0?null:tabs[Math.Min(previous,tabs.Count-1)]);
        else{TabStrip.ItemsSource=null;TabStrip.ItemsSource=tabs;}
    }
    void Cycle(int delta){if(tabs.Count>1)Activate(tabs[(tabs.IndexOf(active!)+delta+tabs.Count)%tabs.Count]);}
}
