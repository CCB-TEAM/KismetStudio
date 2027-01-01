using System.Text.RegularExpressions;
namespace KismetStudio;

public sealed partial class Decompiler
{
    // A compiler default slot can be shared by several Select expressions. Examine the
    // whole function, including paths outside the current event and uncollapsed writes.
    static HashSet<string> FindSelectDefaults(J fn){
        var candidates=new HashSet<string>(StringComparer.Ordinal);
        foreach(var property in fn.List("ChildProperties")){
            string key=property.Name();
            if(!Regex.IsMatch(key,@"\AK2Node_Select_Default(?:_[0-9]+)?\z"))continue;
            if((property.PropertyBits()&ProtectedSlot)!=0)continue;
            candidates.Add(key);
        }
        if(candidates.Count==0)return candidates;
        var body=fn.List("ScriptBytecode");
        if(body.Length==0||body[^1].Token()!="EndOfScript")return [];
        void Visit(J expr,bool defaultTerm=false){
            if(candidates.Count==0)return;
            if(expr.ValueKind==JsonValueKind.Array){
                foreach(var child in expr.EnumerateArray())Visit(child);
                return;
            }
            if(expr.ValueKind!=JsonValueKind.Object)return;
            var token=expr.Token();
            if(token is "LocalVariable" or "LocalOutVariable"){
                if(!defaultTerm||token!="LocalVariable")candidates.Remove(expr.Var());
                return;
            }
            if(token=="LetValueOnPersistentFrame")candidates.Remove(expr.At("DestinationProperty").Name());
            foreach(var field in expr.EnumerateObject()){
                if(field.Name is "Owner" or "Property" or "ResolvedOwner" or "RValuePointer")continue;
                Visit(field.Value,token=="SwitchValue"&&field.NameEquals("DefaultTerm"));
            }
        }
        foreach(var s in body)Visit(s);
        return candidates;
    }

    J SelectProperty(J term){
        if(term.Token()=="LocalVariable"&&locals.TryGetValue(term.Var(),out var local))return local;
        return term.At("Variable").At("Property");
    }
    string SelectType(J select)=>TypeOf(SelectProperty(select.At("DefaultTerm")));

    Pin SelectValue(J select,string type){
        var index=select.At("IndexTerm");var fallback=select.At("DefaultTerm");
        string key=fallback.Var();
        bool implicitDefault=fallback.Token()=="LocalVariable"&&key.StartsWith("K2Node_Select_Default",StringComparison.Ordinal)
            &&package.SelectDefaults.GetOrAdd(function,FindSelectDefaults).Contains(key)
            &&CanCopy(key);
        if(type=="?")type=SelectType(select);
        var node=Make("Select","Select",false,implicitDefault?$"EX_SwitchValue · 隐式默认槽 {key} · {type}":"EX_SwitchValue");
        var enumRef=SelectProperty(index).At("Enum");
        foreach(var c in select.List("Cases")){
            string literal=Literal(c.At("CaseIndexValueTerm"));
            Input(node,recover?package.EnumLabel(enumRef,literal):literal,c.At("CaseTerm"),type);
        }
        if(!implicitDefault)Input(node,"Default",fallback,type);
        else if(!recover){
            var slot=Make(key,"Get",false,"Select 编译器默认槽 · "+type);
            Link(slot.Out(key,type),node.In("Default",type),"ImplicitDefault");
        }
        Input(node,"Index",index);
        return node.Out("Return Value",type);
    }
}
