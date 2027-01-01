namespace KismetStudio;

internal sealed record ProjectTab(string Asset,string Function,bool Expanded=false,double? Zoom=null,double X=0,double Y=0,string? Selected=null,int Pane=0);
internal sealed record StudioProject
{
    public int Schema {get;init;}=1;
    public string? Mapping {get;init;}
    public string? NativeMapping {get;init;}
    public string? ReferenceExe {get;init;}
    [JsonIgnore] public string? EffectiveNativeMapping=>NativeMapping??Mapping;
    public const string NativeFile="native:/reflected";
    public bool CanRestore(string file)=>Assets.Contains(file,Paths)||IsReference(file)||file==NativeFile&&ReferenceExe!=null;
    public string Engine {get;init;}="自动";
    public string[] Assets {get;init;}=[];
    public string[] Folders {get;init;}=[];
    public string[] Paks {get;init;}=[];
    public ProjectTab[] Tabs {get;init;}=[];
    public int Active {get;init;}
    public static bool IsProject(string path)=>path.EndsWith(".k2project",StringComparison.OrdinalIgnoreCase);
    public static bool IsGraph(string path)=>path.EndsWith(".k2graph",StringComparison.OrdinalIgnoreCase);
    public static bool IsReference(string path)=>path.StartsWith("ue:/",StringComparison.OrdinalIgnoreCase);
    public static bool IsAsset(string path)=>AssetReader.Binary(path)||IsGraph(path)||path.EndsWith(".json",StringComparison.OrdinalIgnoreCase);
    public static readonly StringComparer Paths=StringComparer.OrdinalIgnoreCase;

    StudioProject Transform(Func<string,string> convert){
        string Map(string path)=>string.IsNullOrWhiteSpace(path)?throw new InvalidDataException("工程路径为空"):convert(path);
        string[] List(string[]? values)=>values?.Select(Map).Distinct(Paths).ToArray()??[];
        string? Optional(string? path)=>string.IsNullOrWhiteSpace(path)?null:Map(path);
        return this with{Mapping=Optional(Mapping),NativeMapping=Optional(NativeMapping),ReferenceExe=Optional(ReferenceExe),Assets=List(Assets),
            Folders=List(Folders),Paks=List(Paks),Tabs=(Tabs??[]).Select(t=>t with{Asset=IsReference(t.Asset)||t.Asset==NativeFile?t.Asset:Map(t.Asset)}).ToArray()};
    }
    public static StudioProject Read(string path){
        var data=JsonSerializer.Deserialize<StudioProject>(File.ReadAllText(path),Blueprint.Options);
        if(data?.Schema!=1)throw new InvalidDataException("不支持的工程格式");
        var root=Path.GetDirectoryName(Path.GetFullPath(path))!;
        var p=data.Transform(s=>Path.GetFullPath(s,root));
        if(!AssetReader.Versions.Contains(p.Engine)||!p.Assets.All(IsAsset)||p.Paks.Any(x=>!x.EndsWith(".pak",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("请检查工程中的引擎版本、资产和参考包路径");
        return p with{Tabs=p.Tabs.Where(t=>p.CanRestore(t.Asset)&&!string.IsNullOrWhiteSpace(t.Function)).ToArray()};
    }
    public void Save(string path){
        string root=Path.GetDirectoryName(Path.GetFullPath(path))!;
        var stored=Transform(s=>Path.GetRelativePath(root,s));
        string tmp=Path.Combine(root,Path.GetRandomFileName());
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(stored,Blueprint.Options));File.Move(tmp,path,true);}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
