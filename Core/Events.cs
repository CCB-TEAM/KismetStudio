namespace KismetStudio;

public record EventSource(string Name,string Dispatcher,int Target,int CallOffset,Op[] Wrapper){
    public int[] Sites {get;init;}=[];
    public List<Transfer> Transfers {get;init;}=[];
}
internal record EventBinding(J Wrapper,J Dispatcher,int Target,int CallOffset,Dictionary<string,string> Frame){
    public string Name=>Wrapper.Name();
    public EventSource Source=>new(Name,Dispatcher.Name(),Target,CallOffset,Wrapper.List("ScriptBytecode").Select(x=>new Op(x.I("StatementIndex"),x.Token(),x.GetRawText())).ToArray());
}
internal sealed class Events
{
    public const string All="EventGraph";
    public readonly Dictionary<string,EventBinding> Entries=new();
    public readonly Dictionary<string,string> Issues=new();
    public Events(Package package){
        var dispatchers=package.Functions.Where(x=>x.Name().StartsWith("ExecuteUbergraph_",StringComparison.OrdinalIgnoreCase))
            .GroupBy(x=>x.Name()).ToDictionary(g=>g.Key,g=>g.First());
        if(dispatchers.Count==0)return;
        var targets=dispatchers.ToDictionary(k=>k.Key,k=>k.Value.List("ScriptBytecode").Select(x=>x.I("StatementIndex")).ToHashSet());
        foreach(var fn in package.Functions){
            if(dispatchers.ContainsKey(fn.Name()))continue;
            var code=fn.List("ScriptBytecode");
            var calls=code.Where(x=>dispatchers.ContainsKey(x.Func())).ToArray();
            if(calls.Length==0)continue;
            var call=calls[0];var uber=dispatchers[call.Func()];
            var name=fn.Name();
            var owner=call.Inner().At("Function").Name().Split(':');
            if((owner.Length>1&&owner[0]!=package.Asset)||call.Token()!=call.Inner().Token()&&call.At("ObjectExpression").Token()!="Self")continue;
            int pos=Array.IndexOf(code,call);
            var parameter=call.Inner().List("Parameters").FirstOrDefault();
            var dispatch=uber.List("ScriptBytecode").FirstOrDefault(x=>x.Token()=="ComputedJump");
            bool wrapper=calls.Length==1&&code.Take(pos).All(x=>x.Token() is "LetValueOnPersistentFrame" or "Nothing" or "Tracepoint" or "WireTracepoint")
                &&code.Skip(pos+1).All(x=>x.Token() is "Return" or "EndOfScript" or "Nothing" or "Tracepoint" or "WireTracepoint");
            if(!wrapper||!int.TryParse(Literal(parameter),out int target)||!targets[call.Func()].Contains(target)||dispatch.Token()==""){
                Issues[name]="入口或包装逻辑无法确定，保留原调用";continue;
            }
            var frame=new Dictionary<string,string>();
            foreach(var op in code.Take(pos).Where(x=>x.Token()=="LetValueOnPersistentFrame")){
                string slot=op.At("DestinationProperty").Name(),param=op.At("AssignmentExpression").Var();
                if(slot==""||param==""||!fn.List("ChildProperties").Any(p=>p.Name()==param&&Parameter(p)&&Declaration.Argument(p) is {Output:false,Return:false})){wrapper=false;break;}
                frame[slot]=param;
            }
            if(!wrapper){Issues[name]="持久帧参数无法确认，保留包装函数";continue;}
            Entries[name]=new(fn,uber,target,call.I("StatementIndex"),frame);
        }
    }
}

public sealed partial class Decompiler
{
    readonly EventBinding? binding;
    static Blueprint Trace(Package package,EventBinding ev){
        var body=ev.Dispatcher.List("ScriptBytecode");
        var cfg=new ControlFlow(body,[ev.Target],ev.Dispatcher.Name());
        if(!cfg.Live.Contains(ev.Target)||!cfg.Edges.Any(e=>e.Arm=="Dispatch"&&e.To==ev.Target))
            throw new InvalidDataException($"{ev.Name} 的入口 L{ev.Target} 不可达");
        var best=new Decompiler(package,ev.Dispatcher,cfg,true,ev).Build();
        var raw=new Decompiler(package,ev.Dispatcher,cfg,false,ev).Build();
        var ops=body.Where(s=>cfg.Live.Contains(s.I("StatementIndex"))).Select(x=>new Op(x.I("StatementIndex"),x.Token(),x.GetRawText())).ToArray();
        return new(package.Asset,package.Parent,ev.Name,package.Defaults,ops,cfg.Edges,best,raw){Events=[ev.Source]};
    }
    static Blueprint Unified(Package pkg,string name,EventBinding[] entries){
        Graph best=new(),raw=new();List<EventSource> sources=[];
        var ops=new Dictionary<int,Op>();HashSet<Transfer> edges=[];
        foreach(var ev in entries.OrderBy(e=>e.Target)){
            try{
                var trace=Trace(pkg,ev);
                sources.Add(ev.Source with{Sites=trace.Script.Select(s=>s.Offset).ToArray(),Transfers=trace.Flow});
                foreach(var op in trace.Script)ops.TryAdd(op.Offset,op);
                edges.UnionWith(trace.Flow);
                Merge(best,trace.Recommended,ev.Name);Merge(raw,trace.Expanded,ev.Name);
            }catch(Exception ex) when(ex is not OutOfMemoryException){best.Notes.Add(ev.Name+" · "+ex.Message);raw.Notes.Add(ev.Name+" · "+ex.Message);}
        }
        foreach(var issue in pkg.Events.Issues){best.Notes.Add(issue.Key+" · "+issue.Value);raw.Notes.Add(issue.Key+" · "+issue.Value);}
        foreach(var graph in new[]{best,raw}){Coalesce(graph);Arrange.Apply(graph);}
        return new(pkg.Asset,pkg.Parent,name,pkg.Defaults,ops.Values.OrderBy(o=>o.Offset).ToArray(),edges.ToList(),best,raw){Events=sources};
    }
    public static Blueprint Extract( Blueprint all,string eventName){
        var source=all.Events.First(e=>e.Name==eventName);
        var sites=source.Sites.ToHashSet();
        Graph Filter(Graph g){
            var nodes=g.Nodes.Where(n=>n.Scopes.Contains(eventName)).ToList();
            var pins=nodes.SelectMany(n=>n.Inputs.Concat(n.Outputs)).Select(p=>p.Id).ToHashSet();
            var separate=new Graph{Nodes=nodes,Wires=g.Wires.Where(e=>pins.Contains(e.From)&&pins.Contains(e.To)).ToList(),
                Folds=g.Folds.Where(f=>f.Owned.All(sites.Contains)).ToList(),Notes=g.Notes.Where(n=>n.StartsWith(eventName+" · ")).ToList()};
            var copy=JsonSerializer.Deserialize<Graph>(JsonSerializer.Serialize(separate))!;
            Arrange.Apply(copy);return copy;
        }
        return new(all.Asset,all.Parent,eventName,all.Defaults,all.Script.Where(o=>sites.Contains(o.Offset)).ToArray(),source.Transfers,Filter(all.Recommended),Filter(all.Expanded)){Events=[source]};
    }
    static void Merge(Graph dest,Graph from,string name){
        string prefix="e"+dest.Nodes.Count+"_";
        foreach(var n in from.Nodes){
            n.Id=prefix+n.Id;n.Scopes.Add(name);
            n.Inputs=n.Inputs.Select(p=>p with{Id=prefix+p.Id}).ToList();n.Outputs=n.Outputs.Select(p=>p with{Id=prefix+p.Id}).ToList();
            dest.Nodes.Add(n);
        }
        dest.Wires.AddRange(from.Wires.Select(w=>w with{From=prefix+w.From,To=prefix+w.To}));
        dest.Notes.AddRange(from.Notes.Select(n=>name+" · "+n));dest.Folds.AddRange(from.Folds);
    }
    // Partition equal source sites by their data producers and outgoing control behavior.
    // Multiple incoming exec paths may share a tail. Different return stacks or data origins split it.
    static void Coalesce(Graph g){
        if(g.Nodes.Count==0)return;
        var owners=g.Owners();var outgoing=g.Wires.Where(w=>w.Type=="Exec").ToLookup(w=>owners[w.From]);
        var data=g.Wires.Where(w=>w.Type!="Exec").ToLookup(w=>owners[w.To]);
        var group=new Dictionary<Node,int>();
        void Assign(IEnumerable<IGrouping<string,Node>> partitions){int i=0;foreach(var part in partitions){foreach(var n in part)group[n]=i;i++;}}
        Assign(g.Nodes.GroupBy(n=>n.Kind=="Event"?n.Id:string.Join("/",n.Offsets)+"|"+n.Kind+"|"+n.Detail+"|"+n.Title+"|"+string.Join('|',n.Inputs.Concat(n.Outputs).Select(p=>p.Type+":"+p.Label+":"+p.Value))));
        string Key(Node n)=>group[n]+";"+string.Join(',',outgoing[n].Select(e=>e.From.Split('.')[1]+":"+group[owners[e.To]]+":"+e.Role))+";"+
            string.Join(',',data[n].Select(e=>e.To.Split('.')[1]+":"+group[owners[e.From]]+":"+e.From.Split('.')[1]));
        while(true){int before=group.Values.Distinct().Count();var parts=g.Nodes.GroupBy(Key).ToArray();if(parts.Length==before)break;Assign(parts);}
        Dictionary<string,string> redirect=[];List<Node> retained=[];
        foreach(var part in g.Nodes.GroupBy(n=>group[n])){
            var first=part.First();retained.Add(first);
            foreach(var n in part.Skip(1))first.Scopes.UnionWith(n.Scopes);
            foreach(var n in part.Skip(1))foreach(var (oldPin,newPin) in n.Inputs.Concat(n.Outputs).Zip(first.Inputs.Concat(first.Outputs)))redirect[oldPin.Id]=newPin.Id;
        }
        g.Nodes=retained;g.Wires=g.Wires.Select(w=>w with{From=redirect.GetValueOrDefault(w.From,w.From),To=redirect.GetValueOrDefault(w.To,w.To)}).Distinct().ToList();
        g.Folds=g.Folds.DistinctBy(f=>(f.Rule,string.Join(',',f.Owned))).ToList();
    }
}
