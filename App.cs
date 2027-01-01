namespace KismetStudio;
internal static class Program
{
    [STAThread] public static int Main(string[] args){
        bool export=args.FirstOrDefault()=="--export";
        try{
            var app=new Application();
            if(export){
                if(args.Length<4)throw new ArgumentException("--export package.uasset function output.k2graph [reflection.jmap] [5.6]");
                var file=Path.GetFullPath(args[3]);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var doc=Decompiler.Run(new Package(args[1],args.ElementAtOrDefault(4),args.ElementAtOrDefault(5)??"自动"),args[2]);
                doc.Save(file);
                var g=doc.Recommended;
                if(g.Nodes.Count==0)throw new InvalidDataException(g.Notes.FirstOrDefault()??"无可绘制的节点");
                BlueprintArt.Export(g,Path.ChangeExtension(file,"png"),false);
                BlueprintArt.Export(g,Path.ChangeExtension(file,"entry.png"),true);
                Console.WriteLine($"{doc.Asset}.{doc.Function}: {doc.Script.Length} ops · {g.Nodes.Count} nodes · {g.Wires.Count} wires · {doc.Defaults.Count} defaults · {doc.Events.Count} events · {g.Folds.Count} folds · {g.Nodes.Count(n=>n.Kind=="Operator")} compact operators");
                foreach(var note in g.Notes.Take(10))Console.WriteLine(note);
                return 0;
            }
            return app.Run(new StudioWindow(args));
        }catch(Exception ex){if(export)Console.Error.WriteLine(ex);else MessageBox.Show(ex.Message,"Kismet Studio");return 1;}
    }
}
