using System.IO.Pipes;
using DumpDebugger.Core.Rpc;
using DumpDebugger.Worker;

if (args.Length < 1)
{
    await Console.Error.WriteLineAsync("Usage: DumpDebugger.Worker <pipeName> [seconds to wait for the app]");
    return 1;
}

string pipeName = args[0];

await using NamedPipeServerStream pipe = new(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

// The app connects right after starting this process, and gives up after 15 seconds. If it died before
// that, nobody will ever connect, and nobody is left to kill this process.
int patience = args.Length > 1 && int.TryParse(args[1], out int seconds) ? seconds : 60;
using (CancellationTokenSource giveUp = new(TimeSpan.FromSeconds(patience)))
{
    try
    {
        await pipe.WaitForConnectionAsync(giveUp.Token);
    }
    catch (OperationCanceledException)
    {
        await Console.Error.WriteLineAsync($"Nothing connected within {patience} seconds.");
        return 1;
    }
}

// One dump per worker process: it stays loaded for the life of the pipe connection so every
// query after "dump.open" reuses it. The host kills the process when the dump is closed.
using WorkerHandlers handlers = new();
#pragma warning disable CA2000 // It lives as long as the process, which exits as soon as the connection completes.
RpcConnection connection = new(pipe, handlers.HandleAsync);
#pragma warning restore CA2000
connection.Start();
await connection.Completion;
return 0;
