namespace KismetStudio;
public record Transfer(int From,int To,string Arm,string Stack,string After);
public record Op(int Offset,string Opcode,string Expression);
public record Fold(string Rule,int[] Owned,string Reason,string[] Checks);
public record Pin(string Id,string Label,string Type,string Value="",bool Ref=false);
public record Edge(string From,string To,string Type,string Role="");
public class Node:INotifyPropertyChanged
{
    public string Id {get;set;}="";
    public string Title {get;set;}="";
    public string Kind {get;set;}="";
    [JsonIgnore] public string? TargetFile {get;set;}
    [JsonIgnore] public string? TargetFunction {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] public string? NativePath {get;set;}
    public string? Declaration {get;set;}
    public string Detail {get;set;}="";
    public HashSet<string> Scopes {get;set;}=[];
    public string? EventName {get;set;}
    public List<int> Offsets {get;set;}=[];
    public List<Pin> Inputs {get;set;}=[];
    public List<Pin> Outputs {get;set;}=[];
    [JsonIgnore] public HashSet<string> Linked {get;}=[];
    public double Width {get;set;}
    public double Height {get;set;}
    public double X {get;set;}
    public double Y {get;set;}
    [JsonIgnore] public bool LinearColor=>Kind=="MakeStruct"&&Outputs.Count==1&&Outputs[0].Type=="Struct LinearColor"&&
        Inputs.Count==4&&Inputs[0].Label=="R"&&Inputs[1].Label=="G"&&Inputs[2].Label=="B"&&Inputs[3].Label=="A";
    [JsonIgnore] public bool Compact=>Kind=="Get"&&Inputs.Count==0;
    [JsonIgnore] public bool Executable=>Inputs.Concat(Outputs).Any(p=>p.Type=="Exec");
    [JsonIgnore] public Point Location {get=>new(X,Y);set{if(value==Location)return;X=value.X;Y=value.Y;PropertyChanged?.Invoke(this,new(nameof(Location)));}}
    public event PropertyChangedEventHandler? PropertyChanged;
    public Pin In(string name,string type,string value="",bool byRef=false){var p=new Pin(Id+".i"+Inputs.Count,name,type,value,byRef);Inputs.Add(p);return p;}
    public Pin Out(string name,string type,bool byRef=false){var p=new Pin(Id+".o"+Outputs.Count,name,type,"",byRef);Outputs.Add(p);return p;}
    public double Row(int i)=>Kind=="Operator"?24+32*i:Compact?20:56+32*i+(Kind=="SwitchEnum"&&i==Outputs.Count-1?8:0);
    public Point Anchor(Pin p){int i=Inputs.IndexOf(p);return i>=0?new(X+16,Y+Row(i)):new(X+Width-16,Y+(Kind=="Operator"?Height/2:Row(Outputs.IndexOf(p))));}
}
public class Graph
{
    public List<Node> Nodes {get;set;}=[];
    public List<Edge> Wires {get;set;}=[];
    public List<Fold> Folds {get;set;}=[];
    public List<string> Notes {get;set;}=[];
    public Dictionary<string,Node> Owners()=>Nodes.SelectMany(n=>n.Inputs.Concat(n.Outputs).Select(p=>(p.Id,n))).ToDictionary(t=>t.Id,t=>t.n);
}
public record Blueprint(string Asset,string Parent,string Function,List<DefaultField> Defaults,Op[] Script,List<Transfer> Flow,Graph Recommended,Graph Expanded)
{
    public List<EventSource> Events {get;init;}=[];
    public static JsonSerializerOptions Options {get;}=new(){WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    public void Save(string file)=>File.WriteAllText(file,JsonSerializer.Serialize(this,Options));
    public static Blueprint Load(string file)=>JsonSerializer.Deserialize<Blueprint>(File.ReadAllText(file),Options)??throw new InvalidDataException("无效图文件");
}
