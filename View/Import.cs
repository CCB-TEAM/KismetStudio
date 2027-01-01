using Microsoft.Win32;
using System.Windows.Controls;
using System.Windows.Input;
using CUE4Parse.Encryption.Aes;
using static KismetStudio.StudioProject;
namespace KismetStudio;

public partial class StudioWindow
{
    sealed record Recent(string Asset,string? Map,string Version,string? Function);
    static readonly string historyPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"KismetStudio","recent.json");
    static readonly string example=Path.Combine(AppContext.BaseDirectory,"LoadAllStaticCards.k2graph");
    static readonly string eventSample=Path.Combine(AppContext.BaseDirectory,"EventGraph.k2graph");
    readonly List<Recent> recent=[];
    string version="自动",source="";
    StudioProject draft=new();
    string? draftFile;
    bool editing;
    sealed record SourceItem(string File,string Kind,string Status){public string Name=>Path.GetFileName(File);}
    StudioProject Current(){
        Capture();
        var keep=tabs.Where(t=>t.Native==null||t.Native.Report.Declaration.ValueKind==JsonValueKind.Object).ToList();
        return session==null?new():session.Project with{Tabs=keep.Select(t=>t.Save()).ToArray(),Active=Math.Max(0,keep.IndexOf(active!))};
    }
    void ShowImport(){if(!busy)Configure(Current(),projectFile,session!=null);}
    void Configure(StudioProject p,string? file,bool current=false){
        draft=p;draftFile=file;editing=current;
        Crumb.Text="工程设置";ImportPage.Visibility=Visibility.Visible;
        BackButton.Visibility=session==null?Visibility.Collapsed:Visibility.Visible;
        NativeMapPath.Text=p.NativeMapping??"";ExePath.Text=p.ReferenceExe??"";
        MapPath.Text=p.Mapping??"";SetVersion(p.Engine);PakPassword.Clear();
        ImportError.Visibility=Visibility.Collapsed;
        ProjectTitle.Text=file==null?"未命名工程":Path.GetFileNameWithoutExtension(file);
        ProjectTitle.ToolTip=file;
        RefreshDraft();
    }
    void RefreshDraft(){
        string StatusFor(string path)=>editing?session?.Sources.FirstOrDefault(x=>Paths.Equals(x.Path,path)).Status??"待索引":"待索引";
        WorkingList.ItemsSource=draft.Assets.Select(p=>new SourceItem(p,"资产",File.Exists(p)?IsGraph(p)?"图文件":AssetReader.Binary(p)?"蓝图":"导出":"文件不存在")).ToList();
        ReferenceList.ItemsSource=draft.Folders.Select(p=>new SourceItem(p,"目录",StatusFor(p))).Concat(draft.Paks.Select(p=>new SourceItem(p,"Pak",StatusFor(p)))).ToList();
        WorkingCount.Text="工作资产    "+draft.Assets.Length;
        ReferenceCount.Text="参考源    "+(draft.Paks.Length+draft.Folders.Length);
        KeyArea.Visibility=draft.Paks.Length>0?Visibility.Visible:Visibility.Collapsed;
        RunImport.Content=editing?"应用设置":"进入工程";
    }
    void Error(string text){ImportError.Text=text;ImportError.Visibility=Visibility.Visible;}
    void Back(object sender,RoutedEventArgs e){
        if(busy||session==null)return;
        PakPassword.Clear();ImportPage.Visibility=Visibility.Collapsed;
        if(active?.Native is {} code){Crumb.Text=code.Report.Symbol.Path;CodeList.Focus();}
        else{Crumb.Text=document==null?ProjectName:document.Asset+"    /    "+document.Function;Editor.Focus();}
    }
    void SetVersion(string value){version=AssetReader.Versions.Contains(value)?value:"自动";VersionText.Text=version=="自动"?"自动":"UE "+version;}
    void VersionMenu(object s,RoutedEventArgs e){
        var menu=new ContextMenu{Background=BlueprintArt.Ink("#242424"),Foreground=BlueprintArt.Ink("#EAEAEA"),BorderBrush=BlueprintArt.Ink("#414141"),PlacementTarget=Engine,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,MinWidth=134};
        foreach(string text in AssetReader.Versions){
            var item=new MenuItem{Header=text=="自动"?"自动 · jmap":"UE "+text,IsChecked=text==version};
            item.Click+=(_,_)=>SetVersion(text);menu.Items.Add(item);
        }
        menu.IsOpen=true;
    }
    void OpenFile(object sender,RoutedEventArgs e){if(ImportPage.IsVisible)BrowseProject(sender,e);else ShowImport();}
    void NewProject(object s,RoutedEventArgs e)=>Configure(new(),null);
    void BrowseProject(object s,RoutedEventArgs e){
        var d=new OpenFileDialog{Title="打开工程",Filter="蓝图工程|*.k2project"};
        if(d.ShowDialog(this)==true)OpenProject(d.FileName);
    }
    void OpenProject(string path){
        try{path=Path.GetFullPath(path);Configure(StudioProject.Read(path),path);}
        catch(Exception ex){Error(ex.Message);}
    }
    void BrowseAsset(object sender,RoutedEventArgs e){
        var d=new OpenFileDialog{Title="添加工作资产",Multiselect=true,Filter="蓝图与映射|*.uasset;*.jmap;*.k2graph;*.json|蓝图资产|*.uasset|已保存的图|*.k2graph|CUE4Parse 导出|*.json"};
        if(d.ShowDialog(this)==true)AcceptFiles(d.FileNames);
    }
    void BrowseMap(object sender,RoutedEventArgs e){
        var d=new OpenFileDialog{Title="选择同一构建的映射",Filter="Jmap 类型映射|*.jmap"};
        if(d.ShowDialog(this)==true)MapPath.Text=d.FileName;
    }
    void PickExe(object s,RoutedEventArgs e){
        var d=new OpenFileDialog{Title="选择 Win64 参考程序",Filter="Win64 可执行文件|*.exe"};
        if(d.ShowDialog(this)==true)ExePath.Text=d.FileName;
    }
    void PickNativeMap(object s,RoutedEventArgs e){
        var d=new OpenFileDialog{Title="选择对应参考程序的 jmap",Filter="Jmap 类型映射|*.jmap"};
        if(d.ShowDialog(this)==true)NativeMapPath.Text=d.FileName;
    }
    void ClearExe(object s,RoutedEventArgs e)=>ExePath.Clear();
    void FollowMapping(object s,RoutedEventArgs e)=>NativeMapPath.Clear();
    void ClearMap(object sender,RoutedEventArgs e)=>MapPath.Clear();
    void BrowseFolder(object s,RoutedEventArgs e){
        var d=new OpenFolderDialog{Title="选择参考目录",Multiselect=true};
        if(d.ShowDialog(this)==true)AcceptFiles(d.FolderNames);
    }
    void BrowsePak(object s,RoutedEventArgs e){
        var d=new OpenFileDialog{Title="添加参考包",Filter="Unreal Pak|*.pak",Multiselect=true};
        if(d.ShowDialog(this)==true)AcceptFiles(d.FileNames);
    }
    void RemoveSource(object s,RoutedEventArgs e){
        if(s is not Button {DataContext:SourceItem item})return;
        draft=draft with{Assets=draft.Assets.Except([item.File],Paths).ToArray(),Folders=draft.Folders.Except([item.File],Paths).ToArray(),Paks=draft.Paks.Except([item.File],Paths).ToArray()};
        RefreshDraft();
    }
    void AcceptFiles(string[] files){
        if(busy)return;
        if(ImportPage.Visibility!=Visibility.Visible)ShowImport();
        ImportError.Visibility=Visibility.Collapsed;
        if(files.FirstOrDefault(IsProject) is string project){OpenProject(project);return;}
        var assets=files.Where(p=>IsAsset(p)&&!Directory.Exists(p)).ToArray();var folders=files.Where(Directory.Exists).ToArray();
        var exes=files.Where(p=>p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)).ToArray();
        var maps=files.Where(p=>p.EndsWith(".jmap",StringComparison.OrdinalIgnoreCase)).ToArray();
        var paks=files.Where(p=>p.EndsWith(".pak",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(maps.Length>1||exes.Length>1){Error("请分别指定主映射和原生映射，每次最多选择一份程序与映射");return;}
        if(exes.Length==1)ExePath.Text=exes[0];
        if(assets.Length+folders.Length+maps.Length+paks.Length+exes.Length==0){Error("请选择蓝图、工程、映射、参考目录或参考包");return;}
        draft=draft with{Assets=draft.Assets.Union(assets,Paths).ToArray(),Folders=draft.Folders.Union(folders,Paths).ToArray(),Paks=draft.Paks.Union(paks,Paths).ToArray()};
        if(maps.Length>0&&exes.Length>0)NativeMapPath.Text=maps[0];
        else if(maps.Length>0)MapPath.Text=maps[0];
        else if(MapPath.Text==""&&assets.FirstOrDefault(AssetReader.Binary) is string asset&&File.Exists(Path.ChangeExtension(asset,".jmap")))MapPath.Text=Path.ChangeExtension(asset,".jmap");
        RefreshDraft();
    }
    void DragFiles(object s,DragEventArgs e){if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;e.Effects=busy?DragDropEffects.None:DragDropEffects.Copy;e.Handled=true;}
    void OnDrop(object s,DragEventArgs e){if(e.Data.GetData(DataFormats.FileDrop) is string[] files){e.Handled=true;AcceptFiles(files);}}
    async void OpenEventSample(object s,RoutedEventArgs e)=>await OpenRecent(new(eventSample,null,"自动",null));
    async void OpenExample(object s,RoutedEventArgs e)=>await OpenRecent(new(example,null,"自动",null));
    async Task OpenRecent(Recent item){
        if(IsProject(item.Asset)){OpenProject(item.Asset);return;}
        Configure(new(){Assets=[item.Asset],Engine=item.Version,Mapping=item.Map,Tabs=item.Function==null?[]:[new(item.Asset,item.Function)]},null);
        await ApplyDraft();
    }
    StudioProject Settings(){
        string map=MapPath.Text.Trim().Trim('"');
        var current=draft.Tabs.ElementAtOrDefault(draft.Active);
        static string? Optional(string text)=>text.Trim().Trim('"') is {Length:>0} value?Path.GetFullPath(value):null;
        var updated=draft with{NativeMapping=Optional(NativeMapPath.Text),ReferenceExe=Optional(ExePath.Text)};
        var remaining=draft.Tabs.Where(t=>updated.CanRestore(t.Asset)).ToArray();
        return updated with{Mapping=map.Length==0?null:Path.GetFullPath(map),Engine=version,Tabs=remaining,Active=Math.Max(0,Array.IndexOf(remaining,current))};
    }
    async void ImportNow(object s,RoutedEventArgs e)=>await ApplyDraft();
    async Task ApplyDraft(){
        if(busy)return;
        SetBusy(true,"打开工程");
        ProjectSession? pending=null;
        try{
            var settings=Settings();
            FAesKey? key=null;
            if(settings.Paks.Length!=0){
                using var password=PakPassword.SecurePassword;
                if(password.Length>0){
                    try{key=new FAesKey(PakPassword.Password.Trim().Replace("0X","0x"));}
                    catch(Exception ex) when(ex is FormatException or ArgumentException){throw new InvalidDataException("密钥需包含 64 位十六进制字符，可带 0x 前缀");}
                }else if(editing&&session!=null&&settings.Paks.All(p=>session.Project.Paks.Contains(p,Paths)))key=session.CopyKey();
            }
            PakPassword.Clear();
            var progress=new Progress<string>(v=>LoadingText.Text=v);
            var restored=await Task.Run(()=>{
                pending=new ProjectSession(settings,key,progress);
                return Restore(pending,progress);
            });
            var old=session;session=pending!;pending=null;old?.Dispose();
            projectFile=draftFile;callHistory.Clear();active=null;tabs.Clear();tabs.AddRange(restored.Tabs);NativeQuery.Clear();
            changingAssets=true;AssetList.ItemsSource=settings.Assets.Select(f=>new AssetItem(f)).ToArray();changingAssets=false;
            ImportPage.Visibility=Visibility.Collapsed;Activate(restored.Active);
            if(projectFile!=null)Remember(new(projectFile,null,version,null));
            else if(settings.ReferenceExe==null&&settings.Assets.Length==1&&settings.Assets[0]!=eventSample)Remember(new(settings.Assets[0],settings.Mapping,version,active?.Doc?.Function));
        }catch(Exception ex){Error(ex.Message);}
        finally{pending?.Dispose();PakPassword.Clear();SetBusy(false);}
    }
    void SaveProject(object sender,RoutedEventArgs e)=>SaveSettings(false);
    void SaveProjectAs(object sender,RoutedEventArgs e)=>SaveSettings(true);
    void SaveSettings(bool saveAs){
        if(busy)return;
        try{
            bool page=ImportPage.IsVisible;
            var data=page?Settings():Current();string? file=page?draftFile:projectFile;
            if(saveAs||file==null){
                var d=new SaveFileDialog{Title="保存工程",FileName=file==null?"Blueprints":Path.GetFileName(file),DefaultExt=".k2project",Filter="蓝图工程|*.k2project"};
                if(d.ShowDialog(this)!=true)return;file=d.FileName;
            }
            data.Save(file);Remember(new(file,null,data.Engine,null));
            if(page){draftFile=file;ProjectTitle.Text=Path.GetFileNameWithoutExtension(file);ProjectTitle.ToolTip=file;Error("工程已保存");}
            else{projectFile=file;ProjectLabel.Text=ProjectName;ProjectLabel.ToolTip=file;Status.Text="已保存工程    "+file;}
        }catch(Exception ex){if(ImportPage.IsVisible)Error(ex.Message);else Status.Text=ex.Message;}
    }
    void ReadHistory(){
        try{if(File.Exists(historyPath))recent.AddRange((JsonSerializer.Deserialize<Recent[]>(File.ReadAllText(historyPath))??[]).Where(r=>!string.IsNullOrWhiteSpace(r?.Asset)).Take(4));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){recent.Clear();}
        DrawRecent();
    }
    void Remember(Recent item){
        if(item.Asset.Equals(example,StringComparison.OrdinalIgnoreCase))return;
        recent.RemoveAll(x=>x.Asset.Equals(item.Asset,StringComparison.OrdinalIgnoreCase));
        recent.Insert(0,item);if(recent.Count>4)recent.RemoveAt(4);WriteHistory();
    }
    void WriteHistory(){
        DrawRecent();
        try{Directory.CreateDirectory(Path.GetDirectoryName(historyPath)!);File.WriteAllText(historyPath,JsonSerializer.Serialize(recent));}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="无法保存最近打开记录";}
    }
    void Forget(object s,RoutedEventArgs e){recent.Clear();WriteHistory();}
    void DrawRecent(){
        RecentItems.Children.Clear();
        ClearHistory.Visibility=recent.Count>0?Visibility.Visible:Visibility.Collapsed;
        if(recent.Count==0)RecentItems.Children.Add(new TextBlock{Text="暂无打开记录",Margin=new Thickness(0,8,0,8),Foreground=BlueprintArt.Ink("#ADADAD")});
        foreach(var r in recent){
            var content=new StackPanel{Width=280};
            content.Children.Add(new TextBlock{Text=Path.GetFileName(r.Asset),TextTrimming=TextTrimming.CharacterEllipsis,FontWeight=FontWeights.SemiBold});
            content.Children.Add(new TextBlock{Text=IsProject(r.Asset)?"蓝图工程":r.Map==null?IsGraph(r.Asset)?"保存的图":"未指定映射":Path.GetFileName(r.Map),TextTrimming=TextTrimming.CharacterEllipsis,FontSize=12,Foreground=BlueprintArt.Ink("#ADADAD")});
            var b=new Button{Content=content,Padding=new Thickness(8),HorizontalAlignment=HorizontalAlignment.Left,ToolTip=r.Asset+"\n"+r.Map};
            b.Click+=async(_,_)=>await OpenRecent(r);
            RecentItems.Children.Add(b);
        }
    }
    async Task Start(string[] args){
        Width=Math.Min(Width,SystemParameters.WorkArea.Width*.95);Height=Math.Min(Height,SystemParameters.WorkArea.Height*.95);
        EventSampleButton.Visibility=File.Exists(eventSample)?Visibility.Visible:Visibility.Collapsed;
        SamplePanel.Visibility=File.Exists(example)?Visibility.Visible:Visibility.Collapsed;
        ReadHistory();ShowImport();
        if(args.Length==0)return;
        var files=args.Where(f=>IsProject(f)||IsAsset(f)||Directory.Exists(f)||f.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||f.EndsWith(".jmap",StringComparison.OrdinalIgnoreCase)||f.EndsWith(".pak",StringComparison.OrdinalIgnoreCase)).ToArray();
        AcceptFiles(files.Select(Path.GetFullPath).ToArray());
        if(ImportError.Visibility==Visibility.Visible||(draft.Assets.Length==0&&string.IsNullOrWhiteSpace(ExePath.Text))||draft.Paks.Length!=0){
            if(draft.Paks.Length>0)PakPassword.Focus();
            return;
        }
        if(args.FirstOrDefault(a=>!files.Contains(a)) is string fn){
            if(fn.StartsWith("/Script/",StringComparison.OrdinalIgnoreCase)&&ExePath.Text!="")draft=draft with{Tabs=[new(NativeFile,fn)]};
            else if(draft.Assets.Length>0)draft=draft with{Tabs=[new(draft.Assets[0],fn)]};
        }
        await ApplyDraft();
    }
}
