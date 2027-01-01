using KismetStudio.Native;
using System.Windows.Controls;
using System.Windows.Input;
using System.Globalization;

namespace KismetStudio;
public partial class StudioWindow
{
    bool syncVm;
    static int MatchFrame(VmTimeline trace,int current,ulong va){
        if((uint)current<trace.Frames.Length&&trace.Frames[current].Va==va)return current;
        return Array.FindIndex(trace.Frames,f=>f.Va==va);
    }
    static string AppliedInputs(NativeView view){
        var args=ParseInputs(view.Inputs);
        return string.Join("    ",new[]{"RCX","RDX","R8","R9"}.Select((name,i)=>
            name+"="+(args.ElementAtOrDefault(i) is ulong n?$"0x{n:X}":"?")));
    }
    void UpdateVmSummary(NativeView view){
        bool path=!view.GraphMode&&!view.Assembly&&view.PathMode;
        bool overlay=view.GraphMode&&view.Overlay;
        VmSummary.Visibility=VisibleIf(view.Timeline!=null&&(path||overlay||view.Context));
        if(VmSummary.Visibility!=Visibility.Visible||view.Timeline is not {} trace)return;
        VmPending.Visibility=VisibleIf(view.Inputs!=view.DraftInputs);
        VmApplied.Text="模拟输入    "+AppliedInputs(view)+(path?"    ·    "+trace.PathNote:overlay?$"    ·    {trace.Frames.Length} 步":"");
        VmApplied.ToolTip=VmApplied.Text+"\n"+trace.Stop;
    }
    void EditVmArgs(object sender,TextChangedEventArgs e){
        if(active?.Native is not {Context:true} view)return;
        view.DraftInputs=VmArgs.Text;UpdateVmSummary(view);
    }
    static ulong?[] ParseInputs(string text){
        var parts=text.Replace('，',',').Split(',',StringSplitOptions.TrimEntries)
            .SelectMany(p=>p==""?new[]{"?"}:p.Split(' ',StringSplitOptions.RemoveEmptyEntries)).ToArray();
        if(parts.Length>4)throw new FormatException("只接受 RCX、RDX、R8、R9 四个输入");
        return parts.Select<string,ulong?>(p=>{
            if(p=="?")return null;
            bool hex=p.StartsWith("0x",StringComparison.OrdinalIgnoreCase);
            if(ulong.TryParse(hex?p[2..]:p,hex?NumberStyles.HexNumber:NumberStyles.None,CultureInfo.InvariantCulture,out ulong n))return n;
            throw new FormatException("输入应为无符号整数、0x 十六进制或 ?");
        }).ToArray();
    }
    async Task<bool> LoadVm(NativeView view,bool rerun=false){
        if(busy||session?.Cpp is not {} backend)return false;
        if(rerun||view.Timeline==null){
            SetBusy(true,"B2R2 · 记录当前函数的模拟路径");
            try{
                string input=rerun?VmArgs.Text:view.Inputs;
                var args=ParseInputs(input);
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var trace=await Task.Run(()=>backend.Observe(view.Code,args,limit.Token));
                if(trace.Frames.Length==0)throw new InvalidDataException(trace.Stop);
                view.DraftInputs=view.Inputs=input;view.Timeline=trace;view.Step=0;
                if(view.PathMode){view.PathMode=trace.Path.Length>0;view.Selected=0;DisplayLines(view);}
            }catch(Exception ex){Status.Text=ex.Message;return false;}
            finally{SetBusy(false);}
        }
        if(PanelCol.ActualWidth==0)TogglePane(this,new());
        if(!view.Context||rerun)VmArgs.Text=view.DraftInputs;
        view.Context=true;Filter.Clear();RefreshModes(view);
        return true;
    }
    async void InspectVm(object s,RoutedEventArgs e){
        if(active?.Native is not {} v)return;
        if(v.Context){CloseVm(s,e);return;}
        if(!await LoadVm(v))return;
        ulong? selected=v.GraphMode?flowSelected:(CodeList.SelectedItem as NativeLine)?.Va;
        if(selected is ulong va){
            int match=MatchFrame(v.Timeline!,v.Step,va);
            if(match>=0)v.Step=match;
        }
        PresentVm(v,true);
    }
    void CloseVm(object s,RoutedEventArgs e){
        if(active?.Native is not {} v)return;
        v.DraftInputs=VmArgs.Text;v.Context=false;Filter.Clear();RenderNative(v);
    }
    async void RunVm(object s,RoutedEventArgs e){
        if(active?.Native is not {} v||!await LoadVm(v,true))return;
        if(v.GraphMode){v.Overlay=true;DrawFlow(v,true);}
        PresentVm(v,true);
    }
    void VmArgsKey(object s,KeyEventArgs e){if(e.Key==Key.Enter){e.Handled=true;RunVm(s,e);}}
    async void ShowVmFlow(object s,RoutedEventArgs e){
        if(active?.Native is not {} v||!await LoadVm(v))return;
        v.GraphMode=v.Overlay=true;DrawFlow(v,true);PresentVm(v,true);
    }
    async void ShowPathCode(object s,RoutedEventArgs e){
        if(active?.Native is not {} v||!await LoadVm(v))return;
        PresentVm(v,false);
        if(v.Timeline!.Path.Length>0){v.PathMode=true;ChangeCode(false);}
        Status.Text=v.Timeline.PathNote;
    }
    void VmPrevious(object s,RoutedEventArgs e)=>VmSlider.Value=Math.Max(0,VmSlider.Value-1);
    void VmNext(object s,RoutedEventArgs e)=>VmSlider.Value=Math.Min(VmSlider.Maximum,VmSlider.Value+1);
    void SeekVm(object sender,RoutedPropertyChangedEventArgs<double> e){
        if(syncVm||active?.Native is not {Context:true,Timeline:{} trace} v)return;
        v.Step=Math.Clamp((int)e.NewValue,0,trace.Frames.Length-1);PresentVm(v,true);
    }
    void VmRegisters(object s,RoutedEventArgs e)=>ChooseSection(0);
    void VmStack(object s,RoutedEventArgs e)=>ChooseSection(1);
    void VmMemory(object s,RoutedEventArgs e)=>ChooseSection(2);
    void VmIr(object s,RoutedEventArgs e)=>ChooseSection(3);
    void ChooseSection(int section){if(active?.Native is {} view){view.Section=section;PresentVm(view,false);}}
    void PresentVm(NativeView view,bool follow){
        if(syncVm||view.Timeline is not {} trace)return;
        syncVm=true;
        try{
            var frame=trace.Frames[view.Step];
            VmControls.Visibility=Visibility.Visible;
            VmSlider.Maximum=trace.Frames.Length-1;VmSlider.Value=view.Step;
            var buttons=new[]{RegMode,StackMode,MemoryMode,IrMode};
            for(int i=0;i<buttons.Length;i++)Highlight(buttons[i],i==view.Section);
            PanelTitle.Text=$"{view.Step+1} / {trace.Frames.Length}    0x{frame.Va:X}";
            string state=frame.Stop??(frame.Next is ulong next?$"→ 0x{next:X}":"未提交");
            PanelSub.Text=frame.Instruction+"    "+state;PanelSub.ToolTip=PanelSub.Text;
            items.Clear();
            IEnumerable<VmCell> cells=view.Section switch{
                1=>frame.Stack,
                2=>frame.Accesses,
                3=>frame.Ir.Select((line,i)=>new VmCell($"LowUIR  {i}",line,line)),
                _=>frame.Registers.OrderByDescending(r=>r.Changed)
            };
            foreach(var c in cells)items.Add(new(c.Name,c.Value,c.Name+"\n"+c.Value+"\n\n"+c.Detail,BlueprintArt.Ink(c.Changed?"#D9AC70":"#ACACAC")));
            if(items.Count==0)items.Add(new("此步没有记录",state,state,BlueprintArt.Ink("#ABABAB")));
            items.Add(new("模拟终点",trace.Stop,$"{trace.Stop}\n{trace.IrCount:N0} 个 IR 步骤\n输入  {AppliedInputs(view)}\n{trace.PathNote}",BlueprintArt.Ink("#D9AC70")));
            FilterChanged(this,null);
            if(view.GraphMode){SelectFlowInstruction(frame.Va,follow);LineOrigin.Text=$"{frame.Va:X}    {frame.Instruction}    {state}";}
            else if(follow){
                int i=Array.FindIndex(view.Lines,l=>l.Va==frame.Va);
                if(i>=0){CodeList.SelectedIndex=i;CodeList.ScrollIntoView(CodeList.SelectedItem);}
                else{CodeList.SelectedIndex=-1;LineOrigin.Text=$"{frame.Va:X}    {frame.Instruction}    当前视图无独立行";}
            }
            Status.Text="VM 终点    "+trace.Stop;
        }finally{syncVm=false;}
    }
}
