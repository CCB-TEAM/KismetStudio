using Props = CUE4Parse.UE4.Objects.UObject.EPropertyFlags;

namespace KismetStudio;

public sealed partial class Decompiler
{
    readonly Dictionary<string,Props> localFlags;
    readonly Param[] parameters,results;
    readonly List<(int At,Node Node,Param Result,Pin Input)> returnSlots=[];
    const Props DeclaredSlot=Props.Edit|Props.BlueprintVisible|Props.BlueprintReadOnly|Props.Parm|
        Props.OutParm|Props.ReturnParm|Props.ConstParm;
    const Props ProtectedSlot=DeclaredSlot|Props.ReferenceParm;

    bool IsTemp(string name){
        if(binding?.Frame.ContainsKey(name)==true)return false;
        var flags=localFlags.GetValueOrDefault(name);
        if((flags&DeclaredSlot)!=0)return false;
        // CallFunc array storage can be ReferenceParm without being a formal parameter.
        if(name.StartsWith("CallFunc_",StringComparison.Ordinal))return true;
        return (flags&Props.ReferenceParm)==0&&(name.StartsWith("Temp_",StringComparison.Ordinal)||name.StartsWith("K2Node_",StringComparison.Ordinal));
    }
    bool CanCopy(string name)=>IsTemp(name)&&(localFlags.GetValueOrDefault(name)&Props.ReferenceParm)==0;
    bool TempWrite(J statement)=>statement.At("Variable").Token()=="LocalVariable"&&CanCopy(Dest(statement));

    void EmitReturn(J op){
        var node=Make("Return Node","Return",true);
        var expression=op.Rhs();
        bool explicitValue=expression.Token() is not ("Nothing" or "");
        string slot=expression.Token() is "LocalVariable" or "LocalOutVariable"?expression.Var():"";
        bool hasReturn=results.Any(p=>p.Return);
        foreach(var arg in results){
            string label=arg.Return?"Return Value":Pretty(arg.Name);
            if(arg.Return&&explicitValue&&slot!=arg.Name){
                Input(node,label,expression,arg.Type);explicitValue=false;
            }else{
                if(slot==arg.Name&&(arg.Return||!hasReturn))explicitValue=false;
                returnSlots.Add((pc,node,arg,node.In(label,arg.Type)));
            }
        }
        if(explicitValue)Input(node,"Return Value",expression);
    }

    // Only consume a final write if there is a single, uninterrupted exit path.
    // Multiple output assignments may precede a common EX_Return / EX_Nothing.
    bool ReturnTail(int start,int end){
        var seen=new HashSet<int>();
        for(int at=start;at!=end;){
            if(!seen.Add(at))return false;
            var edges=flow.Out[at];
            if(edges.FirstOrDefault() is not {} first||edges.Any(e=>e.To!=first.To||e.Stack!=e.After||e.Arm=="Latent"))return false;
            int next=first.To;
            if(flow.In[next].Any(t=>t.From!=at))return false;
            if(next==end)return true;
            var op=At(next);
            if(op.Token() is not ("Jump" or "Nothing")){
                if(!op.Token().StartsWith("Let")||op.At("Variable").Token() is not ("LocalVariable" or "LocalOutVariable")||
                   !results.Any(p=>p.Name==Dest(op))||!SimpleResult(op.Rhs())||References(op.Rhs()).Any(v=>results.Any(p=>p.Name==v)))return false;
            }
            at=next;
        }
        return false;
    }
    static bool SimpleResult(J x)=>Constant(x)||x.Token() is "LocalVariable" or "LocalOutVariable" or "InstanceVariable" or "DefaultVariable";

    void ConnectResults(){
        if(returnSlots.Count==0)return;
        HashSet<Node> absorbed=[];
        Dictionary<Node,List<string>> merged=[];
        HashSet<string>? referenced=null;
        foreach(var (at,node,arg,input) in returnSlots){
            var definition=flow.Definition(at,arg.Name,writes);
            if(definition is int site&&values.TryGetValue((site,arg.Name),out var value)){
                if(recover&&TryReturnWrite(site,at,node,arg,input,value)){
                    absorbed.Add(execution[site]);execution.Remove(site);
                    if(!merged.TryGetValue(node,out var names))merged[node]=names=[];
                    names.Add(arg.Name+" · "+(arg.Return?"ReturnParm":"OutParm"));
                    continue;
                }
                Link(value,input,"Result");
                continue;
            }
            // A join can carry different values on different arms. Keep their writes and read the slot here.
            referenced??=script.SelectMany(References).ToHashSet();
            if(!referenced.Contains(arg.Name))continue;
            pc=at;
            var read=Make(Pretty(arg.Name),"Get",false,arg.Name+" · 返回时读取输出参数，来源未唯一确定");
            Link(read.Out(Pretty(arg.Name),arg.Type),input,"Result");
        }
        // Make uses the current node count for IDs. Finish allocating all fallback reads first.
        graph.Nodes.RemoveAll(absorbed.Contains);
        foreach(var (node,names) in merged)
            graph.Folds.Add(new("ReturnOutput",node.Offsets.Order().ToArray(),"输出参数接入返回节点",[..names,"唯一到达定义","无中间读取"]));
    }
    bool TryReturnWrite(int site,int at,Node node,Param arg,Pin input,Pin value){
        var op=At(site);
        if(!execution.TryGetValue(site,out var set)||set.Kind!="Set"||set.Inputs.Count!=2||!set.Outputs.Contains(value)||
           !op.Token().StartsWith("Let")||op.At("Variable").Token() is not ("LocalVariable" or "LocalOutVariable")||
           Dest(op)!=arg.Name||!SimpleResult(op.Rhs())||!ReturnTail(site,at))return false;
        var rhs=op.Rhs();
        if(References(rhs).Any(v=>results.Any(p=>p.Name==v)))return false;
        var expression=At(at).Rhs();
        if(expression.Token() is not ("Nothing" or "")&&(!SimpleResult(expression)||
           !arg.Return&&results.Any(p=>p.Return)&&References(expression).Contains(arg.Name)))return false;
        var source=set.Inputs[1];
        var incoming=graph.Wires.FirstOrDefault(e=>e.To==source.Id);
        if(incoming==null&&!Constant(rhs)||graph.Wires.Any(w=>w.From==value.Id))return false;
        if(incoming!=null){
            graph.Wires.Remove(incoming);graph.Wires.Add(incoming with{To=input.Id,Role="Result"});
        }
        int index=node.Inputs.IndexOf(input);
        node.Inputs[index]=input with{Value=source.Value,Type=input.Type=="?"?source.Type:input.Type};
        node.Offsets.Add(site);
        return true;
    }
}
