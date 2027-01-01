namespace KismetStudio;
public sealed partial class Decompiler
{
    void Statement(J x){
        string op=x.Token();
        if(enumSwitches.TryGetValue(pc,out var plan)){EmitEnumSwitch(plan);return;}
        if(loops.TryGetValue(pc,out var loop)){
            var n=Make("For Each Loop","Loop",true,"StandardMacros · 推断");
            n.Offsets=loop.Owned.ToList();
            n.Out("Loop Body","Exec");
            pc=loop.Owned.First(i=>At(i).Rhs().Func()=="Array_Length");
            Input(n,"Array",loop.Array);
            pc=loop.Start;
            Define(pc,"$element",n.Out("Array Element",Infer(loop.Array).Replace("[]","")));
            Define(pc,loop.Index,n.Out("Array Index","Int"));
            n.Out("Completed","Exec");return;
        }
        if(op.StartsWith("Let")){
            var lhs=x.At("Variable");var inner=lhs.Inner();var rhs=x.Rhs();
            string v=inner.Token()=="StructMemberContext"?inner.At("Property").Name():inner.Var();
            string type=Infer(lhs,Infer(rhs));
            if(TempWrite(x)&&!IsMutable(v)){
                if(rhs.Token() is "LocalVariable" or "LocalOutVariable" && IsTemp(rhs.Var())){
                    var copy=Make("Copy","Pure",false,v);Input(copy,"Value",rhs,type);Define(pc,v,copy.Out("Result",type));return;
                }
                var result=Value(rhs,type);
                if(result!=null)Define(pc,v,result);
                return;
            }
            var n=Make("Set "+Pretty(v),"Set",true,v);
            if(lhs.Token()!=inner.Token())Input(n,"Target",lhs.At("ObjectExpression"));
            if(inner.Token()=="StructMemberContext")Input(n,"Struct",inner.At("StructExpression"),"?",true);
            Input(n,Pretty(v),rhs,type);var written=n.Out("",type);
            if(lhs.Token() is "LocalVariable" or "LocalOutVariable"&&results.Any(p=>p.Name==v))Define(pc,v,written);
            return;
        }
        switch(op){
            case "JumpIfNot":case "PopExecutionFlowIfNot":{
                var n=Make("Branch","Branch",true,op);n.Out("True","Exec");n.Out("False","Exec");Input(n,"Condition",x.At("BooleanExpression"),"Bool");break;
            }
            case "SetArray":case "SetSet":case "SetMap":{
                var lhs=x.At("AssigningProperty");string name=lhs.Var();
                bool temp=lhs.Token()=="LocalVariable"&&IsTemp(name);var n=Make((temp?"Make ":"Set ")+op[3..],temp?"Pure":"Set",!temp,name);
                if(!temp)Input(n,"Target",lhs,"?",true);
                int j=0;foreach(var arg in x.List("Elements"))Input(n,"["+(j++)+"]",arg);
                var output=n.Out(op[3..],Infer(lhs));
                if(lhs.Token() is "LocalVariable" or "LocalOutVariable")Define(pc,name,output);break;
            }
            case "Return":EmitReturn(x);break;
            case "PushExecutionFlow":{
                if(sequences.Contains(pc)){
                    var n=Make("Sequence","Sequence",true,"推断 · 栈恢复");n.Out("Then 0","Exec");n.Out("Then 1","Exec");
                }else if(!recover)Make("Push  L"+x.I("PushingAddress"),"Flow",true);
                break;
            }
            case "Jump":case "PopExecutionFlow":if(!recover)Make(op=="Jump"?"Jump  L"+x.I("CodeOffset"):"Resume Flow","Flow",true);break;
            case "ComputedJump":{
                var n=Make("Entry Dispatch","Dispatch",true);Input(n,"Entry Point",x.At("CodeOffsetExpression"));
                foreach(var t in flow.Out[pc].DistinctBy(t=>t.To))n.Out("L"+t.To,"Exec");break;
            }
            case "EndOfScript":case "Nothing":break;
            default:
                if(x.Func()!="")Call(x,"?",false);
                else {Make("EX_"+op,"Opaque",true);graph.Notes.Add($"L{pc} 保留 {op}");}break;
        }
    }
    bool IsMutable(string name)=>mutable.Contains(name);
    readonly HashSet<string> mutable=[];
    void ConnectControl(Node entry){
        var blocked=loops.Values.Select(l=>l.Latch).Concat(sequences.Select(i=>flow.Code[i].I("PushingAddress"))).ToHashSet();
        // Walk across pure evaluations with the matching continuation stack, stopping at the next exec pin.
        void Walk(Pin output,int start,string? stack,string role){
            var q=new Queue<(int,string?)>();q.Enqueue((start,stack));var seen=new HashSet<(int,string?)>();
            while(q.TryDequeue(out var s)&&seen.Count<10000){
                if(!seen.Add(s))continue;
                if(execution.TryGetValue(s.Item1,out var n)){
                    Link(output,n.Inputs[0],role);continue;
                }
                foreach(var t in flow.Out[s.Item1]){
                    if(s.Item2!=null&&t.Stack!=s.Item2)continue;
                    if(blocked.Contains(t.To)&&t.After.Length<t.Stack.Length)continue;
                    q.Enqueue((t.To,t.After));
                }
            }
        }
        if(binding==null)Walk(entry.Outputs[0],script[0].I("StatementIndex"),"","Entry");
        else foreach(var t in flow.Edges.Where(t=>t.Arm=="Dispatch"&&t.To==binding.Target))Walk(entry.Outputs[0],t.To,t.After,"Event");
        foreach(var (at,n) in execution){
            if(enumSwitches.TryGetValue(at,out var plan)){
                for(int i=0;i<plan.Arms.Length;i++){
                    var arm=plan.Arms[i];
                    foreach(var transfer in arm.Transfers){
                        if(blocked.Contains(transfer.To)&&transfer.After.Length<transfer.Stack.Length)continue;
                        Walk(n.Outputs[i],transfer.To,transfer.After,arm.Role);
                    }
                }
                continue;
            }
            if(loops.TryGetValue(at,out var l)){
                Walk(n.Outputs[0],l.Body,null,"Body");
                bool popped=l.Owned.Any(i=>At(i).Token()=="PopExecutionFlowIfNot");
                if(!popped||!blocked.Contains(l.Exit))Walk(n.Outputs[^1],l.Exit,null,"Completed");
                continue;
            }
            if(sequences.Contains(at)){
                Walk(n.Outputs[0],flow.Next(at),null,"Then 0");Walk(n.Outputs[1],flow.Code[at].I("PushingAddress"),null,"Then 1");continue;
            }
            int last=casts.GetValueOrDefault(at,rowChecks.GetValueOrDefault(at,at));
            foreach(var t in flow.Out[last]){
                if(blocked.Contains(t.To)&&t.After.Length<t.Stack.Length)continue;
                Pin? p=n.Kind=="Dispatch"?n.Outputs.Find(p=>p.Label=="L"+t.To):n.Outputs.Where(p=>p.Type=="Exec").ElementAtOrDefault(n.Kind=="Latent"?(t.Arm=="Latent"?0:1):t.Arm=="False"?1:0);
                if(p!=null)Walk(p,t.To,t.After,t.Arm);
            }
        }
    }
}
