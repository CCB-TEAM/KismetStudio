using KismetStudio.Native;
using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Input;
using static KismetStudio.StudioProject;

namespace KismetStudio;

public partial class StudioWindow
{
    sealed class NativeView(NativeReport report,NativeCode code)
    {
        public NativeReport Report {get;}=report;
        public NativeCode Code {get;set;}=code;
        public Dictionary<ulong,NativeCode> Cache {get;}=new(){[code.Target.Va]=code};
        public bool Assembly {get;set;}=code.Lines.Length==0;
        public string Query {get;set;}="";
        public int Selected {get;set;}
        public bool GraphMode,Overlay,Context,Basic,PathMode;
        public VmTimeline? Timeline;
        public int Step,Section;
        public string Inputs="";
        public string DraftInputs="";
        public bool FlowPseudo;
        public double Scale=1;
        public NativeLine[] Lines=>Assembly?Code.Assembly:PathMode&&Timeline?.Path.Length>0?Timeline.Path:Basic?Code.Basic:Code.Lines;
    }
    bool changingSymbols;
    static Visibility VisibleIf(bool value)=>value?Visibility.Visible:Visibility.Collapsed;
    void ShowDocumentMode(bool native){
        CanvasHost.Visibility=CanvasTools.Visibility=ImageButton.Visibility=InspectorModes.Visibility=VisibleIf(!native);
        CodeHost.Visibility=CodeTools.Visibility=VisibleIf(native);
        VmControls.Visibility=Visibility.Collapsed;
        FlowSurface.Children.Clear();flowBoxes.Clear();flowBorders.Clear();flowSelected=null;
        NavModes.Visibility=VisibleIf(session?.Project.ReferenceExe!=null);
        BestButton.Content=native?"伪代码":"还原图";RawButton.Content=native?"汇编":"展开图";
        BestButton.IsEnabled=true;
        ExportTab.Content=native?"导出代码":"导出图";
        ExportTab.ToolTip=native?"保存当前代码":"保存 .k2graph";
        Query.ToolTip=native?"代码或地址":"名称、引脚或脚本偏移";
        SearchPrompt.Text=native?"查找代码   Ctrl+F":"定位节点   Ctrl+F";
        if(native)ReturnMap.Visibility=Visibility.Collapsed;
        else{CodeList.ItemsSource=null;TargetButtons.Children.Clear();ShowNativeIndex(false);}
    }
    void ShowNativeIndex(bool native){
        NativeHeading.Visibility=NativeFooter.Visibility=SymbolList.Visibility=NativeSearch.Visibility=VisibleIf(native);
        BlueprintHeading.Visibility=BlueprintFooter.Visibility=FnList.Visibility=BlueprintSearch.Visibility=VisibleIf(!native);
        Highlight(NativeIndexButton,native);Highlight(BlueprintIndexButton,!native);
        if(!native){SymbolList.ItemsSource=null;return;}
        var backend=session?.Cpp;
        ProgramName.Text=Path.GetFileName(session?.Project.ReferenceExe)??"未选择程序";
        ProgramName.ToolTip=session?.Project.ReferenceExe;
        ProgramStatus.Text=session?.CppError??backend?.Warning??backend?.Summary??"请设置参考程序与映射";
        ProgramStatus.ToolTip=ProgramStatus.Text;
        FilterSymbols(null,null);
    }
    void BlueprintIndexClick(object s,RoutedEventArgs e){
        if(active?.Native!=null&&tabs.LastOrDefault(t=>t.Doc!=null) is {} previous)Activate(previous);
        ShowNativeIndex(false);
    }
    void NativeIndexClick(object s,RoutedEventArgs e){ShowNativeIndex(true);NativeQuery.Focus();}
    void FilterSymbols(object? sender,TextChangedEventArgs? e){
        if(SymbolList==null)return;
        changingSymbols=true;
        try{
            var symbols=session?.Cpp?.Symbols??[];
            string term=NativeQuery.Text.Trim().Replace("::",":");
            SymbolHint.Visibility=VisibleIf(term.Length==0);
            string address=term.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?term[2..]:term;
            var matches=term.Length==0?symbols:symbols.Where(s=>s.Path.Contains(term,StringComparison.OrdinalIgnoreCase)||
                address.Length>0&&(s.Offset.Contains(address,StringComparison.OrdinalIgnoreCase)||s.Va.ToString("X").Contains(address,StringComparison.OrdinalIgnoreCase))).ToArray();
            NativeCount.Text=matches.Length.ToString("N0");
            SymbolList.ItemsSource=matches;SymbolList.SelectedItem=active?.Native?.Report.Symbol;
            if(SymbolList.SelectedItem!=null)SymbolList.ScrollIntoView(SymbolList.SelectedItem);
        }finally{changingSymbols=false;}
    }
    void SymbolKeys(object s,KeyEventArgs e){if(e.Key==Key.Enter&&SymbolList.Items.Count>0){SymbolList.SelectedIndex=0;e.Handled=true;}}
    async void ChooseSymbol(object s,SelectionChangedEventArgs e){
        if(changingSymbols||busy||SymbolList.SelectedItem is not NativeSymbol symbol)return;
        await OpenNative(symbol.Path);
        if(active?.Native?.Report.Symbol!=symbol)SymbolList.SelectedItem=null;
    }
    async Task OpenNative(string path){
        if(session?.Cpp==null){Status.Text=session?.CppError??"在工程设置中添加 Win64 参考程序和原生 jmap";return;}
        if(session.Cpp.Find(path) is not {} symbol){Status.Text="原生映射未找到可执行入口 · "+path;return;}
        await Navigate(NativeFile,symbol.Path);
    }
    static string FormatSignature(string display,Param[] args){
        var result=args.FirstOrDefault(a=>a.Return)?.Type??"void";
        return result+" "+display+"("+string.Join(", ",args.Where(a=>!a.Return).Select(p=>(p.Output?"out ":p.Ref?"ref ":"")+p.Type+" "+p.Name))+")";
    }
    void PresentNative(NativeView view){
        graph=null;document=null;chosen=null;savedMap=null;functions=[];
        Editor.Connections=Array.Empty<LinkView>();Editor.ItemsSource=null;NarrowFunctions(null,null);
        var report=view.Report;var symbol=report.Symbol;
        if(!symbol.Path.Contains(NativeQuery.Text.Trim().Replace("::",":"),StringComparison.OrdinalIgnoreCase))NativeQuery.Clear();
        ShowNativeIndex(true);
        Title=symbol.Display+"   |   Kismet Studio";Crumb.Text=symbol.Path;
        Query.Text=view.Query;Filter.Clear();
        RenderNative(view);
    }
    void RenderNative(NativeView view){
        var backend=session!.Cpp!;var report=view.Report;var code=view.Code;var symbol=report.Symbol;
        bool reflected=report.Declaration.ValueKind==JsonValueKind.Object;
        var primary=session.Native.Exact(symbol.Path);
        var args=report.Declaration.List("properties").Where(Parameter).Select(Declaration.Argument).ToArray();
        bool changed=primary!=null&&!primary.Args.SequenceEqual(args);
        string comparison=primary==null?"主映射没有同路径声明":changed?"两份映射的参数或返回值不同":"两份声明的参数与返回值一致";
        var diagnostics=report.Notes.Concat(code.Notes).ToList();
        if(changed)diagnostics.Insert(0,comparison+"，按原生映射分析");
        if(!code.Complete)diagnostics.Insert(0,"当前函数有未覆盖的执行路径");
        NativeTitle.Text=symbol.Display;NativeTitle.ToolTip=symbol.Path;
        NativeSignature.Text=reflected?FormatSignature(symbol.Display,args):"直接调用 · 未绑定反射签名";
        NativeSignature.ToolTip=NativeSignature.Text;
        NativeWarning.Text=string.Join("    ·    ",diagnostics.Take(2));NativeWarning.Visibility=VisibleIf(diagnostics.Count>0);
        NativeWarning.ToolTip=string.Join("\n",diagnostics);
        TargetButtons.Children.Clear();
        for(int i=0;i<report.Targets.Length;i++){
            int targetIndex=i;var target=report.Targets[i];
            var b=new Button{Content=$"{target.Caption}   +{target.Va-backend.ImageBase:X}",ToolTip=target.Evidence,Margin=new Thickness(0,0,8,0)};
            Highlight(b,target==code.Target);b.Click+=async(_,_)=>await ChangeTarget(view,targetIndex);TargetButtons.Children.Add(b);
        }
        PanelTitle.Text="原生函数";PanelSub.Text=code.Target.Evidence;
        items.Clear();
        void Add(string title,string summary,string? detail=null,bool warning=false)=>items.Add(new(title,summary,detail??summary,BlueprintArt.Ink(warning?"#D9AC70":"#BEBEBE")));
        if(reflected)Add("声明对照",comparison,"原生 jmap\n"+NativeSignature.Text+"\n\n主 jmap\n"+(primary==null?"无对应声明":FormatSignature(symbol.Display,primary.Args)),changed);
        Add("当前入口",$"0x{code.Target.Va:X}",code.Target.Evidence+$"\nVA  0x{code.Target.Va:X}\nRVA  0x{code.Target.Va-backend.ImageBase:X}");
        if(reflected)Add("UE 包装入口",symbol.Offset,$"{symbol.Path}\n\n映射基址  0x{backend.DumpBase:X}\n映射入口  0x{backend.DumpBase+symbol.Rva:X}\n映像基址  0x{backend.ImageBase:X}\n静态入口  0x{symbol.Va:X}\n边界  {symbol.Boundary}\n共用声明  {symbol.Aliases}");
        Add("程序与映射",ProgramName.Text,$"{session.Project.ReferenceExe}\n{session.Project.EffectiveNativeMapping}\n\n映射记录的程序  {backend.Source}\n{backend.Summary}\n入口对齐不能证明两个文件属于同一构建。");
        foreach(string note in diagnostics)Add("还原提示",note,null,true);
        foreach(var p in args)Add(p.Name,(p.Return?"返回":p.Output?"输出":p.Ref?"引用":"输入")+" · "+p.Type);
        if(reflected)Add("原生声明",symbol.Path,JsonSerializer.Serialize(report.Declaration,Blueprint.Options));
        if(code.Recovery.Length>0)Add("伪代码还原",code.Recovery[0],string.Join("\n",code.Recovery));
        foreach(var call in code.Assembly.Where(i=>i.Callee.HasValue))Add($"调用 · {call.Address}",$"0x{call.Callee:X}",call.Text);
        FilterChanged(this,null);
        Count.Text=$"{code.Assembly.Length:N0} 条指令    {code.Blocks:N0} 个基本块    {code.Lines.Length:N0} 行伪代码";
        Status.Text=code.Complete?"B2R2    选中一行查看对应指令    Ctrl+F 查找":"B2R2    部分还原，详情见右侧提示";
        syncVm=true;
        try{DisplayLines(view);}finally{syncVm=false;}
        if(view.GraphMode)DrawFlow(view,true);
        if(view.Context&&view.Timeline!=null){VmArgs.Text=view.DraftInputs;PresentVm(view,view.GraphMode);}
    }
    async Task ChangeTarget(NativeView view,int index){
        if(busy||session?.Cpp is not {} backend||active?.Native!=view)return;
        var target=view.Report.Targets[index];if(view.Code.Target==target)return;
        SetBusy(true,"B2R2 · "+target.Caption);
        try{
            if(!view.Cache.TryGetValue(target.Va,out var code)){
                using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                code=await Task.Run(()=>backend.Render(view.Report,index,budget.Token));view.Cache.Add(target.Va,code);
            }
            view.Code=code;view.Selected=0;view.Assembly=code.Lines.Length==0;
            view.Timeline=null;view.Step=0;view.Inputs=view.DraftInputs="";view.Context=view.Overlay=view.PathMode=false;
            RenderNative(view);
        }catch(Exception ex){Status.Text=ex.Message;}
        finally{SetBusy(false);}
    }
    void DisplayLines(NativeView view){
        BestButton.IsEnabled=view.Code.Lines.Length>0;
        RefreshModes(view);
        index=-1;LineOrigin.Text="";CodeList.ItemsSource=view.Lines;
        if(view.Lines.Length==0)return;
        CodeList.SelectedIndex=Math.Clamp(view.Selected,0,view.Lines.Length-1);CodeList.ScrollIntoView(CodeList.SelectedItem);
    }
    void ChangeCode(bool assembly){
        if(active?.Native is not {} view)return;
        view.GraphMode=view.Overlay=false;
        var selected=CodeList.SelectedItem as NativeLine;
        if(FlowScroll.Visibility==Visibility.Visible&&flowSelected is ulong address)selected=new NativeLine(address,"");
        view.Assembly=assembly;view.Selected=selected==null?0:Array.FindIndex(view.Lines,l=>l.Va==selected.Va);
        if(view.Selected<0&&selected!=null&&view.Lines.Length>0){
            var nearest=view.Lines.MinBy(l=>l.Va>selected.Va?l.Va-selected.Va:selected.Va-l.Va);
            view.Selected=Array.IndexOf(view.Lines,nearest);
        }
        DisplayLines(view);
    }
    void CodeSelected(object sender,SelectionChangedEventArgs e){
        if(active?.Native is not {} view||CodeList.SelectedItem is not NativeLine line)return;
        var other=view.Assembly?(view.PathMode&&view.Timeline!=null?view.Timeline.Path:view.Basic?view.Code.Basic:view.Code.Lines):view.Code.Assembly;
        LineOrigin.Text=string.Join("\n",other.Where(l=>l.Va==line.Va).Take(3).Select(l=>l.Address+"    "+l.Text.Trim()));
        if(LineOrigin.Text=="")LineOrigin.Text="此地址没有单独对应的行";
        if(line.Callee is ulong destination)LineOrigin.Text+=$"    Ctrl + 单击 → 0x{destination:X}";
        if(!syncVm&&view.Context&&view.Timeline is {} trace){
            int hit=MatchFrame(trace,view.Step,line.Va);
            if(hit>=0){view.Step=hit;PresentVm(view,false);}
            else Status.Text="此地址没有模拟记录，上下文仍停留在原步骤";
        }
    }
    void FindCode(){
        if(active?.Native is not {} view||string.IsNullOrWhiteSpace(Query.Text))return;
        if(view.GraphMode)ChangeCode(view.Assembly);
        var hits=view.Lines.Select((line,i)=>(line,i)).Where(x=>("0x"+x.line.Address+" "+x.line.Text).Contains(Query.Text.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        if(hits.Length==0){Status.Text="未找到匹配行";return;}
        index=(index+1)%hits.Length;CodeList.SelectedIndex=hits[index].i;CodeList.ScrollIntoView(CodeList.SelectedItem);Status.Text=$"{index+1} / {hits.Length}    {hits[index].line.Address}";
    }
    static string LinesText(NativeView view,IEnumerable<NativeLine> lines)=>string.Join(Environment.NewLine,lines.Select(l=>view.Assembly?l.Address+"    "+l.Text:l.Text));
    void CopyCode(object sender,RoutedEventArgs e){
        if(active?.Native is not {} view)return;
        var lines=view.Lines;
        if(sender==CodeList){var picked=CodeList.SelectedItems.Cast<NativeLine>().ToHashSet(ReferenceEqualityComparer.Instance);lines=lines.Where(picked.Contains).ToArray();}
        try{Clipboard.SetText(LinesText(view,lines));Status.Text=$"已复制 {lines.Length} 行";}
        catch(System.Runtime.InteropServices.COMException){Status.Text="无法访问剪贴板";}
    }
    void LineKeys(object sender,KeyEventArgs e){if(e.Key==Key.C&&Keyboard.Modifiers==ModifierKeys.Control){CopyCode(sender,e);e.Handled=true;}}
    void ExportCode(){
        if(active?.Native is not {} view)return;
        var symbol=view.Report.Symbol;
        var d=new SaveFileDialog{FileName=symbol.Owner+"."+symbol.Name+(view.Assembly?".asm":".cpp"),Filter=view.Assembly?"汇编文本|*.asm":"C++ 伪代码|*.cpp"};
        if(d.ShowDialog(this)!=true)return;
        try{
            var header=$"{(view.Assembly?";":"//")} {symbol.Path} · {view.Code.Target.Caption} · 0x{view.Code.Target.Va:X} · {(view.Code.Complete?"静态还原":"部分还原")}";
            if(view.PathMode&&!view.Assembly)header+=" · 本次模拟路径 · 输入 "+AppliedInputs(view)+" · "+view.Timeline?.PathNote;
            File.WriteAllText(d.FileName,header+Environment.NewLine+LinesText(view,view.Lines));Status.Text="已导出 "+d.FileName;
        }catch(Exception ex){Status.Text=ex.Message;}
    }
}
