using System.Windows.Controls;
using System.Windows.Input;
namespace KismetStudio;

public partial class StudioWindow
{
    const string FuncIcon="M3,12 H12 M6,8 L2,12 6,16 M13,4 L18,10 13,16";
    const string EventIcon="M11,2 L4,11 H10 L9,18 16,8 H10 Z";
    const string GraphIcon="M2,3 H8 V9 H2 Z M12,11 H18 V17 H12 Z M8,6 H15 V11 M5,9 V14 H12";
    const string WarningIcon="M10,2 L19,18 H1 Z M10,8 V12 M10,14 V15";
    sealed record FunctionItem(string Name,int Count,string Hint,Brush Ink,string Symbol=FuncIcon,string Category="函数"){
        public string Display=>Name==Events.All?"统一事件图":Name;
    }
    static FunctionItem Describe(J fn,Package pkg){
        var script=fn.At("ScriptBytecode");int count=script.GetArrayLength();
        bool truncated=count>0&&script[count-1].Token()!="EndOfScript";
        string flags=fn.S("FunctionFlags");
        var ev=pkg.Events.Entries.GetValueOrDefault(fn.Name());
        string hint=ev==null?flags:$"{ev.Dispatcher.Name()} · L{ev.Target}";
        return new(fn.Name(),count,fn.Name()+"\n"+hint+(truncated?"\n脚本不完整":""),BlueprintArt.Ink(truncated?"#D9AC70":"#B8B8B8"),truncated?WarningIcon:ev!=null?EventIcon:FuncIcon,ev!=null?"事件":"函数");
    }
    sealed record ViewState(bool Expanded,Point Position,double Zoom,string? Selected,int Pane,string Query="",string Filter="");
    List<FunctionItem> functions=[];
    bool changingList;
    Blueprint? savedMap;
    double navSize=248,inspectorSize=320;

    void SetBusy(bool value,string message=""){
        busy=value;
        LoadingText.Text=message;
        BusyLayer.Visibility=value?Visibility.Visible:Visibility.Collapsed;
        Desk.IsEnabled=ImportPage.IsEnabled=!value;
    }
    static Blueprint ReadFunction(Package pkg,string? fn){
        if(pkg.Functions.Length==0)return new(pkg.Asset,pkg.Parent,"类概览",pkg.Defaults,[],[],new(),new());
        if(pkg.Events.Entries.Count>0&&(fn==Events.All||fn==null||pkg.Events.Entries.Values.Any(e=>e.Dispatcher.Name()==fn)))return Decompiler.Run(pkg,Events.All);
        var selected=pkg.Functions.FirstOrDefault(f=>f.Name()==fn);
        if(selected.ValueKind!=JsonValueKind.Object){
            selected=pkg.Functions.OrderBy(f=>f.Name().StartsWith("ExecuteUbergraph_")||f.Name().Contains("__DelegateSignature"))
                .ThenBy(f=>f.At("ScriptBytecode").GetArrayLength()<=2).ThenBy(f=>f.Name()).First();
        }
        try{return Decompiler.Run(pkg,selected.Name());}
        catch(Exception e) when(e is not OutOfMemoryException){
            var msg=$"无法还原 {selected.Name()} · {e.Message}";
            var script=selected.List("ScriptBytecode").Select(o=>new Op(o.I("StatementIndex"),o.Token(),o.GetRawText())).ToArray();
            return new(pkg.Asset,pkg.Parent,selected.Name(),pkg.Defaults,script,[],new(){Notes=[msg]},new(){Notes=[msg]});
        }
    }
    void BindNavigation(Blueprint doc,Blueprint? snapshot){
        savedMap=snapshot?.Function==Events.All&&snapshot.Events.Count>0?snapshot:null;
        if(savedMap!=null){
            functions=[new(Events.All,savedMap.Events.Count,"统一事件图",BlueprintArt.Ink("#D9AC70"),GraphIcon,"事件图"),
                ..savedMap.Events.OrderBy(ev=>ev.Name).Select(ev=>new FunctionItem(ev.Name,ev.Sites.Length,ev.Dispatcher+" · L"+ev.Target,BlueprintArt.Ink("#B8B8B8"),EventIcon,"事件"))];
        }else if(package==null)functions=[new(doc.Function,doc.Script.Length,doc.Function,BlueprintArt.Ink("#B8B8B8"))];
        else{
            var pkg=package;
            functions=pkg.Functions.Where(x=>!pkg.Events.Entries.Values.Any(ev=>ev.Dispatcher.Name()==x.Name())).Select(x=>Describe(x,pkg)).OrderBy(x=>x.Category=="事件"?0:1).ThenBy(x=>x.Name).ToList();
            if(pkg.Events.Entries.Count>0)functions.Insert(0,new(Events.All,pkg.Events.Entries.Count,"统一事件图 · 事件数量",BlueprintArt.Ink("#D9AC70"),GraphIcon,"事件图"));
        }
        FnQuery.Clear();NavAsset.Text=doc.Asset;NavAsset.ToolTip=source;
        NavEngine.Text=package==null?"已保存的图":(package.Info.Engine=="JSON"?"JSON":"UE "+package.Info.Engine)+"   ·   "+(package.Info.Mapping==null?"未指定映射":Path.GetFileName(package.Info.Mapping));
        NavEngine.ToolTip=package?.Info.Mapping??source;
    }
    void Present(Blueprint doc,ViewState? state=null){
        chosen=null;document=doc;
        ReturnMap.Visibility=(package!=null||savedMap!=null)&&doc.Function!=Events.All&&doc.Events.Count>0?Visibility.Visible:Visibility.Collapsed;
        Title=doc.Asset+" · "+doc.Function+"   |   Kismet Studio";
        Crumb.Text=doc.Asset+"    /    "+doc.Function;
        pane=doc.Recommended.Nodes.Count==0||package?.Info.Warnings.Count>0?2:0;
        Filter.Text=state?.Filter??"";Query.Text=state?.Query??"";
        NarrowFunctions(null,null);
        ShowGraph(state?.Expanded==true?doc.Expanded:doc.Recommended,state);
    }
    void NarrowFunctions(object? sender,TextChangedEventArgs? e){
        if(FnList==null)return;
        changingList=true;
        try{
            string term=FnQuery.Text.Trim();
            FnHint.Visibility=term==""?Visibility.Visible:Visibility.Collapsed;
            var matching=functions.Where(f=>(f.Name+" "+f.Display+" "+f.Category).Contains(term,StringComparison.OrdinalIgnoreCase)).ToList();
            NavCount.Text=term==""?matching.Count.ToString():$"{matching.Count} / {functions.Count}";
            FnList.ItemsSource=matching;
            FnList.SelectedItem=matching.Find(f=>f.Name==document?.Function);
            if(FnList.SelectedItem!=null)FnList.ScrollIntoView(FnList.SelectedItem);
        }finally{changingList=false;}
    }
    void FnKeys(object sender,KeyEventArgs e){
        if(e.Key==Key.Enter&&FnList.Items.Count>0){FnList.SelectedIndex=0;e.Handled=true;}
    }
    void JumpEvent(string name){
        if((package==null&&savedMap==null)||busy)return;
        FnQuery.Clear();FnList.SelectedItem=functions.FirstOrDefault(f=>f.Name==name);
    }
    async void OpenEvent(object sender,MouseButtonEventArgs e){
        if(e.ClickCount!=2||busy||sender is not NodeFace {DataContext:Node node})return;
        if(document?.Function==Events.All&&node.EventName is string name){e.Handled=true;JumpEvent(name);return;}
        if(node.NativePath is string path){e.Handled=true;await OpenNative(path);return;}
        if(package==null||node.TargetFile==null||node.TargetFunction==null)return;
        e.Handled=true;await Navigate(node.TargetFile,node.TargetFunction);
    }
    void ReturnToMap(object s,RoutedEventArgs e){JumpEvent(Events.All);}
    async void ChooseFunction(object sender,SelectionChangedEventArgs e){
        if(changingList||busy||(package==null&&savedMap==null)||document==null||FnList.SelectedItem is not FunctionItem f||f.Name==document.Function)return;
        await Navigate(source,f.Name);
    }
    void AssetRows(){
        var info=package?.Info;
        PanelTitle.Text=document!.Asset;
        PanelSub.Text=info==null?"独立图文件":$"{info.ExportCount:N0} 项导出   ·   {functions.Count:N0} 个脚本函数";
        void Add(string label,string value,string? more=null,string tint="#ABABAB")=>items.Add(new(label,value,more??value,BlueprintArt.Ink(tint)));
        if(session?.Project.ReferenceExe is string exe){
            Add("参考程序",Path.GetFileName(exe),exe);
            Add("原生映射",Path.GetFileName(session.Project.EffectiveNativeMapping)??"未设置",session.Project.EffectiveNativeMapping);
        }
        if(info!=null)foreach(string warning in info.Warnings)Add("导入提示",warning,null,"#D9AC70");
        if(graph!=null&&graph.Nodes.Count==0)foreach(var note in graph.Notes)Add("还原提示",note,null,"#D9AC70");
        if(session!=null){
            Add("工程",ProjectName,projectFile??"尚未保存");
            foreach(var entry in session.Sources)Add(Path.GetFileName(entry.Path),entry.Status,entry.Status+"\n"+entry.Path);
            foreach(string message in session.Diagnostics)Add("参考提示",message,null,"#D9AC70");
        }
        Add("资产文件",Path.GetFileName(source),source);
        Add("父类",string.IsNullOrEmpty(document.Parent)?"未知":document.Parent);
        if(info!=null){
            if(info.Engine!="JSON")Add("解析版本","UE "+info.Engine);
            Add("类型映射",info.Mapping==null?"未指定":Path.GetFileName(info.Mapping),info.Mapping);
            if(info.Types>0)Add("映射内容",$"{info.Types:N0} 个类型  ·  {info.Enums:N0} 个枚举");
            foreach(var file in info.Files.Skip(1))Add("关联文件",Path.GetFileName(file),file);
        }
        if(document.Events.Count>0)Add("事件入口",document.Events.Count+" 个入口",string.Join("\n",document.Events.Select(e=>e.Name+"   L"+e.Target)));
        Add("界面字体","Inter · MiSans","本软件使用 Inter 和 MiSans 字体。MiSans 版权所有 © 小米科技有限责任公司。许可协议见 Fonts 目录。");
        Add("类默认值",$"{document.Defaults.Count} 个已序列化字段");
        if(package!=null)foreach(var member in package.Members.OrderBy(p=>p.Key))Add(member.Key,member.Value,member.Key+"\n"+member.Value,BlueprintArt.ColorFor(member.Value));
    }
    void ToggleNav(object s,RoutedEventArgs e){
        bool visible=NavWidth.ActualWidth>0;
        if(visible)navSize=Math.Clamp(NavWidth.ActualWidth,168,352);
        NavWidth.Width=new GridLength(visible?0:navSize);
        Navigator.Visibility=NavSplitter.Visibility=visible?Visibility.Collapsed:Visibility.Visible;
    }
    void TogglePane(object s,RoutedEventArgs e){
        bool visible=PanelCol.ActualWidth>0;
        if(visible)inspectorSize=Math.Clamp(PanelCol.ActualWidth,256,424);
        PanelCol.Width=new GridLength(visible?0:inspectorSize);
        Pane.Visibility=Splitter.Visibility=visible?Visibility.Collapsed:Visibility.Visible;
    }
    void CopyDetail(object s,RoutedEventArgs e){
        if(Inspector.Text.Length==0)return;
        try{Clipboard.SetText(Inspector.Text);Status.Text="已复制详细内容";}
        catch(System.Runtime.InteropServices.COMException){Status.Text="剪贴板正由其他程序使用";}
    }
}
