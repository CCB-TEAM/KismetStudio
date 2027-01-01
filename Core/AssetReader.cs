using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CuePackage = CUE4Parse.UE4.Assets.Package;
using Newtonsoft.Json;

namespace KismetStudio;

public sealed record ImportInfo(string Source, string? Mapping, string Engine, string[] Files,
    int Types, int Enums, int ExportCount, List<string> Warnings);

internal static class AssetReader
{
    public static readonly string[] Versions = ["自动", "5.8", "5.7", "5.6", "5.5", "5.4", "5.3", "5.2", "5.1", "5.0", "4.27", "4.26"];
    static readonly string[] Extensions = [".uasset", ".uexp", ".ubulk", ".uptnl"];
    public static bool Binary(string path) => path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase);
    public static string[] Parts(string path) => Extensions.Select(ext=>Path.ChangeExtension(path,ext)).Where(File.Exists).ToArray();
    public static JsonDocument ReadMap(string file)
    {
        if (!File.Exists(file)) throw new FileNotFoundException($"找不到映射文件 {file}");
        try
        {
            using var stream=File.OpenRead(file);
            var doc=JsonDocument.Parse(stream);
            if(doc.RootElement.At("objects").ValueKind==JsonValueKind.Object)return doc;
            doc.Dispose();
            throw new InvalidDataException("jmap 缺少 objects 字典。请选择 trumank/jmap 导出的映射文件。");
        }
        catch(System.Text.Json.JsonException e){throw new InvalidDataException("无法读取 jmap，请选择未压缩的 JSON 格式映射文件。",e);}
    }
    public static (string,EGame) Engine(string version,JsonDocument? map,List<string> warnings){
        var metadata=map?.RootElement.At("metadata").At("engine_version")??default;
        string? detected=metadata.I("major")>0&&metadata.I("minor")>=0?$"{metadata.I("major")}.{metadata.I("minor")}":null;
        if(version==Versions[0]){
            version=detected??"5.6";
            if(detected==null)warnings.Add("没有检测到引擎版本，已使用 UE 5.6。可在导入页手动选择版本。");
        }else if(detected!=null&&detected!=version)warnings.Add($"jmap 来自 UE {detected}，已按手动选择的 UE {version} 读取。");
        if(!Versions.Contains(version)||!Enum.TryParse<EGame>("GAME_UE"+version.Replace('.','_'),out var game))
            throw new InvalidDataException($"不支持 UE {version}，请手动选择兼容的版本。");
        return (version,game);
    }
    public static (J[] Exports,ImportInfo Info) Read(string path,ProjectSession session,IProgress<string>? progress,bool declarations=false)
    {
        var mapping=session.Project.Mapping;
        var warnings=new List<string>();
        string file=Path.GetFullPath(path);
        if(!File.Exists(file))throw new FileNotFoundException($"找不到资产 {file}");
        if(!Binary(file)){
            progress?.Report("读取 JSON 导出");
            using var doc=JsonDocument.Parse(File.ReadAllText(file));
            if(doc.RootElement.ValueKind!=JsonValueKind.Array)throw new InvalidDataException("请选择 .uasset 或 CUE4Parse 原始导出数组。");
            var array=doc.RootElement.Clone().EnumerateArray().ToArray();
            return (array,new(file,mapping,"JSON",[file],0,0,array.Length,warnings));
        }
        using(var reader=new BinaryReader(File.OpenRead(file))){
            if(reader.BaseStream.Length<32 || reader.ReadUInt32() is not (FPackageFileSummary.PACKAGE_FILE_TAG or FPackageFileSummary.PACKAGE_FILE_TAG_SWAPPED))
                throw new InvalidDataException("无法识别标准 UE 包头。请提供完整的独立 .uasset 文件。IoStore 的 Zen 数据块需要原容器信息。");
        }
        string version=session.Version;
        warnings.AddRange(session.EngineWarnings);
        var info=new FileInfo(file);
        var dir=info.Directory!;
        var versions=new VersionContainer(session.Game);
        using var provider=new DefaultFileProvider(dir,SearchOption.TopDirectoryOnly,versions,StringComparer.OrdinalIgnoreCase){
            ReadScriptData=!declarations,SkipReferencedTextures=true,MappingsContainer=session.Mappings};
        // Only index the selected package and its sibling payloads. Keep its virtual /Game path if available.
        var root=dir;
        while(root!=null&&!root.Name.Equals("Content",StringComparison.OrdinalIgnoreCase))root=root.Parent;
        var baseDir=root??dir;
        string prefix=(root?.Parent?.Name??"Project")+"/Content/";
        var parts=Parts(file);
        var files=parts.Select(p=>new OsGameFile(baseDir,new FileInfo(p),prefix,versions)).ToDictionary(f=>f.Path,f=>(GameFile)f,StringComparer.OrdinalIgnoreCase);
        provider.Files.AddFiles(files);
        progress?.Report($"读取 UE {version} 包头和导出表");
        var main=files.Values.First(f=>Binary(f.Path));
        CuePackage pkg;
        try {pkg=(CuePackage)provider.LoadPackage(main);}
        catch(CUE4Parse.UE4.Exceptions.MappingException e) when(mapping==null){
            throw new InvalidDataException("这个资产使用无版本属性。请添加来自同一构建的 .jmap 后重新导入。",e);
        }
        catch(Exception e) when(e is not OutOfMemoryException){
            throw new InvalidDataException($"UE {version} 无法读取包头或导出表。请核对引擎版本和文件完整性。\n{e.Message}",e);
        }
        if(pkg.HasFlags(EPackageFlags.PKG_UnversionedProperties)&&mapping==null)
            throw new InvalidDataException("这个资产使用无版本属性。请添加来自同一构建的 .jmap 后重新导入。");
        long headerLength=info.Length;
        var exp=new FileInfo(Path.ChangeExtension(file,".uexp"));
        long available=headerLength+(exp.Exists?exp.Length:0);
        if(pkg.ExportMap.Any(e=>e.SerialSize>0&&e.SerialOffset>available-e.SerialSize))
            throw new InvalidDataException(exp.Exists?"导出范围超出文件长度，请检查 .uasset 和 .uexp 是否完整且来自同一构建。":$"缺少导出数据，请将 {exp.Name} 与资产放在同一目录。");
        var exports=Extract(pkg,declarations,warnings,progress);
        var mappings=session.Mappings?.MappingsForGame;
        return (exports,new(file,mapping,version,parts,mappings?.Types.Count??0,mappings?.Enums.Count??0,pkg.ExportMap.Length,warnings));
    }
    internal static J[] Extract(CuePackage pkg,bool declarations,List<string> warnings,IProgress<string>? progress=null){
        var exports=new List<J>();int failed=0;
        for(int i=0;i<pkg.ExportMap.Length;i++){
            var e=pkg.ExportMap[i];string name=e.ObjectName.Text;
            try{
                string kind=e.ClassIndex.ResolvedObject?.Name.Text??"";
                if(kind!="Function"&&!kind.EndsWith("GeneratedClass",StringComparison.Ordinal)&&(declarations||!name.StartsWith("Default__")))continue;
                if(exports.Count%20==0)progress?.Report($"读取函数和默认值   {i+1} / {pkg.ExportMap.Length}");
                var obj=pkg.ExportsLazy[i].Value;
                // Reuse CUE4Parse's custom expression converters without writing an intermediate asset dump.
                var json=JsonConvert.SerializeObject(obj,Formatting.None);
                var data=System.Text.Json.JsonSerializer.Deserialize<J>(json);
                if(data.ValueKind!=JsonValueKind.Object)throw new InvalidDataException("空导出");
                if(kind.EndsWith("GeneratedClass",StringComparison.Ordinal)&&data.At("SuperStruct").Name()==""&&!e.SuperIndex.IsNull){
                    // CUE4Parse can omit SuperStruct when it equals the export table's SuperIndex.
                    var fields=System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,J>>(json)!;
                    fields["SuperStruct"]=System.Text.Json.JsonSerializer.Deserialize<J>(JsonConvert.SerializeObject(e.SuperIndex,Formatting.None));
                    data=System.Text.Json.JsonSerializer.SerializeToElement(fields);
                }
                exports.Add(data);
            }catch(Exception ex) when(ex is not OutOfMemoryException){
                if(++failed<=8)warnings.Add($"{name} 读取失败 · {ex.GetBaseException().Message}");
            }
        }
        if(failed>8)warnings.Add($"另有 {failed-8} 个导出读取失败。");
        if(exports.Count==0)throw new InvalidDataException(warnings.FirstOrDefault()??"未找到蓝图生成类、函数或类默认对象。请确认选择的是蓝图资产。");
        return exports.ToArray();
    }
}
