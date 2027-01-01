namespace KismetStudio;

internal static class Operators
{
    // A K2 display form keeps the underlying call, overload and ordered pins intact.
    public static void Style(Node n){
        if(n.Kind!="Pure"||n.Outputs.Count!=1||n.Inputs.Count is <1 or >2)return;
        string id=n.Detail.Split(" · ")[0];
        string library=id.Split(':')[0].Split('.').Last(),fn=id.Split(':').Last();
        if(library is not ("KismetMathLibrary" or "KismetStringLibrary" or "KismetArrayLibrary" or "KismetSystemLibrary" or "KismetTextLibrary"))return;
        string op=fn.Split('_')[0] switch {
            "Add"=>"+", "Subtract"=>"−", "Multiply"=>"×", "Divide"=>"÷", "Percent" or "FMod"=>"%", "MultiplyMultiply"=>"^",
            "Less"=>"<", "Greater"=>">", "LessEqual"=>"≤", "GreaterEqual"=>"≥", "EqualEqual"=>"==", "NotEqual"=>"≠",
            "BooleanAND"=>"AND", "BooleanOR"=>"OR", "BooleanXOR"=>"XOR", "BooleanNAND"=>"NAND", "BooleanNOR"=>"NOR",
            "Not" when fn=="Not_PreBool"=>"NOT", "And"=>"&", "Or"=>"|", "Xor"=>"^", "Not"=>"~",
            "Max" or "FMax" or "MaxInt64"=>"Max", "Min" or "FMin" or "MinInt64"=>"Min", "Abs" or "AbsInt"=>"Abs",
            "Concat"=>"Append", "Conv"=>"→", "NegateVector"=>"−", "Array" when fn=="Array_Length"=>"Length", _=>""};
        if(op=="")return;
        n.Kind="Operator";n.Title=op;
    }
    public static double ValueSpace(Node n)=>n.Inputs.Max(p=>p.Value.Length==0?0:Math.Min(144,24+8*p.Value.Length));
    public static void Measure(Node n){
        n.Width=Math.Ceiling((88+Math.Max(24,n.Title.Length*12)+ValueSpace(n))/8)*8;
        n.Height=n.Inputs.Count==1?48:80;
    }
    public static void Upgrade(Graph graph){
        foreach(var n in graph.Nodes){if(n.Kind=="Pure")Style(n);if(n.Kind=="Operator")Measure(n);else n.Height=n.Compact?40:48+32*Math.Max(n.Inputs.Count,n.Outputs.Count);}
    }
}
