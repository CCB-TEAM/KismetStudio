using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Versions;
using CuePackage = CUE4Parse.UE4.Assets.Package;
using static KismetStudio.StudioProject;

namespace KismetStudio;

// One session per project revision. Files are indexed by name, not deserialized on mount.
internal sealed class ProjectSession : IDisposable
{
    public StudioProject Project {get;}
    public EGame Game {get;}
    public string Version {get;}
    public List<string> EngineWarnings {get;}=[];
    public JmapTypeMappingsProvider? Mappings {get;}
    public NativeIndex Native {get;}=new();
    public KismetStudio.Native.NativeWorkspace? Cpp {get;}
    public string? CppError {get;}
    public List<string> Diagnostics {get;}=[];
    public List<(string Path,string Status)> Sources {get;}=[];
    public bool Locked {get;private set;}
    readonly List<StreamedFileProvider> providers=[];
    readonly Dictionary<string,List<Location>> byPath=new(Paths),byClass=new(Paths);
    readonly Dictionary<Location,Declaration?> loaded=[];
    readonly Dictionary<string,Package> packages=new(Paths);
    readonly HashSet<string> reported=new(Paths);
    readonly FAesKey? credential;
    sealed record Location(int Priority,string Address,string File,string Origin,StreamedFileProvider? Provider=null,GameFile? Entry=null);

    public ProjectSession(StudioProject project,FAesKey? credential=null,IProgress<string>? progress=null){
        Project=project;this.credential=credential;
        try{
            progress?.Report("读取工程映射");
            using(var map=project.Mapping==null?null:AssetReader.ReadMap(project.Mapping)){
                (Version,Game)=AssetReader.Engine(project.Engine,map,EngineWarnings);
                if(map!=null)Native.Load(map);
            }
            if(project.Mapping!=null){
                Mappings=new JmapTypeMappingsProvider(project.Mapping);
                if(!(Mappings.MappingsForGame?.Types.Count>0))throw new InvalidDataException("jmap 没有可用的类型映射");
            }
            if(project.ReferenceExe is string exe){
                progress?.Report("索引 Win64 原生函数 · "+Path.GetFileName(exe));
                try{
                    if(project.EffectiveNativeMapping is not string reference)throw new InvalidDataException("请选择原生 jmap 或主 jmap");
                    using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    Cpp=new(exe,reference,timeout.Token);
                    if(Cpp.Warning!=null)Note(Cpp.Warning);
                    Sources.Add((exe,Cpp.Summary));
                }catch(Exception e) when(e is not OutOfMemoryException){
                    CppError=e is OperationCanceledException?"原生索引超时":e.Message;
                    Note("原生参考不可用 · "+CppError);
                }
            }
            var raw=new HashSet<string>(Paths);
            foreach(string file in project.Assets.Where(x=>!IsGraph(x))){
                Index(new(0,Address(file),file,"工程资产"));
                if(AssetReader.Binary(file))continue;
                var parent=new FileInfo(file).Directory;
                while(parent!=null&&!Paths.Equals(parent.Name,"raw"))parent=parent.Parent;
                if(parent!=null)raw.Add(parent.FullName);
            }
            foreach(string root in project.Folders.Concat(raw).Distinct(Paths)){
                progress?.Report("索引参考目录   ·   "+Path.GetFileName(root));IndexFolder(root);
            }
            foreach(string pak in project.Paks){
                progress?.Report("挂载参考包   ·   "+Path.GetFileName(pak));Mount(pak);
            }
        }catch{Dispose();throw;}
    }
    public Package Open(string file,IProgress<string>? progress=null){
        if(!packages.TryGetValue(file,out var pkg))packages.Add(file,pkg=new Package(file,this,progress));
        return pkg;
    }
    public FAesKey? CopyKey()=>credential==null?null:new FAesKey(credential.Key.ToArray());
    public void Dispose(){
        Cpp?.Dispose();
        foreach(var provider in providers)provider.Dispose();
        providers.Clear();packages.Clear();loaded.Clear();byPath.Clear();byClass.Clear();
        if(credential!=null)System.Security.Cryptography.CryptographicOperations.ZeroMemory(credential.Key);
    }
    public void Note(string text){if(reported.Add(text))Diagnostics.Add(text);}
    public static string Address(string value,string? root=null){
        string path=value.Replace('\\','/');
        if(path.StartsWith("Content/",StringComparison.OrdinalIgnoreCase))path="/"+path;
        int content=path.LastIndexOf("/Content/",StringComparison.OrdinalIgnoreCase);
        if(content>=0){
            string prefix=path[..content];
            string mount=prefix.Contains("/Plugins/",StringComparison.OrdinalIgnoreCase)||prefix.EndsWith("/Engine",StringComparison.OrdinalIgnoreCase)?prefix.Split('/').Last():"Game";
            path="/"+mount+"/"+path[(content+9)..];
        }else if(root!=null){
            string relative=Path.GetRelativePath(root,value).Replace('\\','/');
            path=relative.StartsWith("Game/",StringComparison.OrdinalIgnoreCase)?"/"+relative:"/Game/"+relative;
        }else if(!path.StartsWith('/'))return "";
        int dot=path.IndexOf('.',path.LastIndexOf('/')+1);
        return dot<0?path:path[..dot];
    }
    static string Leaf(string file)=>Path.GetFileName(file).Split('.')[0];
    void Index(Location loc){
        static void Add(Dictionary<string,List<Location>> index,string key,Location loc){
            if(!index.TryGetValue(key,out var entries))index.Add(key,entries=[]);
            if(!entries.Any(e=>Paths.Equals(e.File,loc.File)&&e.Provider==loc.Provider))entries.Add(loc);
        }
        if(loc.Address!="")Add(byPath,loc.Address,loc);
        Add(byClass,Leaf(loc.File)+"_C",loc);
    }
    void IndexFolder(string root){
        int count=0;
        try{
            if(!Directory.Exists(root))throw new DirectoryNotFoundException();
            var options=new EnumerationOptions{IgnoreInaccessible=true,RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint};
            foreach(var path in Directory.EnumerateFiles(root,"*",options)){
                if(!AssetReader.Binary(path)&&!path.EndsWith(".uasset.json",StringComparison.OrdinalIgnoreCase))continue;
                Index(new(AssetReader.Binary(path)?1:2,Address(path,root),path,"参考目录"));count++;
            }
            Sources.Add((root,$"已索引 {count:N0} 项"));
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException){
            Sources.Add((root,"目录不可用"));Note("无法读取参考目录 · "+root);
        }
    }
    void Mount(string path){
        void Failure(string reason){Sources.Add((path,reason));Note(Path.GetFileName(path)+" · "+reason);}
        if(!File.Exists(path)){Failure("文件不存在");return;}
        var archive=new StreamedFileProvider("Project",new VersionContainer(Game),Paths){MappingsContainer=Mappings,ReadScriptData=false,SkipReferencedTextures=true};
        providers.Add(archive);
        try{
            archive.RegisterVfs(path);archive.Mount();
            if(archive.RequiredKeys.Count>0&&credential!=null)
                foreach(var guid in archive.RequiredKeys.ToArray())archive.SubmitKey(guid,credential);
            if(archive.MountedVfs.Count==0){
                Locked|=archive.RequiredKeys.Count>0;
                Failure(archive.RequiredKeys.Count==0?"无法挂载该格式":credential==null?"等待密钥":"挂载失败，请核对密钥和版本");return;
            }
            foreach(var reader in archive.MountedVfs.Where(r=>r.EncryptedFileCount>0&&r.AesKey==null)){
                if(credential==null){Locked=true;Failure("数据已加密，等待密钥");return;}
                reader.AesKey=credential;
            }
            int count=0;
            foreach(var entry in archive.Files.Values){
                if(!AssetReader.Binary(entry.Path))continue;
                Index(new(3,Address(entry.Path),entry.Path,"参考包 · "+Path.GetFileName(path),archive,entry));count++;
            }
            Sources.Add((path,$"已挂载 {count:N0} 项"));
        }catch(Exception e) when(e is not OutOfMemoryException){Failure("挂载失败，请核对包格式、密钥和版本");}
    }
    public (J[] Exports,ImportInfo Info) ReadReference(string key,IProgress<string>? progress){
        string address=key[3..];
        string owner=Leaf(address)+"_C";
        var declaration=Find(owner,address);
        var loc=declaration==null?null:loaded.FirstOrDefault(x=>x.Value==declaration).Key;
        if(loc==null)throw new InvalidDataException("参考源不可用或存在冲突 · "+address);
        if(loc.Provider==null)return AssetReader.Read(loc.File,this,progress);
        progress?.Report("读取参考蓝图 · "+address);
        var warnings=new List<string>();
        // Navigation and resolution are serialized by the workspace. Only explicit opens need script data.
        var provider=loc.Provider;
        provider.ReadScriptData=true;
        try{
            var package=(CuePackage)provider.LoadPackage(loc.Entry!);
            var exports=AssetReader.Extract(package,false,warnings,progress);
            var mappings=Mappings?.MappingsForGame;
            return (exports,new(address,Project.Mapping,Version,[loc.File],mappings?.Types.Count??0,
                mappings?.Enums.Count??0,package.ExportMap.Length,warnings));
        }catch(Exception e) when(e is not OutOfMemoryException){throw new InvalidDataException("无法读取包中的蓝图 · "+address);}
        finally{provider.ReadScriptData=false;}
    }
    Declaration? Load(Location loc){
        if(loc.Provider==null&&packages.TryGetValue(loc.File,out var pkg))return pkg.Local;
        if(loaded.TryGetValue(loc,out var cache))return cache;
        try{
            J[] exports;
            if(loc.Provider!=null){
                var warnings=new List<string>();
                exports=AssetReader.Extract((CuePackage)loc.Provider.LoadPackage(loc.Entry!),true,warnings);
                if(warnings.Count>0)Note(loc.Address+" · 部分声明无法读取");
            }else exports=AssetReader.Read(loc.File,this,null,true).Exports;
            if(Declaration.Generated(exports,Leaf(loc.File)).ValueKind==JsonValueKind.Undefined)
                throw new InvalidDataException("缺少蓝图生成类");
            var target=loc.Priority==0?loc.File:loc.Address==""?null:"ue:"+loc.Address;
            return loaded[loc]=Declaration.Read(exports,Leaf(loc.File),loc.Origin+" · "+(loc.Address==""?loc.File:loc.Address),target);
        }catch(Exception e) when(e is not OutOfMemoryException){
            Note($"{loc.Origin} · {loc.File} 声明读取失败，请核对构建和伴随文件");return loaded[loc]=null;
        }
    }
    public Declaration? Find(string owner,string path){
        string address=Address(path);
        if(address.StartsWith("/Script/",StringComparison.OrdinalIgnoreCase))return null;
        var choices=byPath.GetValueOrDefault(address);
        if(choices==null&&byClass.TryGetValue(owner,out var named)){
            // A reference folder may itself be a subtree of Content copied to a new location.
            choices=named.Where(l=>address==""||l.Address==""||l.Provider==null&&l.Address.StartsWith("/Game/",StringComparison.OrdinalIgnoreCase)&&
                address.EndsWith(l.Address[5..],StringComparison.OrdinalIgnoreCase)&&!l.File.Replace('\\','/').Contains("/Content/",StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if(choices==null||choices.Count==0){
            if(owner.EndsWith("_C",StringComparison.OrdinalIgnoreCase))Note("未找到蓝图 · "+(address==""?owner:address));
            return null;
        }
        foreach(var group in choices.GroupBy(l=>l.Priority).OrderBy(g=>g.Key)){
            if(group.Count()>1){Note("蓝图寻址冲突 · "+owner+"\n"+string.Join("\n",group.Select(l=>l.Origin+" · "+l.File)));return null;}
            var decl=Load(group.First());
            if(decl!=null&&Paths.Equals(decl.Owner,owner))return decl;
        }
        Note("无法确认蓝图生成类 · "+owner+" · "+address);return null;
    }
}
