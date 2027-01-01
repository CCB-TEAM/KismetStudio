using Psychokinesis.Engine;
using System.Diagnostics;
using static Wire;

namespace KismetStudio.Native;

public sealed record VmCell(string Name,string Value,string Detail,bool Changed=false);
public sealed record VmFrame(ulong Va,ulong? Next,string Instruction,string[] Ir,VmCell[] Registers,VmCell[] Stack,VmCell[] Accesses,string? Stop);
public sealed record VmTimeline(VmFrame[] Frames,string Stop,long IrCount,NativeLine[] Path,string PathNote);

public sealed partial class NativeWorkspace
{
    static string ShowWord(Word? w)=>w==null?"?":w.Concrete?Hex(w.Value):w.Known==0?"?":$"{Hex(w.Value & w.Known)} / {Hex(w.Known)}";
    static string Explain(Word? w)=>w==null?"未提供":$"{w.Bits} bit · {(Origin)w.Source}\n已知位  {Hex(w.Known)}\n{w.Formula}";
    static VmCell ValueCell(string name,Word? before,Word? after){
        bool changed=!Equals(before,after);
        var description=changed?$"执行前  {ShowWord(before)}\n{Explain(before)}\n\n执行后  {ShowWord(after)}\n{Explain(after)}":Explain(before);
        return new(name,changed?$"{ShowWord(before)} → {ShowWord(after)}":ShowWord(before),description,changed);
    }
    static readonly string[] Registers=["RAX","RBX","RCX","RDX","RSI","RDI","RBP","RSP","R8","R9","R10","R11","R12","R13","R14","R15","ZF","CF","SF","OF","PF"];
    static Dictionary<ulong,Word> StackWindow(State state,Vm vm){
        Dictionary<ulong,Word> window=[];
        if(state.Registers.GetValueOrDefault("RSP") is not {Concrete:true} rsp)return window;
        for(ulong k=0;k<8;k++){
            ulong address=rsp.Value+8*k;
            if(address-State.Stack>0x10000-8)break;
            window[address]=vm.Mem.Read(address,64);
        }
        return window;
    }
    // Capture instruction boundaries only. Never infer a machine edge from an intermediate LowUIR condition.
    public VmTimeline Observe(NativeCode code,ulong?[] args,CancellationToken token){
        if(args.Length>4)throw new ArgumentException("最多四个寄存器输入");
        var profile=new ExecutionProfile();
        var state=new State{Entry=code.Target.Va,Pc=code.Target.Va,Profile=profile};
        var vm=new Vm(image,state,()=>state.Pages.Count);
        string[] abi=["RCX","RDX","R8","R9"];
        vm.Init([]);
        for(int i=0;i<args.Length;i++)if(args[i] is ulong input)vm.Put(abi[i],Memory.Num(input,64,Origin.Input));
        var allowed=code.Assembly.Select(i=>i.Va).ToHashSet();
        List<VmFrame> frames=[];string stop="达到 512 条指令上限";
        var clock=Stopwatch.StartNew();
        var irCache=new Dictionary<ulong,string[]>();
        while(frames.Count<512){
            token.ThrowIfCancellationRequested();
            ulong pc=state.Pc;
            if(!allowed.Contains(pc)){stop="离开当前函数 · "+Hex(pc);break;}
            var ins=image.Decode(pc);int startAccess=profile.Accesses.Count;
            var before=state.Registers.Where(p=>!p.Key.StartsWith('#')).ToDictionary();
            var stack=StackWindow(state,vm);
            if(!irCache.TryGetValue(pc,out var ir))irCache.Add(pc,ir=Enumerable.Range(0,ins.Count).Select(ins.Line).ToArray());
            long commits=state.Completed;int steps=0;
            string? reason=null;
            if(ins.IsCall)reason="调用边界 · 未进入被调函数";
            while(reason==null&&state.Completed==commits){
                if(++steps>1024||clock.ElapsedMilliseconds>3000){reason="达到模拟预算";break;}
                vm.Run(1,100,1,null,token);
                if(state.Stop!="BudgetExhausted")reason=state.Stop;
            }
            token.ThrowIfCancellationRequested();
            bool committed=state.Completed>commits;
            // An unsupported instruction may have produced partial writes. Do not label them as a committed state.
            var after=committed?state.Registers:before;
            var registers=Registers.Concat(before.Keys).Concat(after.Keys).Where(n=>!n.StartsWith('#')).Distinct()
                .Select(name=>ValueCell(name,before.GetValueOrDefault(name),after.GetValueOrDefault(name))).ToArray();
            var post=committed?StackWindow(state,vm):stack;
            var slots=stack.Keys.Union(post.Keys).Order().Select(a=>ValueCell(Hex(a),stack.GetValueOrDefault(a),post.GetValueOrDefault(a))).ToArray();
            var access=profile.Accesses.Skip(startAccess).Select(a=>new VmCell((a.Write?"写 ":"读 ")+Hex(a.Address),
                a.Value is ulong value?Hex(value):"?",$"{a.Bits} bit · {(Origin)a.Source}"+(committed?"":" · 指令未提交"),a.Write)).ToArray();
            if(committed&&state.Pc==State.Sentinel)reason="函数返回";
            else if(committed&&!allowed.Contains(state.Pc))reason="离开当前函数 · "+Hex(state.Pc);
            else if(reason=="SymbolicBranch")reason="分支条件未知 · "+state.Events.LastOrDefault()?.Value?.Formula;
            else if(!committed&&reason!=null&&!ins.IsCall)reason+=$" · IR {state.Ir}";
            frames.Add(new(pc,committed?state.Pc:null,ins.Text,ir,registers,slots,access,reason));
            if(reason!=null){stop=reason;break;}
        }
        NativeLine[] path=[];
        string pathNote="没有可简化的已提交分支";
        if(profile.Steps.Count>0&&!profile.Full&&!state.Truncated){
            try{
                // Keep the static CFG intact. Specialize only when every committed visit agrees.
                var options=new System.Text.Json.Nodes.JsonObject{["va"]=Hex(code.Target.Va),["limit"]=512,["length"]=65536,
                    ["readable"]=true,["high_level"]=true,["ast"]=true,["timeout_ms"]=4000};
                var data=Decompiler.Render(image,options,Warning==null?map:null,token,state).Data;
                var codeText=data.GetProperty("code").GetString()!.Split('\n');var va=data.GetProperty("lineVa");
                var calls=code.Assembly.Where(i=>i.Callee.HasValue).ToDictionary(i=>i.Va);
                if(codeText.Length==va.GetArrayLength()&&codeText.Any(t=>t.Length>0)){
                    path=codeText.Select((l,i)=>LinkedLine(Address(va[i].GetString()!),l,calls)).ToArray();
                    int removed=data.GetProperty("trace").GetProperty("removedBlocks").GetInt32();
                    pathNote=$"本次输入 · 简化 {removed} 个基本块 · 未观测的条件仍保留";
                }
            }catch(Exception e) when(Recoverable(e)){path=[];pathNote="路径伪代码不可用 · "+e.Message;}
        }
        return new(frames.ToArray(),stop,state.Steps,path,pathNote);
    }
}
