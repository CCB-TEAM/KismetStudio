namespace KismetStudio;
internal static class Arrange
{
    public static double Snap(double d)=>Math.Round(d/8)*8;
    public static void Apply(Graph g){
        if(g.Nodes.Count==0)return;
        var by=g.Owners();
        if(g.Nodes.Count(n=>n.Kind=="Event")>1){
            // Arrange disconnected event components independently, so their data branches cannot overlap.
            var adj=g.Wires.SelectMany(e=>new[]{(by[e.From],by[e.To]),(by[e.To],by[e.From])}).ToLookup(x=>x.Item1,x=>x.Item2);
            var todo=g.Nodes.ToHashSet();List<HashSet<Node>> components=[];
            foreach(var n in g.Nodes.Where(n=>n.Kind=="Event").Concat(g.Nodes)){
                if(!todo.Remove(n))continue;
                var q=new Queue<Node>();q.Enqueue(n);HashSet<Node> part=[n];
                while(q.TryDequeue(out var at))foreach(var other in adj[at])if(todo.Remove(other)){part.Add(other);q.Enqueue(other);}
                components.Add(part);
            }
            double y=0;
            foreach(var part in components){
                var section=new Graph{Nodes=g.Nodes.Where(part.Contains).ToList(),Wires=g.Wires.Where(e=>part.Contains(by[e.From])).ToList()};
                PlaceGraph(section,by);double shift=y-section.Nodes.Min(n=>n.Y);
                foreach(var node in section.Nodes)node.Y+=shift;
                y=Snap(section.Nodes.Max(n=>n.Y+n.Height)+160);
            }
            return;
        }
        PlaceGraph(g,by);
    }
    static void PlaceGraph(Graph g,Dictionary<string,Node> by){
        var prev=g.Wires.Where(w=>w.Type=="Exec").ToLookup(w=>by[w.To]);
        var next=g.Wires.Where(w=>w.Type=="Exec").ToLookup(w=>by[w.From]);
        var data=g.Wires.Where(w=>w.Type!="Exec").ToLookup(w=>by[w.To]);
        var placed=new HashSet<Node>();
        var bins=new Dictionary<int,List<Node>>();
        IEnumerable<int> Cells(double x,double w){for(int i=(int)Math.Floor((x-32)/256);i<=Math.Floor((x+w+32)/256);i++)yield return i;}
        void Place(Node n,double x,double y){
            if(!placed.Add(n))return;
            n.X=Snap(x);n.Y=Snap(y);
            var cells=Cells(n.X,n.Width).ToArray();
            var near=cells.Where(bins.ContainsKey).SelectMany(i=>bins[i]).Distinct().Where(o=>o.X+o.Width+32>n.X&&o.X<n.X+n.Width+32).OrderBy(o=>o.Y);
            foreach(var o in near)if(o.Y+o.Height+32>n.Y&&o.Y<n.Y+n.Height+32)n.Y=Snap(o.Y+o.Height+40);
            foreach(int i in cells){if(!bins.ContainsKey(i))bins[i]=[];bins[i].Add(n);}
        }
        foreach(var n in g.Nodes){
            if(n.Kind=="Operator"){Operators.Measure(n);continue;}
            double Space(Pin p)=>p.Label.Length*7.2+(p.Value!=""?Math.Min(156,p.Value.Length*7+26):0);
            double desired=Math.Max(n.Title.Length*8+71,n.Inputs.Select(Space).DefaultIfEmpty().Max()+n.Outputs.Select(Space).DefaultIfEmpty().Max()+74);
            n.Width=Math.Clamp(Snap(desired+8),n.LinearColor?264:n.Kind=="SwitchEnum"?256:n.Compact?112:160,496);
            n.Height=n.Compact?40:48+Math.Max(n.Inputs.Count,n.Outputs.Count)*32+(n.Kind=="SwitchEnum"?8:0);
        }
        // Classify feedback arcs before choosing columns. Iterative DFS also handles large Ubergraphs.
        HashSet<Edge> back=[];var active=new HashSet<Node>();var done=new HashSet<Node>();
        foreach(var root in g.Nodes.Where(n=>n.Executable)){
            var stack=new Stack<(Node n,Edge? incoming,bool finish)>();stack.Push((root,null,false));
            while(stack.TryPop(out var t)){
                if(t.finish){active.Remove(t.n);done.Add(t.n);continue;}
                if(done.Contains(t.n))continue;
                if(!active.Add(t.n)){if(t.incoming!=null)back.Add(t.incoming);continue;}
                stack.Push((t.n,null,true));
                foreach(var e in next[t.n].Reverse())stack.Push((by[e.To],e,false));
            }
        }
        var counts=done.ToDictionary(n=>n,n=>prev[n].Count(e=>!back.Contains(e)));
        var queue=new Queue<Node>(g.Nodes.Where(n=>n.Executable&&counts[n]==0));
        List<Node> ordered=[];
        // Keep switch destinations in pin order, reserving a separate lane for their struct literals.
        var lanes=new Dictionary<Node,(double X,double Y)>();
        var structRows=new HashSet<Node>();
        void PlanSwitch(Node parent){
            var targets=next[parent].Where(e=>!back.Contains(e)).Select(e=>by[e.To]).Distinct()
                .Where(target=>prev[target].Where(e=>!back.Contains(e)).All(e=>by[e.From]==parent)).ToArray();
            var structs=targets.ToDictionary(t=>t,t=>data[t].Select(e=>by[e.From]).Where(v=>v.Kind=="MakeStruct").Distinct().ToArray());
            double width=structs.Values.SelectMany(nodes=>nodes).Select(v=>v.Width).DefaultIfEmpty().Max();
            double x=parent.X+parent.Width+(width==0?184:width+320),y=parent.Y;
            foreach(var target in targets){
                lanes[target]=(x,y);
                var inputs=structs[target];
                if(inputs.Length>0)structRows.Add(target);
                double dataHeight=inputs.Length==0?0:80+inputs.Sum(n=>n.Height+48)-48;
                y+=Math.Max(target.Height,dataHeight)+40;
            }
        }
        while(queue.TryDequeue(out var n)){
            var parents=prev[n].Where(e=>!back.Contains(e)).ToArray();
            double x=0,y=ordered.Count==0?0:ordered.Where(v=>v.Kind=="Event").Select(v=>v.Y+384).DefaultIfEmpty(352).Max();
            if(parents.Length>0){
                var main=parents.OrderByDescending(e=>by[e.From].X).First();
                var up=by[main.From];
                x=parents.Max(e=>by[e.From].X+by[e.From].Width)+112;
                int pin=up.Outputs.FindIndex(p=>p.Id==main.From);
                y=up.Y+(pin>0?Math.Max(304,up.Height+144):0);
                if(up.Kind=="Loop"&&pin==0)y=up.Y;
                if(n.Kind=="Return"&&parents.Length>1)y=parents.Max(e=>by[e.From].Y);
            }
            if(lanes.TryGetValue(n,out var lane)){x=lane.X;y=lane.Y;}
            Place(n,x,y);ordered.Add(n);
            if(n.Kind=="SwitchEnum")PlanSwitch(n);
            foreach(var e in next[n])if(!back.Contains(e)&&--counts[by[e.To]]==0)queue.Enqueue(by[e.To]);
        }
        foreach(var root in ordered){
            var todo=new Queue<Node>();todo.Enqueue(root);
            while(todo.TryDequeue(out var target)){
                bool paired=structRows.Contains(target);
                double row=target.Y+(paired?80:target.Height+64);
                var inputs=paired?data[target].OrderByDescending(e=>by[e.From].Kind=="MakeStruct"):data[target];
                foreach(var e in inputs){
                    var src=by[e.From];if(placed.Contains(src))continue;
                    double x=target.X-src.Width-80;
                    Place(src,x,target.Executable?row:Math.Max(target.Y,row-target.Height-64));
                    row=src.Y+src.Height+48;todo.Enqueue(src);
                }
            }
        }
        double floor=g.Nodes.Max(n=>n.Y+n.Height)+144;int spare=0;
        foreach(var n in g.Nodes.Where(n=>!placed.Contains(n))){Place(n,(spare%10)*512,floor+spare/10*272);spare++;}
    }
}
