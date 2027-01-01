using System.Text.RegularExpressions;
using CUE4Parse.UE4.Objects.UObject;
namespace KismetStudio;

internal static class Fields
{
    public static J At(this J x,string k) => x.ValueKind==JsonValueKind.Object && x.TryGetProperty(k,out var v)?v:default;
    public static string S(this J x,string k) => x.At(k).ToString();
    public static int I(this J x,string k) => x.At(k) is {ValueKind:JsonValueKind.Number} a && a.TryGetInt32(out int i)?i:-1;
    public static J[] List(this J x,string k) => x.At(k) is {ValueKind:JsonValueKind.Array} a?a.EnumerateArray().ToArray():[];
    public static string Token(this J x) => x.S("Token").Replace("EX_","");
    public static string Name(this J x) {
        if(x.ValueKind==JsonValueKind.String)return x.ToString();
        if(x.S("ObjectName") is {Length:>0} n)return n.Split('\'').ElementAtOrDefault(1)??n;
        if(x.S("Name").Length>0)return x.S("Name");
        return x.At("Property").S("Name") is {Length:>0} p?p:string.Join('.',x.List("Path").Select(v=>v.ToString()));
    }
    public static string Var(this J x)=>x.At("Variable").Name();
    public static J Inner(this J x)=>x.Token() is "Context" or "ClassContext" or "Context_FailSilent"?x.At("ContextExpression"):x;
    public static J Rhs(this J x)=>x.At("Expression").ValueKind!=JsonValueKind.Undefined?x.At("Expression"):x.At("Assignment");
    public static string Func(this J x)=>x.Inner().At("Function").Name().Split(':').Last();
    public static string Pretty(string s)=>Regex.Replace(Regex.Replace(s.Trim('_').Replace('_',' '),"(?<=[a-z0-9])(?=[A-Z])"," "),"(?<=[A-Z])(?=[A-Z][a-z])"," ").Trim() is {Length:>0} a?char.ToUpperInvariant(a[0])+a[1..]:"";
    public static string TypeOf(J x){
        string t=(x.S("Type")+x.S("type")).Replace("Property","");
        string sub=x.At("Struct").Name()+x.At("Enum").Name()+x.At("MetaClass").Name();
        if(sub=="")sub=x.At("PropertyClass").Name();
        if(sub=="")sub=(x.S("struct")+x.S("enum")+x.S("property_class")).Split('.').Last();
        J Child(string field,string native)=>x.At(field).ValueKind!=JsonValueKind.Undefined?x.At(field):x.At(native);
        return t switch {
            "Array"=>TypeOf(Child("Inner","inner"))+"[]", "Set"=>"Set<"+TypeOf(Child("ElementProp","container"))+">",
            "Map"=>$"Map<{TypeOf(Child("KeyProp","key_prop"))}, {TypeOf(Child("ValueProp","value_prop"))}>",
            ""=>"?", "Str"=>"String", _=>sub.Length>0?t+" "+sub:t};
    }
    public static bool Flag(string flags,string flag)=>flags.Split('|',StringSplitOptions.TrimEntries).Any(x=>x==flag||x=="CPF_"+flag||x=="FUNC_"+flag);
    // Flags on the UObject (RF_Public, etc.) are independent of the FProperty bitfield.
    public static EPropertyFlags PropertyBits(this J p){
        string text=p.S("PropertyFlags");
        if(text.Length==0)text=p.S("flags");
        EPropertyFlags bits=0;
        foreach(var item in text.Split(['|',','],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)){
            var name=item.StartsWith("CPF_",StringComparison.OrdinalIgnoreCase)?item[4..]:item;
            if(name.StartsWith("0x",StringComparison.OrdinalIgnoreCase)&&ulong.TryParse(name.AsSpan(2),System.Globalization.NumberStyles.HexNumber,null,out var mask))bits|=(EPropertyFlags)mask;
            else if(Enum.TryParse<EPropertyFlags>(name,true,out var flag))bits|=flag;
        }
        return bits;
    }
    public static bool Parameter(J p)=>(p.PropertyBits()&EPropertyFlags.Parm)!=0;
    public static string Literal(J x)=>x.Token() switch {
        "True"=>"true","False"=>"false","IntZero"=>"0","IntOne"=>"1","Self"=>"Self","NoInterface" or "NoObject"=>"None",
        "ObjectConst"=>x.At("Value").Name(),"Nothing"=>"", _=>x.S("Value")};
}

public record Param(string Name,string Type,bool Output,bool Ref,bool Return);
public record Signature(string Id,bool Pure,Param[] Args,string Origin="",string? File=null);
public record DefaultField(string Name,string Type,string Value);

internal sealed class Declaration(string owner,string parent,string parentPath)
{
    public string Owner=>owner;
    public string Parent=>parent;
    public string ParentPath=>parentPath;
    public Dictionary<string,Signature> Methods {get;}=new(StudioProject.Paths);
    public static J Generated(J[] exports,string name)=>exports.Where(x=>x.S("Type").EndsWith("GeneratedClass"))
        .OrderByDescending(x=>StudioProject.Paths.Equals(x.Name(),name+"_C")).FirstOrDefault();
    public static Declaration Read(J[] exports,string name,string origin,string? file){
        var cls=Generated(exports,name);
        var super=cls.At("SuperStruct");if(super.Name()=="")super=cls.At("Super");
        var decl=new Declaration(cls.Name() is {Length:>0} key?key:name+"_C",super.Name(),super.S("ObjectPath"));
        foreach(var f in exports.Where(f=>f.S("Type")=="Function"||f.S("FunctionFlags")!="")){
            string outer=f.At("Outer").Name();
            if(outer.EndsWith("_C")&&!StudioProject.Paths.Equals(outer,decl.Owner))continue;
            decl.Methods[f.Name()]=new(decl.Owner+":"+f.Name(),Flag(f.S("FunctionFlags"),"BlueprintPure"),
                f.List("ChildProperties").Where(Parameter).Select(Argument).ToArray(),origin,file);
        }
        return decl;
    }
    internal static Param Argument(J p){
        var flags=p.PropertyBits();
        bool result=flags.HasFlag(EPropertyFlags.ReturnParm),output=flags.HasFlag(EPropertyFlags.OutParm);
        bool byRef=!result&&(flags.HasFlag(EPropertyFlags.ReferenceParm)||output&&flags.HasFlag(EPropertyFlags.ConstParm));
        return new(p.Name() is {Length:>0} name?name:p.S("name"),TypeOf(p),output&&!byRef,byRef,result);
    }
}

internal readonly record struct StructField(string Name,string Type,int Dimension);

internal sealed class NativeIndex
{
    readonly Dictionary<string,StructField[]> layouts=new(StudioProject.Paths);
    readonly Dictionary<string,Signature> signatures=new(StudioProject.Paths);
    readonly Dictionary<string,string> nativeFields=new(StudioProject.Paths),parents=new(StudioProject.Paths),owners=new(StudioProject.Paths);
    readonly Dictionary<string,Dictionary<long,string>> enumNames=new(StudioProject.Paths);
    readonly Dictionary<string,string> enumIds=new(StudioProject.Paths),fieldEnums=new(StudioProject.Paths);
    public void Load(JsonDocument doc){
        foreach(var e in doc.RootElement.At("objects").EnumerateObject()){
            var o=e.Value;
            if(o.S("type")=="Function"){
                signatures[e.Name]=new(e.Name,Flag(o.S("function_flags"),"BlueprintPure"),
                    o.List("properties").Where(Parameter).Select(Declaration.Argument).ToArray(),"jmap");
                Register(e.Name.Split(':')[0]);
            }else if(o.S("type")=="Enum"){
                var names=new Dictionary<long,string>();
                foreach(var pair in o.List("names")){
                    if(pair.ValueKind!=JsonValueKind.Array||pair.GetArrayLength()<2||pair[0].ValueKind!=JsonValueKind.String||
                       pair[1].ValueKind!=JsonValueKind.Number||!pair[1].TryGetInt64(out long value))continue;
                    names.TryAdd(value,pair[0].ToString().Split("::").Last());
                }
                if(names.Count>0){
                    enumNames[e.Name]=names;
                    string shortName=e.Name.Split('.').Last();
                    if(!enumIds.TryAdd(shortName,e.Name))enumIds[shortName]="";
                }
            }
            else if(o.S("type") is "Class" or "ScriptStruct"){
                Register(e.Name);parents[e.Name]=o.S("super_struct");
                var properties=o.List("properties");
                foreach(var p in properties){
                    string key=e.Name+":"+p.S("name");
                    nativeFields[key]=TypeOf(p);
                    if(p.S("enum") is {Length:>0} enumId)fieldEnums[key]=enumId;
                }
                if(o.S("type")=="ScriptStruct")layouts[e.Name]=properties.Select(p=>
                    new StructField(p.S("name"),TypeOf(p),Math.Max(1,p.I("array_dim")))).ToArray();
            }
        }
    }
    void Register(string id){
        string key=id.Split('.').Last();
        if(!owners.TryAdd(key,id)&&!StudioProject.Paths.Equals(owners[key],id))owners[key]="";
    }
    IEnumerable<string> Chain(string owner,string path){
        string id=path.StartsWith("/Script/")?path.Split('.')[0]+"."+owner:owners.GetValueOrDefault(owner,"");
        HashSet<string> seen=new(StudioProject.Paths);
        while(id!=""&&seen.Add(id)){yield return id;id=parents.GetValueOrDefault(id,"");}
    }
    public StructField[]? Layout(string name,string path,int count){
        if(path.Length>0&&!path.StartsWith("/Script/",StringComparison.OrdinalIgnoreCase))return null;
        // Kismet serializes reflected properties in iterator order, including fixed array elements.
        List<StructField> fields=[];
        foreach(string id in Chain(name,path)){
            if(!layouts.TryGetValue(id,out var declared))return null;
            foreach(var field in declared){
                if(field.Dimension>count-fields.Count||string.IsNullOrWhiteSpace(field.Name))return null;
                if(field.Dimension==1)fields.Add(field);
                else for(int i=0;i<field.Dimension;i++)fields.Add(field with{Name=$"{field.Name}[{i}]",Dimension=1});
            }
        }
        return fields.Count==count?fields.ToArray():null;
    }
    internal Signature? Exact(string id)=>signatures.GetValueOrDefault(id);
    public Signature? Find(string owner,string path,string fn)=>Chain(owner,path).Select(id=>signatures.GetValueOrDefault(id+":"+fn)).FirstOrDefault(s=>s!=null);
    public string? Field(string owner,string name,string path="")=>Chain(owner,path).Select(id=>nativeFields.GetValueOrDefault(id+":"+name)).FirstOrDefault(s=>s!=null);
    public string? FieldEnum(J variable){
        var owner=variable.At("ResolvedOwner");
        foreach(string id in Chain(owner.Name(),owner.S("ObjectPath"))){
            string key=id+":"+variable.Name();
            if(nativeFields.ContainsKey(key))return fieldEnums.GetValueOrDefault(key);
        }
        return null;
    }
    public string EnumId(J reference){
        string name=reference.Name(),path=reference.S("ObjectPath");
        if(name=="")return "";
        if(path=="")return enumIds.GetValueOrDefault(name) is {Length:>0} key?key:name;
        return path.EndsWith("."+name,StringComparison.OrdinalIgnoreCase)?path:path+"."+name;
    }
    public string? EnumName(string id,long value)=>enumNames.GetValueOrDefault(id)?.GetValueOrDefault(value);
    public string EnumLabel(J enumRef,string literal)=>long.TryParse(literal,out long value)?EnumName(EnumId(enumRef),value)??literal:literal;
}

public sealed class Package
{
    public string Asset {get;}
    public string Parent {get;}
    public J Class {get;}
    public J[] Functions {get;}
    public List<DefaultField> Defaults {get;}=[];
    public Dictionary<string,string> Members {get;}=new();
    internal readonly System.Collections.Concurrent.ConcurrentDictionary<J,HashSet<string>> SelectDefaults=new();
    public ImportInfo Info {get;}
    internal Events Events {get;}
    readonly ProjectSession session;
    internal Declaration Local {get;}
    public Package(string path,string? map=null,string version="自动",IProgress<string>? progress=null)
        :this(path,new ProjectSession(new(){Assets=[Path.GetFullPath(path)],Mapping=string.IsNullOrWhiteSpace(map)?null:map,Engine=version},null,progress),progress){}
    internal Package(string path,ProjectSession session,IProgress<string>? progress){
        this.session=session;
        var (exports,info)=StudioProject.IsReference(path)?session.ReadReference(path,progress):AssetReader.Read(path,session,progress);
        Info=info;
        string name=Path.GetFileName(path).Split('.')[0];
        Class=Declaration.Generated(exports,name);
        Local=Declaration.Read(exports,name,StudioProject.IsReference(path)?"参考蓝图 · "+path[3..]:"工程资产 · "+Path.GetFileName(path),path);
        Asset=Local.Owner;Parent=Local.Parent;
        Functions=exports.Where(x=>x.At("ScriptBytecode").ValueKind==JsonValueKind.Array&&x.At("ScriptBytecode").GetArrayLength()>0).ToArray();
        Events=new Events(this);
        if(Functions.Length==0)Info.Warnings.Add("未读取到 Kismet 脚本，请核对资产、映射文件和引擎版本。");
        int partial=Functions.Count(x=>x.At("ScriptBytecode")[x.At("ScriptBytecode").GetArrayLength()-1].Token()!="EndOfScript");
        if(partial>0)Info.Warnings.Add($"{partial} 个函数缺少脚本结束标记，可能只读取到部分语句。");
        foreach(var x in Class.List("ChildProperties"))Members[x.Name()]=TypeOf(x);

        var defaults=exports.FirstOrDefault(x=>x.Name()=="Default__"+Asset).At("Properties");
        if(defaults.ValueKind==JsonValueKind.Object)foreach(var x in defaults.EnumerateObject()){
            string type=Members.GetValueOrDefault(x.Name)??session.Native.Field(Parent,x.Name)??(x.Value.ValueKind switch {JsonValueKind.True or JsonValueKind.False=>"Bool", JsonValueKind.Number=>"Number",JsonValueKind.Object when x.Value.Name()!=""=>"Object",_=>x.Value.ValueKind.ToString()});
            Defaults.Add(new(x.Name,type,x.Value.GetRawText()));
        }
    }
    internal StructField[]? Layout(string name,string path,int count)=>session.Native.Layout(name,path,count);
    internal string EnumId(J reference)=>session.Native.EnumId(reference);
    internal string? FieldEnum(J variable)=>session.Native.FieldEnum(variable);
    internal string? EnumName(string id,long value)=>session.Native.EnumName(id,value);
    public string EnumLabel(J enumRef,string literal)=>session.Native.EnumLabel(enumRef,literal);
    public string Field(J field){
        var owner=field.At("ResolvedOwner");
        return session.Native.Field(owner.Name(),field.Name(),owner.S("ObjectPath"))??Members.GetValueOrDefault(field.Name(),"?");
    }
    public Signature? Resolve(J expr,string target=""){
        var token=expr.Inner().At("Function");string id=token.Name();
        if(id=="")return null;
        string fn=expr.Func(),owner="",path="";
        var receiver=expr.At("ObjectExpression");
        if(id.Contains(':')){owner=id.Split(':')[0];path=token.S("ObjectPath");}
        else if(receiver.Token()=="ObjectConst"){
            var obj=receiver.At("Value");owner=obj.Name().Replace("Default__","");path=obj.S("ObjectPath");
        }else if(receiver.Token() is "" or "Self")owner=Asset;
        else{
            var prop=receiver.Inner().At("Variable").At("Property");
            var cls=prop.At("PropertyClass");if(cls.Name()=="")cls=prop.At("InterfaceClass");
            owner=cls.Name();path=cls.S("ObjectPath");
            if(owner==""&&target.Contains(' '))owner=target.Split(' ').Last();
        }
        var seen=new HashSet<string>(StudioProject.Paths);string initial=owner;
        while(owner!=""&&seen.Add(owner+"@"+path)){
            bool local=StudioProject.Paths.Equals(owner,Asset)&&(path==""||ProjectSession.Address(Info.Source)==""||
                StudioProject.Paths.Equals(ProjectSession.Address(path),ProjectSession.Address(Info.Source)));
            var decl=local?Local:session.Find(owner,path);
            if(decl==null&&path!=""&&!path.StartsWith("/Script/",StringComparison.OrdinalIgnoreCase))return null;
            Signature? sig=decl==null?session.Native.Find(owner,path,fn):decl.Methods.GetValueOrDefault(fn);
            if(sig!=null){
                if(!Matches(sig,expr.Inner().List("Parameters"))){session.Note("声明与调用不匹配 · "+sig.Id);return null;}
                string actual=sig.Id.Split(':')[0].Split('.').Last();
                return StudioProject.Paths.Equals(actual,initial)?sig:sig with{Origin=sig.Origin+" · "+initial+" → "+actual};
            }
            if(decl==null)break;
            owner=decl.Parent;path=decl.ParentPath;
        }
        return null;
    }
    static bool Matches(Signature sig,J[] args){
        var specs=sig.Args.Where(a=>!a.Return).ToArray();
        if(specs.Length!=args.Length)return false;
        bool wildcard=sig.Id.Contains("KismetArrayLibrary:")||sig.Id.Contains("BlueprintMapLibrary:")||sig.Id.Contains("BlueprintSetLibrary:");
        for(int i=0;i<args.Length;i++){
            var arg=args[i];var spec=specs[i];
            if(spec.Output&&arg.Token() is ("True" or "False" or "Self" or "IntZero" or "IntOne")||spec.Output&&arg.Token().EndsWith("Const"))return false;
            if(wildcard)continue;
            string type=TypeOf(arg.Inner().At("Variable").At("Property"));
            if(type=="?"||spec.Type=="?")continue;
            if(type.EndsWith("[]")!=spec.Type.EndsWith("[]"))return false;
            if(spec.Output&&type is ("Bool" or "String" or "Int" or "Float" or "Double")&&type!=spec.Type)return false;
        }
        return true;
    }
}
