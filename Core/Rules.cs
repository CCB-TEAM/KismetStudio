namespace KismetStudio;
public sealed partial class Decompiler
{
    sealed record Loop(int Start,int Latch,int Body,int Exit,J Array,string Index,int[] Owned,Dictionary<int,string> Gets);
    sealed record Candidate(Fold Fold,int Weight,Action Apply);
    J At(int pc)=>flow.Code.GetValueOrDefault(pc);
    int Next(int pc)=>flow.Next(pc);
    static string Dest(J s)=>s.At("Variable").Var();
    static J[] Args(J s)=>s.Inner().List("Parameters");
    static bool Conditional(J s)=>s.Token() is "JumpIfNot" or "PopExecutionFlowIfNot";
    static string Condition(J s)=>s.At("BooleanExpression").Var();
    static IEnumerable<string> References(J x){
        if(x.ValueKind==JsonValueKind.Object){
            if(x.Token() is "LocalVariable" or "LocalOutVariable")yield return x.Var();
            foreach(var p in x.EnumerateObject())if(p.Name is not ("Owner" or "Property" or "RValuePointer"))foreach(var name in References(p.Value))yield return name;
        }else if(x.ValueKind==JsonValueKind.Array)foreach(var item in x.EnumerateArray())foreach(var name in References(item))yield return name;
    }
    void FindRules(){
        List<Candidate> pool=[];
        var uses=script.SelectMany(s=>References(s).Select(v=>(v,pc:s.I("StatementIndex")))).ToLookup(t=>t.v,t=>t.pc);
        FindEnumSwitches(pool,uses);
        foreach(var (a,x) in flow.Code){
            if(binding!=null&&!flow.Live.Contains(a))continue;
            int b=Next(a),c=Next(b);J y=At(b),z=At(c);
            if(x.Rhs().Token()=="DynamicCast"&&TempWrite(x)&&TempWrite(y)&&y.Rhs().Token()=="Cast"&&y.Rhs().S("ConversionType").Contains("ToBool")&&
               Dest(x)==y.Rhs().At("Target").Var()&&Conditional(z)&&Condition(z)==Dest(y)&&uses[Dest(y)].Count()==2&&
               flow.In[b].All(t=>t.From==a)&&flow.In[c].All(t=>t.From==b)){
                pool.Add(new(new("DynamicCast",[a,b,c],"转换结果决定成功与失败出口",["同一对象","布尔结果不外流","双出口"]),5,()=>{casts[a]=c;skip.UnionWith([b,c]);}));
            }
            if(x.Rhs().Func()=="GetDataTableRowFromName"&&TempWrite(x)&&Conditional(y)&&Dest(x)==Condition(y)&&uses[Dest(x)].Count()==2&&flow.In[b].All(t=>t.From==a)){
                pool.Add(new(new("DataTable",[a,b],"行查询的返回值仅用于分支",["返回值来源","分支方向"]),4,()=>{rowChecks[a]=b;skip.Add(b);}));
            }
            if(x.Token()!="PushExecutionFlow")continue;
            int dest=x.I("PushingAddress");
            if(!flow.In[dest].Any(t=>t.Stack.Length>t.After.Length))continue;
            var loop=MatchLoop(a,dest,uses);
            if(loop!=null){
                pool.Add(new(new("ForEachLoop",loop.Owned,"归纳变量、取元素与栈回边符合标准循环",["从零开始","索引快照","长度比较","同源数组","自增回边","出口保留"]),20,()=>{
                    loops[loop.Start]=loop;
                    skip.UnionWith(loop.Owned.Where(i=>i!=loop.Start));
                    foreach(var item in loop.Gets)loopElements[item.Key]=(item.Value,loop.Start);
                }));
            }
            if(At(dest).Token() is not ("Return" or "EndOfScript")&&At(dest).Rhs().Func()!="Add_IntInt"&&flow.In[dest].All(t=>t.Stack.Length>t.After.Length))
                pool.Add(new(new("Sequence",[a],"后续分支通过执行栈继续",["有恢复地址","无外部前驱"]),1,()=>sequences.Add(a)));
        }
        foreach(var c in Choose(pool)){graph.Folds.Add(c.Fold);c.Apply();}
    }
    // Weighted set packing on connected conflict components. Unselected operations use base nodes.
    static IEnumerable<Candidate> Choose(List<Candidate> remaining){
        while(remaining.Count>0){
            var component=new List<Candidate>{remaining[0]};remaining.RemoveAt(0);
            for(int i=0;i<component.Count;i++)foreach(var other in remaining.Where(o=>o.Fold.Owned.Intersect(component[i].Fold.Owned).Any()).ToArray()){
                component.Add(other);remaining.Remove(other);
            }
            component=component.OrderByDescending(c=>c.Weight).ToList();
            List<Candidate> best=[],current=[];int score=-1,budget=12000;HashSet<int> taken=[];
            void Search(int i,int w){
                if(--budget<0)return;
                if(w>score){best=[..current];score=w;}
                if(i==component.Count||w+component.Skip(i).Sum(c=>c.Weight)<=score)return;
                var c=component[i];
                if(!taken.Overlaps(c.Fold.Owned)){
                    taken.UnionWith(c.Fold.Owned);current.Add(c);Search(i+1,w+c.Weight);current.RemoveAt(current.Count-1);taken.ExceptWith(c.Fold.Owned);
                }
                Search(i+1,w);
            }
            Search(0,0);foreach(var item in best)yield return item;
        }
    }
    Loop? MatchLoop(int push,int latch,ILookup<string,int> uses){
        int write=Next(latch),back=Next(write),head=At(back).I("CodeOffset");
        var add=Args(At(latch).Rhs());
        if(At(latch).Rhs().Func()!="Add_IntInt"||add.Length!=2||Literal(add[1])!="1"||At(back).Token()!="Jump"||head>=push||head<0)return null;
        string counter=add[0].Var();
        if(!IsTemp(counter)||Dest(At(write))!=counter||At(write).Rhs().Var()!=Dest(At(latch)))return null;
        int snapshot=flow.In[push].FirstOrDefault()?.From??-1;
        int branch=flow.In[snapshot].FirstOrDefault(e=>e.Arm=="True")?.From??-1;
        int compare=flow.In[branch].FirstOrDefault()?.From??-1;
        int length=flow.In[compare].FirstOrDefault()?.From??-1;
        if(!Conditional(At(branch))||At(compare).Rhs().Func()!="Less_IntInt"||At(length).Rhs().Func()!="Array_Length"||At(snapshot).Rhs().Var()!=counter)return null;
        var exits=flow.Out[branch].Where(t=>t.Arm=="False").ToArray();
        if(exits.Select(t=>t.To).Distinct().Count()!=1||!flow.Code.ContainsKey(exits[0].To))return null;
        if(At(branch).Token()=="PopExecutionFlowIfNot"){
            // All incoming stacks must pop the same outer continuation, never the loop latch.
            var arms=flow.Out[branch].Where(t=>t.Arm=="True").ToArray();
            if(arms.Length!=exits.Length||exits.Any(t=>t.Stack.Split(',').Last()!=t.To.ToString()||
                t.To==latch||!arms.Any(a=>a.Stack==t.Stack&&a.To==snapshot)))return null;
        }
        var cmp=Args(At(compare).Rhs());
        if(cmp.Length!=2||cmp[0].Var()!=counter||cmp[1].Var()!=Dest(At(length))||Condition(At(branch))!=Dest(At(compare)))return null;
        string index=Dest(At(snapshot));J array=Args(At(length).Rhs()).FirstOrDefault();
        int init=flow.In[head].FirstOrDefault(t=>t.From!=back)?.From??-1;
        int start=flow.In[init].FirstOrDefault()?.From??-1;
        if(new[]{start,init,length,compare,snapshot,latch,write}.Any(i=>!TempWrite(At(i))))return null;
        if(!IsTemp(index)||Dest(At(init))!=index||Dest(At(start))!=counter||Literal(At(init).Rhs())!="0"||Literal(At(start).Rhs())!="0")return null;
        Dictionary<int,string> gets=[];
        foreach(var i in uses[index].Distinct().Except([snapshot,init])){
            var args=Args(At(i));
            if(At(i).Func()!="Array_Get"||args.Length<3||args[0].Var()!=array.Var()||args[1].Var()!=index||
               args[2].Token()!="LocalVariable"||!IsTemp(args[2].Var()))return null;
            if(!flow.In[i].Any()||!flow.In[i].All(e=>e.After.Split(',').Contains(latch.ToString())))return null;
            gets[i]=args[2].Var();
        }
        if(gets.Count==0||array.Var()==""||uses[counter].Except([start,compare,snapshot,latch,write]).Any())return null;
        // Require a matching producer at both gather sites before sharing an input visually.
        List<int> internalOps=[start,init,length,compare,branch,snapshot,push,latch,write,back,..gets.Keys];
        if(head!=length){
            var prelude=flow.Code.Where(k=>k.Key>=head&&k.Key<length).ToArray();
            if(prelude.Length==0||prelude.Any(p=>!PureSetup(p.Value)))return null;
            foreach(int get in gets.Keys){
                int cursor=get;
                foreach(var original in prelude.Reverse()){
                    if(flow.In[cursor].Select(t=>t.From).Distinct().Count()!=1)return null;
                    int prev=flow.In[cursor].FirstOrDefault()?.From??-1;
                    if(prev<0||!Equivalent(original.Value,At(prev)))return null;
                    internalOps.Add(prev);cursor=prev;
                }
            }
        }
        if(flow.In[latch].Any(t=>t.After.Length>=t.Stack.Length)||flow.In[write].Any(t=>t.From!=latch)||
           flow.In[back].Any(t=>t.From!=write)||flow.In[push].Any(t=>t.From!=snapshot)||
           flow.In[init].Any(t=>t.From!=start)||flow.In[head].Any(t=>t.From!=back&&t.From!=init)||
           flow.In[compare].Any(t=>t.From!=length)||flow.In[branch].Any(t=>t.From!=compare)||
           flow.In[snapshot].Any(t=>t.From!=branch)||uses[Dest(At(latch))].Except([latch,write]).Any())return null;
        if(internalOps.Distinct().Count()!=internalOps.Count||uses[Dest(At(length))].Except([length,compare]).Any()||uses[Dest(At(compare))].Except([compare,branch]).Any())return null;
        return new(start,latch,Next(push),exits[0].To,array,index,internalOps.Order().ToArray(),gets);
    }
    bool PureSetup(J statement){
        if(statement.Token().StartsWith("Let")&&!TempWrite(statement))return false;
        if(statement.Token()=="SetArray"&&(statement.At("AssigningProperty").Token()!="LocalVariable"||!IsTemp(statement.At("AssigningProperty").Var())))return false;
        J x=statement.Rhs().Token()!=""?statement.Rhs():statement;
        return statement.Token()=="SetArray"&&statement.List("Elements").Length==0||package.Resolve(x)?.Pure==true||x.Func() is "GetEngineSubsystem" or "GetJSONArray";
    }
    static bool Equivalent(J a,J b)=>a.EnumerateObject().Where(p=>p.Name!="StatementIndex").All(p=>J.DeepEquals(p.Value,b.At(p.Name)));
}
