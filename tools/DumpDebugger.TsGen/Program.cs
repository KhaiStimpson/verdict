using DumpDebugger.TsGen;

// Usage: DumpDebugger.TsGen <out.ts>
if (args.Length < 1)
{
    Console.Error.WriteLine("Usage: DumpDebugger.TsGen <out.ts>");
    return 1;
}

var outPath = Path.GetFullPath(args[0]);
var generated = TsGenerator.Generate();

File.WriteAllText(outPath, generated);
Console.WriteLine($"Wrote {outPath}");
return 0;
