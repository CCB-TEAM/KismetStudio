using System.Text.Json;
using System.Text.Json.Nodes;
using static Wire;

// Reuse the memory-mapped object index. No second 60+ MB reflection DOM.
sealed partial class Jmap
{
    internal string SourceImage=>sourceName;
    internal ulong? DumpBase=>original;
    internal IEnumerable<(string Path,ulong Address)> EnumerateFunctions(CancellationToken ct){
        foreach(var pair in functions){
            foreach(string path in pair.Value){
                ct.ThrowIfCancellationRequested();
                using var doc=Read(path);
                if(Str(doc.RootElement,"function_flags").Split('|',StringSplitOptions.TrimEntries).Any(f=>f is "Native" or "FUNC_Native"))
                    yield return (path,pair.Key);
            }
        }
    }
    internal JsonElement Declaration(string key){using var doc=Read(key);return doc.RootElement.Clone();}
}

namespace KismetStudio.Native
{
    public sealed record NativeSymbol(string Path,ulong Va,ulong Rva,string Boundary,int Aliases){
        public string Name=>Path.Split(':').Last();
        public string Owner=>Path.Split(':')[0].Split('.').Last();
        public string Display=>Owner+"::"+Name;
        public string Offset=>$"+{Rva:X8}";
    }
    public sealed record NativeLine(ulong Va,string Text,ulong? Callee=null,string? CalleeName=null){public string Address=>$"{Va:X}";}
    public sealed record NativeTarget(ulong Va,string Caption,string Evidence,bool Proven=false);
    public sealed record NativeReport(NativeSymbol Symbol,NativeTarget[] Targets,int Preferred,JsonElement Declaration,string[] Notes);
    public sealed record NativeCode(NativeTarget Target,NativeLine[] Lines,NativeLine[] Assembly,int Blocks,bool Complete,string[] Notes){
        public NativeBlock[] Flow {get;init;}=[];
        public NativeLine[] Basic {get;init;}=[];
        public string[] Recovery {get;init;}=[];
    }

    // One serialized analysis context per project. The only roots are reflected native methods.
    public sealed partial class NativeWorkspace : IDisposable
    {
        readonly Image image;
        readonly Jmap map;
        readonly Dictionary<string,NativeSymbol> index=new(StringComparer.OrdinalIgnoreCase);
        public NativeSymbol[] Symbols {get;}
        public string Source=>map.SourceImage;
        public ulong ImageBase=>image.Base;
        public ulong DumpBase=>map.DumpBase!.Value;
        public string Summary {get;}
        public string? Warning {get;}
        public NativeWorkspace(string exe,string mapping,CancellationToken ct){
            image=new Image(exe);
            try{
                if(image.IsDll)throw new InvalidDataException("请选择 Win64 主程序");
                map=new Jmap(image,mapping,ct);
                if(map.DumpBase is null or 0)throw new InvalidDataException("原生 jmap 缺少 image_base_address");
                var boundaries=new Dictionary<ulong,string>();
                foreach(var (path,va) in map.EnumerateFunctions(ct)){
                    if(!boundaries.TryGetValue(va,out string? boundary))boundaries[va]=boundary=image.Boundary(va);
                    index.Add(path,new(path,va,va-image.Base,boundary,map.Candidates(va).Count));
                }
                Symbols=index.Values.OrderBy(s=>s.Path,StringComparer.OrdinalIgnoreCase).ToArray();
                int aligned=boundaries.Values.Count(b=>b=="runtime-entry");
                int interior=boundaries.Values.Count(b=>b=="inside-function");
                Summary=$"{Symbols.Length:N0} 个原生函数 · {aligned:N0} / {boundaries.Count:N0} 个地址对齐函数入口 · {interior:N0} 个落在函数内部";
                List<string> warnings=[];
                if(!string.Equals(Path.GetFileName(Source),Path.GetFileName(exe),StringComparison.OrdinalIgnoreCase))warnings.Add("映射记录的程序名与参考文件名不一致");
                if(Symbols.Length==0)warnings.Add("未找到可执行区段内的原生函数");
                else if(aligned==0||interior>aligned/4)warnings.Add("函数入口匹配率偏低，请核对原生映射的构建版本");
                Warning=warnings.Count==0?null:string.Join(" · ",warnings);
            }catch{map?.Dispose();image.Dispose();throw;}
        }
        public NativeSymbol? Find(string path)=>index.GetValueOrDefault(path);
        public NativeReport Resolve(string path,CancellationToken ct){
            var symbol=Find(path)??throw new InvalidDataException("原生映射中没有可定位的同路径函数 · "+path);
            var va=symbol.Va;
            if(symbol.Boundary=="inside-function")throw new InvalidDataException("映射地址落在另一函数内部，已停止解析。请核对参考 EXE 与原生 jmap");
            var declaration=map.Declaration(symbol.Path);
            List<string> notes=[];
            if(Warning!=null)notes.Add(Warning);
            if(symbol.Aliases>1)notes.Add($"{symbol.Aliases} 个声明共用此入口，已按所选路径读取签名");
            bool bounded=symbol.Boundary=="runtime-entry";
            if(!bounded)notes.Add("无展开表入口，仅按可执行区段中的映射地址尝试还原");
            List<NativeTarget> targets=[new(va,"UE 包装入口",bounded?"jmap 地址与 PE 运行时函数入口一致":"仅匹配可执行区段")];
            if(bounded){
                try{
                    var wrapper=map.FunctionAt(va,symbol.Path);
                    var info=Element(UeLower.Unwrap(image,map,new(){["va"]=Hex(va),["ue_method"]=symbol.Path},ct));
                    var edges=info.GetProperty("edges").EnumerateArray().GroupBy(e=>Address(e.GetProperty("targetVa").GetString()!)).ToArray();
                    foreach(var group in edges.Take(24)){
                        ct.ThrowIfCancellationRequested();
                        if(group.Key==va||image.Boundary(group.Key) is "not-code" or "inside-function")continue;
                        var edge=group.First();
                        bool proven=false;
                        if(group.Count()==1&&wrapper?.Result is {Size:1 or 2 or 4 or 8} result&&info.GetProperty("complete").GetBoolean()){
                            try{proven=UeLower.ReturnsCall(image,va,group.Key,result.Size,wrapper.IsStatic,ct);}
                            catch(Exception e) when(Recoverable(e)){notes.Add("返回值追踪未完成 · "+e.Message);}
                        }
                        string hint=proven?"调用结果写入 UE 返回槽，并覆盖所有正常返回":edge.GetProperty("receiver").GetBoolean()?"帧更新后直接调用，接收者与包装入口相同":"帧更新后的直接调用，可能为辅助函数";
                        string sites=string.Join(", ",group.Select(e=>e.GetProperty("site").GetString()));
                        targets.Add(new(group.Key,proven?"返回值来源":"候选调用 "+targets.Count,hint+" · "+sites,proven));
                    }
                    if(edges.Length>24)notes.Add("仅列出前 24 个直接调用目标");
                }catch(Exception e) when(Recoverable(e)){notes.Add("未能分析包装入口 · "+e.Message);}
            }
            int preferred=Warning==null&&targets.Count(t=>t.Proven)==1?targets.FindIndex(t=>t.Proven):0;
            if(preferred==0)notes.Add("当前默认展示 UE 包装入口。内联、虚调用和辅助调用可能无法单独还原");
            return new(symbol,targets.ToArray(),preferred,declaration,notes.ToArray());
        }
        static bool Recoverable(Exception e)=>e is not (OutOfMemoryException or OperationCanceledException);
        public NativeCode Render(NativeReport report,int targetIndex,CancellationToken ct){
            var target=report.Targets[targetIndex];ulong va=target.Va;
            var options=new JsonObject{["va"]=Hex(va),["limit"]=512,["length"]=65536,["timeout_ms"]=4000};
            var graph=ControlFlow.Discover(image,options,ct,ceiling:image.FunctionRange(va)?.End);
            var blocks=BuildBlocks(graph);
            var assembly=blocks.SelectMany(b=>b.Body).OrderBy(i=>i.Va).ToArray();
            var calls=assembly.Where(i=>i.Callee.HasValue).ToDictionary(i=>i.Va);
            if(assembly.Length==0)throw new InvalidDataException("B2R2 未能解码入口 · "+Hex(va));
            List<string> notes=[];
            foreach(var exit in graph.Exits.Take(12))notes.Add($"未覆盖出口 {Hex(exit.Key)} · {exit.Value}");
            var basic=BasicCode(graph,calls,ct);
            bool typed=target.Proven&&Warning==null;
            if(Warning!=null)notes.Add("参考文件匹配有疑问，未应用基于地址的类型推断");
            if(typed){options["wrapper"]=Hex(report.Symbol.Va);options["ue_method"]=report.Symbol.Path;}
            options["readable"]=true;options["high_level"]=true;options["ast"]=true;
            options["inline_small"]=true;options["inline_cost"]=16;
            var wrapper=targetIndex==0&&Warning==null&&report.Declaration.ValueKind==JsonValueKind.Object?WrapperPrototype(report):null;
            for(int pass=0;pass<3;pass++){
                ct.ThrowIfCancellationRequested();
                try{
                    var data=Decompiler.Render(image,options,Warning==null?map:null,ct,null,wrapper).Data;
                    var code=data.GetProperty("code").GetString()!.Split('\n');
                    var lineVa=data.GetProperty("lineVa");
                    if(lineVa.GetArrayLength()!=code.Length||code.All(string.IsNullOrWhiteSpace))throw new InvalidDataException("没有可用的伪代码行映射");
                    var lines=code.Select((line,i)=>LinkedLine(Address(lineVa[i].GetString()!),line,calls)).ToArray();
                    bool complete=graph.Exits.Count==0&&data.GetProperty("complete").GetBoolean()&&data.GetProperty("instructions").GetInt32()==assembly.Length;
                    int fallback=data.GetProperty("features").GetProperty("fallback").GetInt32();
                    if(fallback>0)notes.Add($"{fallback} 处保留底层指令");
                    return new(target,lines,assembly,graph.Blocks.Count,complete,notes.ToArray()){
                        Flow=blocks,Basic=basic,Recovery=RecoveryDetails(data,wrapper!=null)};
                }catch(Exception e) when(Recoverable(e)){
                    options["inline_small"]=false;wrapper=null;
                    if(typed){typed=false;options.Remove("wrapper");options.Remove("ue_method");notes.Add("签名推断不可用 · "+e.Message);continue;}
                    if(pass==0){options["high_level"]=false;options["readable"]=false;notes.Add("使用寄存器级伪代码 · "+e.Message);continue;}
                    if(pass==1){options["limit"]=160;options["readable"]=false;options["high_level"]=false;notes.Add("已缩小分析范围 · "+e.Message);continue;}
                    notes.Add("伪代码生成失败 · "+e.Message);
                }
            }
            return new(target,basic,assembly,graph.Blocks.Count,false,notes.ToArray()){Flow=blocks,Basic=basic};
        }
        public void Dispose(){map.Dispose();image.Dispose();}
    }
}
