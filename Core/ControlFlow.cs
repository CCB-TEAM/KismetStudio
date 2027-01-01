namespace KismetStudio;

// Each transfer retains its continuation stack. An identical PC can resume at different labels.
sealed class ControlFlow
{
    public Dictionary<int,J> Code {get;}
    public List<Transfer> Edges {get;}=[];
    public List<string> Notes {get;}=[];
    public HashSet<int> Live {get;}=[];
    public ILookup<int,Transfer> Out {get;}
    public ILookup<int,Transfer> In {get;}
    readonly Dictionary<int,int> next=new();
    public int Next(int pc)=>next.GetValueOrDefault(pc,-1);
    public ControlFlow(J[] script,IEnumerable<int> entries,string? dispatcher=null){
        Code=script.ToDictionary(x=>x.I("StatementIndex"));
        var keys=Code.Keys.ToArray();
        for(int i=1;i<keys.Length;i++)next[keys[i-1]]=keys[i];
        var q=new Queue<(int pc,int[] stack)>();
        var visited=new HashSet<(int,string)>();
        q.Enqueue((keys.First(),[]));
        int dispatch=Code.FirstOrDefault(k=>k.Value.Token()=="ComputedJump").Key;
        int[]? initial=null;
        while(q.TryDequeue(out var state)){
            var (pc,stack)=state;
            string key=string.Join(',',stack);
            if(!visited.Add((pc,key)))continue;
            if(visited.Count>60000){Notes.Add("控制流达到状态上限，保留剩余脚本");break;}
            if(stack.Length>48||!Code.TryGetValue(pc,out var x)){Notes.Add($"L{pc} 未解析的目标或执行栈过深");continue;}
            Live.Add(pc);
            void Move(int dest,string arm="Next",int[]? after=null){
                after??=stack;
                Edges.Add(new(pc,dest,arm,key,string.Join(',',after)));
                q.Enqueue((dest,after));
            }
            void Pop(string arm){if(stack.Length>0)Move(stack[^1],arm,stack[..^1]);else Notes.Add($"L{pc} 空执行流栈");}
            if(dispatcher!=null&&initial!=null){
                var action=x.Inner().List("Parameters").FirstOrDefault(a=>a.At("Struct").Name()=="LatentActionInfo").List("Properties");
                if(action.Length>=4&&action[2].S("Value")==dispatcher&&action[3].Token()=="Self"&&int.TryParse(Literal(action[0]),out int resume)&&Code.ContainsKey(resume))Move(resume,"Latent",initial);
            }
            switch(x.Token()){
                case "Return":case "EndOfScript":break;
                case "Jump": Move(x.I("CodeOffset"),"Jump");break;
                case "JumpIfNot": Move(Next(pc),"True");Move(x.I("CodeOffset"),"False");break;
                case "PushExecutionFlow":Move(Next(pc),"Push",[..stack,x.I("PushingAddress")]);break;
                case "PopExecutionFlowIfNot":Move(Next(pc),"True");Pop("False");break;
                case "PopExecutionFlow":Pop("Resume");break;
                case "ComputedJump":
                    var arg=x.At("CodeOffsetExpression");
                    if(int.TryParse(Literal(arg),out var d))Move(d,"Dispatch");
                    else if(dispatcher!=null&&pc==dispatch){initial=stack;foreach(int i in entries.Distinct())Move(i,"Dispatch");}
                    else Notes.Add($"L{pc} 动态入口未解析");break;
                default:Move(Next(pc));break;
            }
        }
        Out=Edges.ToLookup(e=>e.From); In=Edges.ToLookup(e=>e.To);
    }
    // Find the defining evaluation along every predecessor path, stopping on writes.
    public int? Definition(int use,string name,Dictionary<int,HashSet<string>> defs){
        var q=new Queue<(int,string)>();var seen=new HashSet<(int,string)>();
        if(In[use].Any(t=>t.Arm=="Latent"))return null;
        foreach(var t in In[use])q.Enqueue((t.From,t.Stack));
        int? found=null;
        while(q.TryDequeue(out var s)){
            if(!seen.Add(s))continue;
            if(seen.Count>5000)return null;
            if(defs.TryGetValue(s.Item1,out var writes)&&writes.Contains(name)){
                if(found!=null&&found!=s.Item1)return null;
                found=s.Item1;continue;
            }
            var prev=In[s.Item1].Where(e=>e.After==s.Item2).ToArray();
            if(prev.Any(p=>p.Arm=="Latent"))return null;
            if(prev.Length==0)return null;
            foreach(var p in prev)q.Enqueue((p.From,p.Stack));
        }
        return found;
    }
}
