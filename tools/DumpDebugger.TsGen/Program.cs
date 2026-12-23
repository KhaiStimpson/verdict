using DumpDebugger.TsGen;

// Usage: DumpDebugger.TsGen <out.ts>
if (args.Length < 1)
{
    Console.Error.WriteLine("Usage: DumpDebugger.TsGen <out.ts>");
    return 1;
}

string outPath = Path.GetFullPath(args[0]);
string generated = TsGenerator.Generate();

File.WriteAllText(outPath, generated);
Console.WriteLine($"Wrote {outPath}");
return 0;
