using System.Diagnostics;
using Contoso.Scenarios;
using Microsoft.Diagnostics.NETCore.Client;

// Fixture generator (PLAN.md §9). Usage:
//   DumpDebugger.DumpGen <output.dmp> [--scenario <name>]
//   DumpDebugger.DumpGen --list
// The scenario runs in a child "victim" process; when it prints READY the driver writes a full
// dump of it and kills it.
if (args is ["--list"])
{
    foreach (Scenario s in ScenarioCatalog.All)
    {
        Console.WriteLine($"{s.Name,-16} {s.Description}");
    }

    return 0;
}

if (args is ["--victim", var victimScenario, ..])
{
    await ScenarioCatalog.Get(victimScenario).RunAsync();
    return 0;
}

if (args.Length < 1)
{
    Console.Error.WriteLine("Usage: DumpDebugger.DumpGen <output.dmp> [--scenario <name>] | --list");
    return 1;
}

string outputPath = Path.GetFullPath(args[0]);
string scenario = args.Length >= 3 && args[1] == "--scenario" ? args[2] : "simple";
Scenario definition = ScenarioCatalog.Get(scenario); // also validates the name before launching anything
bool crash = definition.Crashes;

ProcessStartInfo psi = new(Environment.ProcessPath!, $"--victim \"{scenario}\"")
{
    UseShellExecute = false,
    RedirectStandardOutput = true,
};

// A database the victim talks to lives here, in another process, as a real one would.
if (definition.NeedsSqlServer)
{
    psi.Environment[FakeSqlServer.PortVariable] = FakeSqlServer.Start().Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

// Crash scenarios are dumped by the runtime itself as the process dies (createdump), the way
// a real crash dump is captured, rather than by us while it's alive.
if (crash)
{
    Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
    File.Delete(outputPath);
    psi.Environment["DOTNET_DbgEnableMiniDump"] = "1";
    psi.Environment["DOTNET_DbgMiniDumpType"] = "4";
    psi.Environment["DOTNET_DbgMiniDumpName"] = outputPath;
    psi.Environment["DOTNET_CreateDumpDiagnostics"] = "1"; // createdump then says what it does, for the message below
    psi.RedirectStandardError = true;
}

using Process victim = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start victim process.");
if (crash)
{
    Task<string> output = victim.StandardOutput.ReadToEndAsync();
    Task<string> errors = victim.StandardError.ReadToEndAsync();
    Stopwatch ran = Stopwatch.StartNew();
    await victim.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90));
    ran.Stop();
    for (int i = 0; i < 100 && !File.Exists(outputPath); i++)
    {
        await Task.Delay(100);
    }

    if (File.Exists(outputPath))
    {
        Console.WriteLine($"Wrote dump: {outputPath}");
        return 0;
    }

    Console.Error.WriteLine($"The runtime did not write a crash dump. The sample ran for {ran.Elapsed.TotalSeconds:0.0} s and exited with code 0x{victim.ExitCode:X8}.");
    Console.Error.WriteLine($"Its output: {await ReadAsync(output)}");
    Console.Error.WriteLine($"Its errors: {await ReadAsync(errors)}");
    return 1;
}

Task deadline = Task.Delay(TimeSpan.FromSeconds(90));
string? line;
while (true)
{
    Task<string?> read = victim.StandardOutput.ReadLineAsync();
    if (await Task.WhenAny(read, deadline) == deadline)
    {
        Console.Error.WriteLine("Victim process did not signal readiness within 90 s.");
        victim.Kill(entireProcessTree: true);
        return 1;
    }

    line = await read;
    if (line is null or "READY")
    {
        break;
    }

    Console.WriteLine($"  victim: {line}");
}

if (line != "READY")
{
    Console.Error.WriteLine("Victim process exited before signalling readiness.");
    return 1;
}

Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
new DiagnosticsClient(victim.Id).WriteDump(DumpType.Full, outputPath);
victim.Kill(entireProcessTree: true);
Console.WriteLine($"Wrote dump: {outputPath}");
return 0;

// Something the sample started may still hold its output open, so don't wait for the end of it forever.
static async Task<string> ReadAsync(Task<string> text)
{
    try
    {
        string all = (await text.WaitAsync(TimeSpan.FromSeconds(5))).Trim();
        return all.Length == 0 ? "(none)" : all;
    }
    catch (TimeoutException)
    {
        return "(still open after 5 seconds)";
    }
}
