namespace KismetStudio;

public sealed partial class Decompiler
{
    // A slot may be reused many times. Require a single reaching write per read, not per name.
    void AnalyzeSlots(){
        var sites=script.Where(x=>x.Token().StartsWith("Let")&&TempWrite(x)&&Dest(x).StartsWith("Temp_"))
            .GroupBy(Dest).ToDictionary(g=>g.Key,g=>g.ToArray());
        if(!recover){foreach(var (name,defs) in sites)if(defs.Length>1)mutable.Add(name);return;}
        if(sites.Count==0)return;
        var assignments=new Dictionary<int,HashSet<string>>();
        foreach(var (name,defs) in sites){
            if(defs.Any(d=>d.Rhs().Var()==name))mutable.Add(name);
            foreach(var d in defs)assignments[d.I("StatementIndex")]=[name];
        }
        var used=new HashSet<int>();
        void Visit(J term,int at,bool address=false,J context=default){
            if(term.ValueKind==JsonValueKind.Array){foreach(var child in term.EnumerateArray())Visit(child,at,address);return;}
            if(term.ValueKind!=JsonValueKind.Object)return;
            if(term.Token() is "LocalVariable" or "LocalOutVariable"){
                string name=term.Var();if(!sites.ContainsKey(name)||mutable.Contains(name))return;
                var def=flow.Definition(at,name,assignments);
                if(address||term.Token()=="LocalOutVariable"||def==null||def==at)mutable.Add(name);
                else used.Add(def.Value);
                return;
            }
            foreach(var field in term.EnumerateObject()){
                if(field.Name is "Owner" or "Property" or "ResolvedOwner" or "RValuePointer")continue;
                if(field.Name=="Parameters"&&field.Value.ValueKind==JsonValueKind.Array){
                    var parameters=term.List("Parameters");
                    var spec=parameters.Any(p=>sites.ContainsKey(p.Var()))?package.Resolve(context.ValueKind==JsonValueKind.Object?context:term)?.Args.Where(p=>!p.Return).ToArray():null;
                    for(int i=0;i<parameters.Length;i++){
                        var arg=parameters[i];var param=spec?.ElementAtOrDefault(i);
                        Visit(arg,at,address||sites.ContainsKey(arg.Var())&&(param==null||param.Ref||param.Output));
                    }
                }else Visit(field.Value,at,address||field.Name is "AssigningProperty" or "ArrayVariable",
                    field.Name=="ContextExpression"?term:default);
            }
        }
        foreach(var s in script){
            int at=s.I("StatementIndex");
            if(assignments.ContainsKey(at))Visit(s.Rhs(),at);else Visit(s,at);
        }
        foreach(var (name,defs) in sites)if(defs.Any(s=>!used.Contains(s.I("StatementIndex"))))mutable.Add(name);
    }

    void FoldTemporaries(){
        var owners=graph.Owners();
        var literals=new List<Node>();
        foreach(var node in graph.Nodes.Where(n=>n.Kind=="Pure"&&n.Inputs.Count==1&&n.Outputs.Count==1).ToArray()){
            int at=node.Offsets[0];var op=At(at);var slot=Dest(op);
            if(!TempWrite(op)||!values.TryGetValue((at,slot),out var result)||result.Id!=node.Outputs[0].Id)continue;
            if(node.Title=="Literal"&&Constant(op.Rhs())){literals.Add(node);continue;}
            if(node.Title!="Copy"||node.Detail!=slot||op.Rhs().Token()!="LocalVariable"||!CanCopy(op.Rhs().Var())||IsMutable(slot))continue;
            var from=graph.Wires.FirstOrDefault(e=>e.To==node.Inputs[0].Id);
            if(from==null||from.From==result.Id||owners[from.From].Kind=="Get"&&owners[from.From].Detail.Contains("无唯一"))continue;
            var sourcePin=owners[from.From].Outputs.FirstOrDefault(p=>p.Id==from.From);
            if(sourcePin==null||sourcePin.Ref||sourcePin.Type!=result.Type||sourcePin.Type=="?"||sourcePin.Type.EndsWith("[]")||
               sourcePin.Type.StartsWith("Map<")||sourcePin.Type.StartsWith("Set<"))continue;
            var uses=graph.Wires.Where(e=>e.From==result.Id).ToList();
            if(uses.Count==0||uses.Any(e=>owners[e.To]==owners[from.From]||owners[e.To].Inputs.Any(p=>p.Id==e.To&&p.Ref)))continue;
            foreach(var e in uses){
                var sink=owners[e.To];
                if(!sink.Offsets.Contains(at))sink.Offsets.Add(at);
                graph.Wires.Remove(e);graph.Wires.Add(e with{From=from.From});
            }
            graph.Wires.Remove(from);graph.Nodes.Remove(node);
            graph.Folds.Add(new("Copy",[at],"临时副本接回原始输出",[slot,"唯一来源","按值使用"]));
        }
        foreach(var node in literals){
            int at=node.Offsets[0];var op=At(at);var prop=op.At("Variable").At("Variable").At("Property");
            var uses=graph.Wires.Where(e=>e.From==node.Outputs[0].Id).ToArray();
            if(uses.Length==0||uses.Any(e=>owners[e.To].Inputs.Any(p=>p.Id==e.To&&p.Ref)))continue;
            string label=package.EnumLabel(prop.At("Enum"),Literal(op.Rhs()));
            foreach(var edge in uses){
                var sink=owners[edge.To];int index=sink.Inputs.FindIndex(p=>p.Id==edge.To);
                sink.Inputs[index]=sink.Inputs[index] with{Value=label};
                foreach(int offset in node.Offsets)if(!sink.Offsets.Contains(offset))sink.Offsets.Add(offset);
                graph.Wires.Remove(edge);
            }
            graph.Nodes.Remove(node);
            graph.Folds.Add(new("Literal",[at],"常量写入输入引脚",[Dest(op),"唯一到达定义",label]));
        }
    }
}
