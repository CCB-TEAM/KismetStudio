using KismetStudio.Native;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using static KismetStudio.StudioProject;

namespace KismetStudio;
public partial class StudioWindow
{
    readonly List<(DocumentTab Tab,NativeCode Code,NativeLine Site)> callHistory=[];
    static readonly Regex Lex=new("""//.*|/\*.*?\*/|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|\b(?:0[xX][0-9a-fA-F]+|\d+(?:\.\d+)?)[uUlLfF]*\b|[a-zA-Z_]\w*(?:::\w+)*|\s+|.""",RegexOptions.Compiled|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(80));
    static readonly HashSet<string> Keywords=["if","else","do","switch","case","break","continue","for","while","return","goto","default","throw","asm","call","true","false","nullptr","const","static","new","delete","sizeof"];
    static readonly HashSet<string> Types=["auto","void","char","int","long","unsigned","float","double","bool","unknown","int32","int64","uint8","uint16","uint32","uint64","size_t","FFrame","UObject","FString","FName"];
    static readonly Regex RegName=new(@"^(?:[er]?[abcd]x|[abcd][hl]|[er]?(?:sp|bp|si|di|ip)|r(?:[89]|1[0-5])[dwb]?|[xyz]mm\d+|[zocsap]f)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    // Template construction can attach DataContextChanged after the initial context was inherited.
    void LoadCodeLine(object sender,RoutedEventArgs e){
        if(sender is TextBlock block)RenderCodeLine(block,block.DataContext as NativeLine);
    }
    void ColorCode(object sender,DependencyPropertyChangedEventArgs e){
        if(sender is TextBlock {IsLoaded:true} block)RenderCodeLine(block,e.NewValue as NativeLine);
    }
    void RenderCodeLine(TextBlock block,NativeLine? line){
        block.Inlines.Clear();block.ToolTip=null;
        if(line==null)return;
        WriteTokens(block,line,active?.Native?.Assembly==true);
    }
    static void WriteTokens(TextBlock block,NativeLine line,bool asm){
        if(line.Text.Length>4096){block.Text=line.Text;return;}
        bool first=true,linked=false;
        try{
            foreach(Match match in Lex.Matches(line.Text)){
                string word=match.Value;
                bool call=line.Text.AsSpan(match.Index+word.Length).TrimStart().StartsWith("(")&&(char.IsLetter(word[0])||word[0]=='_')&&!Keywords.Contains(word);
                bool mnemonic=asm&&first&&!char.IsWhiteSpace(word[0]);
                string ink=word.StartsWith("//")||word.StartsWith("/*")?"#909690":word[0] is '"' or '\''?"#C2CBAC":
                    Keywords.Contains(word)||mnemonic?"#D9AC70":char.IsDigit(word[0])?"#C9BCAD":Types.Contains(word)||RegName.IsMatch(word)?"#ABC0C4":call?"#F0EFEA":"#D7D7D7";
                var run=new Run(word){Foreground=BlueprintArt.Ink(ink)};
                if(call||mnemonic||Keywords.Contains(word))run.FontWeight=FontWeights.SemiBold;
                if(!linked&&line.Callee is ulong dest&&IsCallToken(word,call,asm,dest,line.CalleeName)){
                    linked=true;run.Tag=dest;
                    run.TextDecorations=TextDecorations.Underline;run.Cursor=Cursors.Hand;run.ToolTip=$"Ctrl + 单击   0x{dest:X}";
                }
                block.Inlines.Add(run);if(!string.IsNullOrWhiteSpace(word))first=false;
            }
        }catch(RegexMatchTimeoutException){block.Text=line.Text;}
    }
    static bool IsCallToken(string word,bool call,bool asm,ulong dest,string? name){
        // Only a decoded direct call or tail transfer has a callee. B2R2 may render a relative operand.
        if(asm)return char.IsDigit(word[0]);
        if(!call)return false;
        if(word.Equals($"sub_{dest:x}",StringComparison.OrdinalIgnoreCase))return true;
        return name!=null&&(word==name||name.EndsWith("::"+word,StringComparison.Ordinal));
    }
    static bool HitCall(TextBlock? block,NativeLine line,MouseButtonEventArgs e){
        if(block==null||!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)||line.Callee is not ulong va)return false;
        var run=e.OriginalSource as Run;
        if(run==null&&e.OriginalSource==block)
            run=block.GetPositionFromPoint(e.GetPosition(block),false)?.Parent as Run;
        return run?.Tag is ulong dest&&dest==va;
    }
    async void CodeClick(object sender,MouseButtonEventArgs e){
        if(sender is not TextBlock {DataContext:NativeLine line} block||!HitCall(block,line,e))return;
        e.Handled=true;await FollowCall(line);
    }
    async Task FollowCall(NativeLine site){
        if(busy||session?.Cpp is not {} backend||active is not {Native:{} view} origin||site.Callee is not ulong va)return;
        if(va==view.Code.Target.Va){JumpLine(va);return;}
        SetBusy(true,$"还原调用目标  0x{va:X}");
        try{
            var current=view.Code;
            var next=tabs.Find(tab=>tab.Native?.Code.Target.Va==va);
            if(next==null){
                using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var result=await Task.Run(()=>{
                    var report=backend.Follow(current,va,limit.Token);
                    return new NativeView(report,backend.Render(report,report.Preferred,limit.Token));
                });
                next=new(NativeFile,null,null,null,result);tabs.Add(next);
            }
            callHistory.Add((origin,current,site));if(callHistory.Count>64)callHistory.RemoveAt(0);
            Activate(next);
        }catch(Exception ex){Status.Text=ex.Message;}
        finally{SetBusy(false);}
    }
    void BackCall(object sender,RoutedEventArgs e){
        if(callHistory.Count==0){Status.Text="没有之前的调用点";return;}
        var item=callHistory[^1];callHistory.RemoveAt(callHistory.Count-1);
        var view=item.Tab.Native!;
        if(view.Code!=item.Code){view.Code=item.Code;view.Timeline=null;view.Step=0;view.Inputs=view.DraftInputs="";view.Context=view.PathMode=view.Overlay=false;}
        if(active==item.Tab)RenderNative(view);else Activate(item.Tab);
        JumpLine(item.Site.Va);
    }
    void JumpLine(ulong address){
        if(active?.Native is not {} view)return;
        view.GraphMode=view.Overlay=false;
        int found=Array.FindIndex(view.Lines,l=>l.Va==address);
        if(found<0){view.Assembly=true;found=Array.FindIndex(view.Lines,l=>l.Va==address);}
        view.Selected=Math.Max(0,found);DisplayLines(view);CodeList.Focus();
    }
    void RefreshModes(NativeView view){
        CodeList.Visibility=VisibleIf(!view.GraphMode);
        FlowScroll.Visibility=FlowTools.Visibility=VisibleIf(view.GraphMode);
        Highlight(FlowTextButton,view.FlowPseudo);
        VmControls.Visibility=VisibleIf(view.Context);
        UpdateVmSummary(view);
        Highlight(BestButton,!view.GraphMode&&!view.Assembly);Highlight(RawButton,!view.GraphMode&&view.Assembly);
        Highlight(StaticGraphButton,view.GraphMode&&!view.Overlay);Highlight(VmGraphButton,view.GraphMode&&view.Overlay);
        Highlight(VmInspectButton,view.Context);Highlight(RecoveredButton,!view.GraphMode&&!view.Basic&&!view.PathMode&&!view.Assembly);
        Highlight(BasicButton,!view.GraphMode&&view.Basic&&!view.PathMode&&!view.Assembly);Highlight(VmPathButton,!view.GraphMode&&view.PathMode&&!view.Assembly);
        BackCallButton.IsEnabled=callHistory.Count>0;
    }
    void UseRecovered(object s,RoutedEventArgs e){if(active?.Native is {} v){v.Basic=v.PathMode=false;ChangeCode(false);}}
    void UseBasic(object s,RoutedEventArgs e){if(active?.Native is {} v){v.Basic=true;v.PathMode=false;ChangeCode(false);}}
}
