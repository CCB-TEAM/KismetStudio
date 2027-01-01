namespace KismetStudio;

public sealed partial class Decompiler
{
    static string StructType(J expression,string hint){
        string name=expression.At("Struct").Name();
        if(name.Length>0)return "Struct "+name;
        return hint.StartsWith("Struct ",StringComparison.Ordinal)?hint:"Struct";
    }

    Pin MakeStruct(J expression,string hint){
        string type=StructType(expression,hint);
        string name=type.StartsWith("Struct ")?type[7..]:"";
        string path=expression.At("Struct").S("ObjectPath");
        string label=name.Length==0?"Struct":Pretty(name);
        var terms=expression.List("Properties");
        var fields=package.Layout(name,path,terms.Length);
        string origin="jmap";
        if(fields==null&&name=="LinearColor"&&terms.Length==4&&path is "" or "/Script/CoreUObject"){
            fields=[new("R","Float",1),new("G","Float",1),new("B","Float",1),new("A","Float",1)];
            origin="CoreUObject";
        }
        if(fields==null)origin="按序列化顺序";
        var node=Make("Make "+label,"MakeStruct",false,$"EX_StructConst · {type} · {origin}");
        if(expression.At("Properties").ValueKind!=JsonValueKind.Array)
            graph.Notes.Add($"L{pc} {type} 缺少字段表达式");
        for(int i=0;i<terms.Length;i++){
            var field=fields?[i];
            Input(node,field.HasValue?Pretty(field.Value.Name):$"[{i}]",terms[i],field?.Type??"?");
        }
        return node.Out(label,type);
    }
}
