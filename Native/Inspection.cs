using System.Text.Json;
using System.Text.Json.Nodes;
using static Wire;

namespace KismetStudio.Native;

public sealed record NativeArc(ulong To,string Kind);
public sealed record NativeBlock(ulong Start,NativeLine[] Body,NativeArc[] Next,string End){
    public ulong Tail=>Body[^1].Va;
}

public sealed partial class NativeWorkspace
{
    static Prototype WrapperPrototype(NativeReport report)=>new(
        report.Symbol.Owner+"::exec"+report.Symbol.Name,"void",0,
        [new("context","UObject*",8,false),new("frame","FFrame*",8,false),new("result","void*",8,false)],
        Hex(report.Symbol.Va));

    static string[] RecoveryDetails(JsonElement data,bool wrapper){
        List<string> rows=[];
        if(wrapper)rows.Add("按 UE 原生包装约定标注 context、frame 和 result");
        var features=data.GetProperty("features");
        foreach(var (key,title) in new[]{("loops","循环"),("diamonds","条件分支"),("induction","归纳变量")})
            if(features.TryGetProperty(key,out var count)&&count.ValueKind==JsonValueKind.Number&&count.TryGetInt32(out int n)&&n>0)rows.Add($"{title}   {n}");
        if(data.TryGetProperty("optimization",out var opt)&&opt.ValueKind==JsonValueKind.Object){
            foreach(var p in opt.EnumerateObject()){
                if(p.Value.ValueKind!=JsonValueKind.Array||p.Name is not ("rewrites" or "summaries" or "folds"))continue;
                foreach(var fact in p.Value.EnumerateArray().Take(32)){
                    if(fact.ValueKind!=JsonValueKind.Object||!fact.TryGetProperty("kind",out var kind))continue;
                    string location=fact.TryGetProperty("site",out var site)?site.ToString():"";
                    rows.Add($"{kind}   {location}");
                }
            }
        }
        return rows.Distinct().ToArray();
    }
    string? CalleeName(ulong target){
        var names=image.KnownNames(target)
            .Concat(image.ExportName(target) is string export?[export]:Array.Empty<string>())
            .Concat(Warning==null?map.Candidates(target):[]).Distinct().Take(2).ToArray();
        return names.Length==1?string.Join("::",names[0].Split('.').Last()
            .Split(':',StringSplitOptions.RemoveEmptyEntries).Select(PointerFlow.Identifier)):null;
    }
    NativeBlock[] BuildBlocks(ControlFlow.Graph graph){
        var result=new List<NativeBlock>();
        var local=graph.Blocks.Select(b=>b.Start).ToHashSet();
        foreach(var b in graph.Blocks){
            var last=b.Body[^1];var lines=new List<NativeLine>();
            foreach(var ins in b.Body){
                ulong? callee=null;
                if(ins.Target is ulong dest&&(ins.IsCall||ins.Branch&&!ins.Conditional&&!local.Contains(dest)&&image.Boundary(dest)=="runtime-entry")&&
                   image.Boundary(dest) is "runtime-entry" or "unknown")callee=dest;
                lines.Add(new(ins.Address,ins.Text,callee,callee is ulong va?CalleeName(va):null));
            }
            var arcs=b.Next.Select((dest,k)=>new NativeArc(dest,last.Conditional?(k==0?"跳转":"顺序"):last.Branch?"跳转":"继续")).ToArray();
            string end=last.IsReturn?"返回":graph.Exits.TryGetValue(last.Address,out var reason)?reason:arcs.Length==0?"出口未解析":"";
            result.Add(new(b.Start,lines.ToArray(),arcs,end));
        }
        return result.ToArray();
    }
    static NativeLine LinkedLine(ulong va,string text,Dictionary<ulong,NativeLine> calls)=>
        calls.TryGetValue(va,out var site)?site with{Text=text}:new(va,text);
    NativeLine[] BasicCode(ControlFlow.Graph g,Dictionary<ulong,NativeLine> calls,CancellationToken ct){
        try{
            var options=new JsonObject{["va"]=Hex(g.Entry),["limit"]=512,["length"]=65536,["timeout_ms"]=4000,["ast"]=true,["high_level"]=false};
            var raw=Decompiler.Render(image,options,null,ct).Data;
            var lines=raw.GetProperty("code").GetString()!.Split('\n');var sites=raw.GetProperty("lineVa");
            if(lines.Length==sites.GetArrayLength()&&lines.Any(l=>l.Length>0))
                return lines.Select((l,i)=>LinkedLine(Address(sites[i].GetString()!),l,calls)).ToArray();
        }catch(Exception e) when(Recoverable(e)){}
        return g.Blocks.SelectMany(b=>b.Body).Select(i=>{
            ct.ThrowIfCancellationRequested();
            try{return LinkedLine(i.Address,i.Pseudo(),calls);}catch(Exception e) when(Recoverable(e)){return LinkedLine(i.Address,"asm("+i.Text+");",calls);}
        }).ToArray();
    }
    public NativeReport Follow(NativeCode caller,ulong destination,CancellationToken ct){
        if(!caller.Assembly.Any(i=>i.Callee==destination)||image.Boundary(destination) is "not-code" or "inside-function")
            throw new InvalidDataException("未确认该调用目标");
        var paths=map.Candidates(destination).Where(index.ContainsKey).Distinct().ToArray();
        if(paths.Length==1&&Warning==null){
            var known=Resolve(paths[0],ct);return known with{Preferred=0};
        }
        string label=$"sub_{destination:x}";
        var symbol=new NativeSymbol("local.Image:"+label,destination,destination-image.Base,image.Boundary(destination),paths.Length);
        var target=new NativeTarget(destination,"直接调用",$"来自 {Hex(caller.Target.Va)} 的已解码调用目标");
        return new(symbol,[target],0,default,paths.Length>1?["此入口有多个反射名称，未选择签名"]:[]);
    }
}
