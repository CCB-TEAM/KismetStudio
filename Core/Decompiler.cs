namespace KismetStudio;

public sealed partial class Decompiler
{
    readonly Package package;
    readonly J function;
    readonly J[] script;
    readonly ControlFlow flow;
    readonly Dictionary<string,J> locals;
    readonly Dictionary<int,HashSet<string>> writes=new();
    readonly Dictionary<(int,string),Pin> values=new();
    readonly List<(int pc,string name,Pin input)> reads=[];
    readonly Dictionary<int,Node> execution=new();
    readonly Graph graph=new();
    readonly Dictionary<int,Node> resultNodes=new();
    readonly HashSet<int> skip=[];
    readonly Dictionary<int,Loop> loops=new();
    readonly Dictionary<int,int> casts=new();
    readonly Dictionary<int,int> rowChecks=new();
    readonly HashSet<int> sequences=[];
    readonly Dictionary<int,(string key,int source)> loopElements=new();
    readonly bool recover;
    int pc;
    Decompiler(Package package,J function,ControlFlow flow,bool recover,EventBinding? binding=null){
        this.binding=binding;
        this.package=package;this.function=function;this.flow=flow;this.recover=recover;
        script=flow.Code.Where(p=>binding==null||flow.Live.Contains(p.Key)).Select(p=>p.Value).ToArray();
        locals=function.List("ChildProperties").GroupBy(p=>p.Name()).ToDictionary(g=>g.Key,g=>g.First());
        localFlags=locals.ToDictionary(p=>p.Key,p=>p.Value.PropertyBits());
        parameters=(binding?.Wrapper??function).List("ChildProperties").Where(Parameter).Select(Declaration.Argument).ToArray();
        results=binding==null?parameters.Where(p=>p.Output||p.Return).ToArray():[];
        graph.Notes.AddRange(flow.Notes);
    }
    public static Blueprint Run(Package package,string name){
        if(package.Events.Entries.TryGetValue(name,out var ev))return Trace(package,ev);
        var events=package.Events.Entries.Values.Where(e=>e.Dispatcher.Name()==name||name==Events.All).ToArray();
        if(events.Length>0)return Unified(package,name,events);
        J fn=package.Functions.FirstOrDefault(x=>x.Name()==name);
        if(fn.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("找不到函数 "+name);
        var body=fn.List("ScriptBytecode");
        var cfg=new ControlFlow(body,[]);
        if(package.Events.Issues.TryGetValue(name,out var issue))cfg.Notes.Add(issue);
        var expanded=new Decompiler(package,fn,cfg,false).Build();
        var best=new Decompiler(package,fn,cfg,true).Build();
        return new(package.Asset,package.Parent,name,package.Defaults,body.Select(o=>new Op(o.I("StatementIndex"),o.Token(),o.GetRawText())).ToArray(),cfg.Edges,best,expanded);
    }
    Graph Build(){
        if(recover)FindRules();
        AnalyzeSlots();
        pc=binding?.Target??script[0].I("StatementIndex");
        var entry=Make(Pretty(binding?.Name??function.Name()),binding==null?"Entry":"Event",false,binding==null?function.Name():$"{function.Name()} · L{pc}");
        entry.EventName=binding?.Name;
        entry.Out("","Exec");
        foreach(var a in parameters.Where(p=>!p.Output&&!p.Return)){
            var pin=entry.Out(Pretty(a.Name),a.Type,a.Ref);
            if(binding==null)values[(-1,a.Name)]=pin;
            else foreach(var (slot,param) in binding.Frame)if(param==a.Name)values[(-1,slot)]=pin;
        }
        if(binding!=null){
            var dispatch=flow.Edges.First(e=>e.Arm=="Dispatch");
            foreach(var s in script.TakeWhile(s=>s.I("StatementIndex")!=dispatch.From)){
                if(s.Token() is not ("PushExecutionFlow" or "Nothing" or "Tracepoint" or "WireTracepoint"))throw new InvalidDataException("分派前存在额外逻辑，无法安全合并");
                skip.Add(s.I("StatementIndex"));
            }
            skip.Add(dispatch.From);
            if(recover)foreach(var ret in script.Where(s=>s.Token()=="Return"&&s.Rhs().Token()=="Nothing"))skip.Add(ret.I("StatementIndex"));
        }
        foreach(var s in script){
            pc=s.I("StatementIndex");
            if(skip.Contains(pc))continue;
            Statement(s);
        }
        foreach(var (offset,(key,source)) in loopElements){
            if(values.TryGetValue((source,"$element"),out var item))Define(offset,key,item);
        }
        foreach(var (at,name,input) in reads){
            var where=flow.Definition(at,name,writes)??-1;
            if(!values.TryGetValue((where,name),out var from)){
                pc=at;
                var getter=Make(Pretty(name),"Get",false,name+" · 无唯一到达定义");
                from=getter.Out(Pretty(name),input.Type);
                if(IsTemp(name))graph.Notes.Add($"L{at} 保留未合并变量 {name}");
            }
            Link(from,input);
        }
        ConnectResults();
        if(recover){FoldOutputInitializers();FoldTemporaries();}
        ConnectControl(entry);
        foreach(var node in graph.Nodes)Operators.Style(node);
        Arrange.Apply(graph);
        return graph;
    }
    // Keep the clear operation attached to the exact out-parameter that overwrites it.
    void FoldOutputInitializers(){
        foreach(var (i,op) in flow.Code){
            if(op.Token()!="SetArray"||op.List("Elements").Length!=0)continue;
            string key=op.At("AssigningProperty").Var();int next=Next(i);
            if(!IsTemp(key)||!values.TryGetValue((i,key),out var old)||!values.ContainsKey((next,key))||
               !resultNodes.TryGetValue(next,out var call)||!flow.In[next].All(e=>e.From==i)||graph.Wires.Any(w=>w.From==old.Id))continue;
            var temp=graph.Nodes.FirstOrDefault(n=>n.Outputs.Contains(old));
            if(temp==null||temp.Executable)continue;
            graph.Nodes.Remove(temp);call.Offsets.Add(i);
        }
    }
    Node Make(string title,string kind,bool exec=false,string detail=""){
        var n=new Node{Id=$"n{pc}_{graph.Nodes.Count}",Kind=kind,Title=title,Offsets=[pc],Detail=detail};
        graph.Nodes.Add(n);
        if(exec){
            n.In("","Exec");
            if(kind is not ("Return" or "Branch" or "Loop" or "Sequence" or "Dispatch" or "SwitchEnum"))n.Out("","Exec");
            execution[pc]=n;
        }
        return n;
    }
    void Define(int offset,string key,Pin pin){
        if(key=="")return;
        if(!writes.TryGetValue(offset,out var set))writes[offset]=set=[];
        set.Add(key);values[(offset,key)]=pin;
    }
    void Link(Pin a,Pin b,string role=""){
        string type=a.Type=="?"||a.Type=="Object"?b.Type:a.Type;
        var e=new Edge(a.Id,b.Id,type,role);
        if(!graph.Wires.Contains(e))graph.Wires.Add(e);
    }
    string Infer(J x,string hint="?"){
        var inner=x.Inner();string k=inner.Token();
        string t=k switch {
            "LocalVariable" or "LocalOutVariable" or "InstanceVariable" or "DefaultVariable"=>TypeOf(inner.At("Variable").At("Property")),
            "StructMemberContext"=>package.Field(inner.At("Property")),
            "StructConst"=>StructType(inner,hint),
            "SwitchValue" when hint=="?"=>SelectType(inner),
            "True" or "False"=>"Bool", "StringConst" or "UnicodeStringConst"=>"String", "IntOne" or "IntZero"=>"Int",
            "Self"=>"Object "+package.Asset,"ObjectConst"=>inner.At("Value").S("ObjectName").StartsWith("Class'")?"Class":"Object",
            _ when k.EndsWith("Const")=>k[..^5],_=>"?"};
        if(t=="?"&&k is "LocalVariable" or "LocalOutVariable"&&locals.TryGetValue(inner.Var(),out var prop))t=TypeOf(prop);
        if(t=="?"&&inner.Var()!="")t=package.Field(inner.At("Variable"));
        return t=="?"?hint:t;
    }
    static bool Constant(J x)=>x.Token()!="StructConst"&&x.Token().EndsWith("Const")||x.Token() is "True" or "False" or "Self" or "IntZero" or "IntOne" or "NoObject" or "NoInterface";
    void Input(Node n,string label,J expr,string hint="?",bool reference=false){
        string type=Infer(expr,hint);
        if(Constant(expr)){n.In(label,type,Literal(expr),reference);return;}
        var pin=n.In(label,type,"",reference);
        string name=expr.Var();
        if(expr.Token() is "LocalVariable" or "LocalOutVariable" && ((IsTemp(name)&&!IsMutable(name))||values.ContainsKey((-1,name)))){
            reads.Add((pc,name,pin));return;
        }
        var source=Value(expr,type);
        if(source!=null)Link(source,pin);
    }
    Pin? Value(J expr,string type){
        var x=expr.Inner();string k=x.Token();
        if(x.At("Parameters").ValueKind==JsonValueKind.Array&&x.At("Function").ValueKind!=JsonValueKind.Undefined)return Call(expr,type,true);
        switch(k){
            case "LocalVariable":case "LocalOutVariable":case "InstanceVariable":case "DefaultVariable":case "StructMemberContext":{
                string name=k=="StructMemberContext"?x.At("Property").Name():x.Var();
                var g=Make(k=="DefaultVariable"?"Get Class Defaults":Pretty(name),"Get",false,name);
                if(expr.Token()!=k)Input(g,k=="DefaultVariable"?"Class":"Target",expr.At("ObjectExpression"));
                if(k=="StructMemberContext")Input(g,"Struct",x.At("StructExpression"));
                return g.Out(Pretty(name),type);
            }
            case "StructConst":return MakeStruct(x,type);
            case "SwitchValue":return SelectValue(x,type);
            case "DynamicCast":case "MetaCast":case "Cast":case "ObjToInterfaceCast":case "InterfaceToObjCast":case "CrossInterfaceCast":{
                string target=x.At("InterfaceClass").Name();
                var n=Make(target==""?Pretty(x.S("ConversionType")):"Cast To "+Pretty(target),"Cast",casts.ContainsKey(pc),k);
                if(casts.TryGetValue(pc,out int last)){n.Out("Cast Failed","Exec");n.Offsets=graph.Folds.First(f=>f.Owned.Contains(pc)).Owned.ToList();}
                Input(n,"Object",x.At("Target"));
                return n.Out(target==""?"Result":"As "+Pretty(target),type);
            }
            case "ArrayGetByRef":{
                var n=Make("GET (ref)","Pure");Input(n,"Array",x.At("ArrayVariable"));Input(n,"Index",x.At("ArrayIndex"));return n.Out("Item",type);
            }
            case "Nothing":case "":return null;
            default:{
                var n=Make(Constant(expr)?"Literal":"EX_"+k,Constant(expr)?"Pure":"Opaque",false,k);
                if(Constant(expr))n.In("",type,Literal(expr));else graph.Notes.Add($"L{pc} 未展开表达式 {k}");
                return n.Out("Value",type);
            }
        }
    }
    static string SlotLabel(string slot,string stem){
        // Only a synthetic CallFunc output can lose an allocator suffix. Never trim declared pins.
        var label=slot[stem.Length..];
        int suffix=label.LastIndexOf('_');
        return suffix>0&&int.TryParse(label.AsSpan(suffix+1),out _)?label[..suffix]:label;
    }
    Pin? Call(J expr,string retType,bool wantsResult){
        J call=expr.Inner(), receiver=expr.At("ObjectExpression");
        string name=expr.Func();
        var sig=package.Resolve(expr,Infer(receiver));
        bool pure=sig?.Pure??(call.Token()=="CallMath"||name is "GetJSONArray" or "IsChinaISBN" or "Get Is Server Config" or "GetCardFunctions" or "Array_Length" or "Array_Get" or "Array_Contains" or "Map_Find");
        bool latent=flow.Out[pc].Any(t=>t.Arm=="Latent")&&expr.Inner().List("Parameters").Any(p=>p.At("Struct").Name()=="LatentActionInfo");
        if(latent)pure=false;
        if(name is "SpawnObject" or "Array_Add" or "Map_Add" or "Map_Keys" or "Map_Values" or "GetDataTableRowFromName" or "GetActorOfClass")pure=false;
        string title=name switch {"SpawnObject"=>"Construct Object from Class","Array_Get"=>"GET", "Map_Find"=>"Find", "Array_Length"=>"Length", "Array_Add" or "Map_Add"=>"Add", "BooleanAND"=>"AND", "BooleanOR"=>"OR", "Less_IntInt"=>"<", "Add_IntInt"=>"+", "GetDataTableRowFromName"=>"Get Data Table Row", _=>Pretty(name)};
        var node=Make(title,pure?"Pure":"Call",!pure,sig?.Id??call.At("Function").Name()+" · 推断签名");
        var symbol=call.At("Function");
        if(sig?.Id.StartsWith("/Script/",StringComparison.OrdinalIgnoreCase)==true)node.NativePath=sig.Id;
        else if(sig==null&&symbol.Name().Contains(':')&&symbol.S("ObjectPath").StartsWith("/Script/",StringComparison.OrdinalIgnoreCase))
            node.NativePath=symbol.S("ObjectPath").Split('.')[0]+"."+symbol.Name();
        node.Declaration=sig?.Origin;node.TargetFile=sig?.File;node.TargetFunction=sig?.File==null?null:name;
        if(latent){node.Kind="Latent";node.Outputs[0]=node.Outputs[0] with{Label="Completed"};node.Out("Then","Exec");}
        if(rowChecks.ContainsKey(pc)){
            node.Outputs[0]=node.Outputs[0] with{Label="Row Found"};node.Out("Row Not Found","Exec");node.Offsets.Add(rowChecks[pc]);
        }
        if(receiver.ValueKind==JsonValueKind.Object&&!receiver.At("Value").Name().StartsWith("Default__"))Input(node,"Target",receiver);
        var pars=sig?.Args.Where(a=>!a.Return).ToArray()??[];
        var args=call.List("Parameters");
        for(int i=0;i<args.Length;i++){
            var arg=args[i];if(latent&&arg.At("Struct").Name()=="LatentActionInfo")continue;var spec=pars.ElementAtOrDefault(i);string v=arg.Var();
            string stem="CallFunc_"+name.Replace(' ','_')+"_";
            bool output=spec?.Output??(v.StartsWith(stem)&&!v.Contains("ReturnValue")&&IsTemp(v));
            string label=Pretty(spec?.Name??(output?SlotLabel(v,stem):"Arg "+i));
            if(arg.Token()=="Self"&&spec?.Name.Contains("WorldContext",StringComparison.OrdinalIgnoreCase)==true)continue;
            if(output){
                var pin=node.Out(label,Infer(arg,spec?.Type??"?"));
                if(arg.Token() is "LocalVariable" or "LocalOutVariable")Define(pc,v,pin);
            }else Input(node,label,arg,spec?.Type??"?",spec?.Ref==true);
        }
        resultNodes[pc]=node;
        if(rowChecks.ContainsKey(pc))return null;
        if(wantsResult)return node.Out(name=="Map_Find"?"Found":"Return Value",retType=="?"?sig?.Args.FirstOrDefault(p=>p.Return)?.Type??"?":retType);
        return null;
    }
}
