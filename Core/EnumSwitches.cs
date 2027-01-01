using System.Globalization;
using System.Text.RegularExpressions;
namespace KismetStudio;

public sealed partial class Decompiler
{
    sealed record EnumTest(int Compare,int Branch,J Selector,string EnumId,long Value,Transfer[] Hits,Transfer[] Misses);
    sealed record SwitchArm(string Label,string Role,Transfer[] Transfers);
    sealed record EnumSwitch(J Selector,string EnumId,SwitchArm[] Arms,int[] Owned,string Source);
    readonly Dictionary<int,EnumSwitch> enumSwitches=[];

    string SelectorEnum(J selector){
        var variable=selector.At("Variable");
        var reference=variable.At("Property").At("Enum");
        if(reference.Name()==""){
            var property=selector.Token() switch {
                "LocalVariable" or "LocalOutVariable"=>locals.GetValueOrDefault(selector.Var()),
                "InstanceVariable" or "DefaultVariable"=>package.Class.List("ChildProperties").FirstOrDefault(p=>p.Name()==selector.Var()),
                _=>default
            };
            reference=property.At("Enum");
        }
        return reference.Name()!=""?package.EnumId(reference):package.FieldEnum(variable)??"";
    }

    EnumTest? ReadEnumTest(int at){
        var op=At(at);var test=op.Rhs();int branch=Next(at);var jump=At(branch);
        if(!flow.Live.Contains(at)||!TempWrite(op)||
           test.Token() is not ("CallMath" or "FinalFunction")||!Conditional(jump)||
           jump.At("BooleanExpression").Token()!="LocalVariable"||Condition(jump)!=Dest(op)||
           flow.In[branch].Any(t=>t.From!=at)||!flow.Out[at].Any()||flow.Out[at].Any(t=>t.To!=branch||t.Arm!="Next"))return null;
        var fn=test.At("Function");
        if(fn.S("ObjectPath") is not ("" or "/Script/Engine"))return null;
        string comparison=fn.Name();
        bool unequal=comparison=="KismetMathLibrary:NotEqual_ByteByte";
        if(!unequal&&comparison!="KismetMathLibrary:EqualEqual_ByteByte")return null;
        var args=Args(test);
        if(args.Length!=2)return null;
        // Never reduce the number of evaluations of a call, a context or a mutable expression.
        static bool LiteralByte(J expr)=>expr.Token() is "ByteConst" or "IntConstByte" or "IntConst" or "IntOne" or "IntZero";
        var (selector,constant)=LiteralByte(args[0])?(args[1],args[0]):(args[0],args[1]);
        if(selector.Token() is not ("LocalVariable" or "LocalOutVariable" or "InstanceVariable" or "DefaultVariable")||
           selector.Var()==""||!LiteralByte(constant)||!byte.TryParse(Literal(constant),NumberStyles.None,CultureInfo.InvariantCulture,out byte value))return null;
        string id=SelectorEnum(selector);if(id=="")return null;
        // NotEqual returns false for a matching case. Follow the actual VM arms including stack pops.
        var hits=flow.Out[branch].Where(t=>t.Arm==(unequal?"False":"True")).ToArray();
        var misses=flow.Out[branch].Where(t=>t.Arm==(unequal?"True":"False")).ToArray();
        int arrivals=flow.In[branch].Count();
        if(arrivals==0||hits.Length!=arrivals||misses.Length!=arrivals||
           flow.Out[branch].Any(t=>!flow.Live.Contains(t.To)))return null;
        return new(at,branch,selector,id,value,hits,misses);
    }

    void FindEnumSwitches(List<Candidate> pool,ILookup<string,int> uses){
        // A normal if/else chain can look identical. Require the K2 switch scratch variable
        // and account for every use, including reads in the case bodies and after the join.
        foreach(var slot in script.Where(s=>s.Token() is "LetBool" or "Let").GroupBy(Dest)){
            if(!Regex.IsMatch(slot.Key,@"\AK2Node_SwitchEnum_CmpSuccess(?:_[0-9]+)?\z"))continue;
            var tests=new Dictionary<int,EnumTest>();
            foreach(var op in slot){
                var test=ReadEnumTest(op.I("StatementIndex"));
                if(test!=null)tests.Add(test.Compare,test);
            }
            if(tests.Count!=slot.Count()||uses[slot.Key].Count()!=tests.Count*2)continue;
            var consumed=new HashSet<int>();
            foreach(var first in tests.Values){
                if(consumed.Contains(first.Compare))continue;
                List<EnumTest> chain=[first];
                consumed.Add(first.Compare);
                bool safe=true;
                while(true){
                    var last=chain[^1];var targets=last.Misses.Select(t=>t.To).Distinct().ToArray();
                    if(targets.Length!=1||!tests.TryGetValue(targets[0],out var next))break;
                    if(!consumed.Add(next.Compare)){safe=false;break;}
                    if(next.EnumId!=first.EnumId||!J.DeepEquals(first.Selector,next.Selector)||
                       flow.In[next.Compare].Any(t=>t.From!=last.Branch||t.Arm!=last.Misses[0].Arm))safe=false;
                    chain.Add(next);
                }
                if(!safe||chain.Count<2||chain.DistinctBy(t=>t.Value).Count()!=chain.Count)continue;
                var owned=chain.SelectMany(test=>new[]{test.Compare,test.Branch}).ToHashSet();
                var tail=chain[^1];var fallback=tail.Misses;
                int end=fallback[0].To;
                // Own the trailing jump only if there is no other way to enter it.
                if(fallback.All(t=>t.To==end)&&At(end).Token() is ("Jump" or "PopExecutionFlow")&&
                   flow.In[end].All(t=>t.From==tail.Branch&&t.Arm==fallback[0].Arm)){
                    var transfers=flow.Out[end].ToArray();
                    if(transfers.Length!=fallback.Length||transfers.Any(t=>!flow.Live.Contains(t.To)))continue;
                    owned.Add(end);fallback=transfers;
                }
                if(chain.SelectMany(t=>t.Hits).Concat(fallback).Any(t=>owned.Contains(t.To)))continue;
                List<SwitchArm> arms=[];
                List<string> checks=[first.EnumId,"同一枚举输入，比较结果仅供条件跳转使用"];
                static string Targets(Transfer[] exits)=>string.Join(", ",exits.Select(t=>"L"+t.To).Distinct());
                int named=0;
                foreach(var test in chain){
                    string number=test.Value.ToString(CultureInfo.InvariantCulture);
                    string? mapped=package.EnumName(first.EnumId,test.Value);
                    if(!string.IsNullOrEmpty(mapped))named++;
                    string label=string.IsNullOrEmpty(mapped)?number:mapped;
                    arms.Add(new(label,"Case "+number,test.Hits));
                    checks.Add($"{number}   {label}   →   {Targets(test.Hits)}");
                }
                arms.Add(new("Default","Default",fallback));checks.Add("Default   →   "+Targets(fallback));
                string source=named==0?"枚举数值":named==chain.Count?"jmap":$"jmap · {named}/{chain.Count}";
                var plan=new EnumSwitch(first.Selector,first.EnumId,arms.ToArray(),owned.Order().ToArray(),source);
                var fold=new Fold("Switch on Enum",plan.Owned,$"{first.EnumId.Split('.').Last()} · {chain.Count} 个枚举分支 · {source}",checks.ToArray());
                pool.Add(new(fold,plan.Owned.Length*2,()=>{
                    enumSwitches.Add(first.Compare,plan);
                    skip.UnionWith(plan.Owned.Where(i=>i!=first.Compare));
                }));
            }
        }
    }

    void EmitEnumSwitch(EnumSwitch plan){
        string name=plan.EnumId.Split('.').Last();
        var node=Make("Switch on "+name,"SwitchEnum",true,$"Switch on Enum · {plan.EnumId} · {plan.Source}");
        node.Offsets=plan.Owned.ToList();
        Input(node,"Selection",plan.Selector,"Enum "+name);
        foreach(var arm in plan.Arms)node.Out(arm.Label,"Exec");
    }
}
