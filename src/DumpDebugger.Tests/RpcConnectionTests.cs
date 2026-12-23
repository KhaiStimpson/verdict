using System.IO.Pipes;
using System.Text.Json;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Tests;

public class RpcConnectionTests
{
    private static async Task<(NamedPipeServerStream Server, NamedPipeClientStream Client)> PipesAsync()
    {
        string name = $"verdict-rpc-{Guid.NewGuid():N}";
        NamedPipeServerStream server = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        NamedPipeClientStream client = new(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await Task.WhenAll(server.WaitForConnectionAsync(), client.ConnectAsync());
        return (server, client);
    }

    [Fact]
    public async Task A_cancel_that_follows_its_request_immediately_is_not_lost()
    {
        // Both frames of every pair are readable at once, so the cancel is dispatched right behind its request.
        const int requests = 200;
        MemoryStream frames = new();
        for (int i = 0; i < requests; i++)
        {
            frames.Write(RpcFrame.Encode(RpcMessage.Request($"r{i}", "wait", null)));
            frames.Write(RpcFrame.Encode(RpcMessage.Notification(RpcConnection.CancelMethod, ContractJson.ToElement(new CancelParams($"r{i}")))));
        }

        frames.Position = 0;
        int cancelled = 0;
        TaskCompletionSource all = new();
        await using RpcConnection connection = new(new ReadThenHang(frames), async (_, _, context) =>
        {
            try
            {
                await Task.Delay(Timeout.Infinite, context.Cancellation);
            }
            finally
            {
                if (Interlocked.Increment(ref cancelled) == requests)
                {
                    all.TrySetResult();
                }
            }

            return null;
        });
        connection.Start();

        await Task.WhenAny(all.Task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Equal(requests, cancelled);
    }

    /// <summary>Hands out what it has without ever going async, then waits like an idle pipe. Writes go nowhere.</summary>
    private sealed class ReadThenHang(MemoryStream input) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int read = input.Read(buffer.Span);
            if (read == 0)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return read;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }

    [Fact]
    public async Task A_call_that_is_already_cancelled_is_never_sent()
    {
        (NamedPipeServerStream server, NamedPipeClientStream client) = await PipesAsync();
        int handled = 0;
        await using RpcConnection worker = new(server, (_, _, _) =>
        {
            Interlocked.Increment(ref handled);
            return Task.FromResult<JsonElement?>(null);
        });
        await using RpcConnection caller = new(client);
        worker.Start();
        caller.Start();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.CallRawAsync("late", null, new CancellationToken(canceled: true)).WaitAsync(TimeSpan.FromSeconds(10)));
        await caller.CallRawAsync("next", null).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, handled);
    }

    [Fact]
    public async Task A_call_after_the_connection_closed_fails_instead_of_waiting_forever()
    {
        (NamedPipeServerStream server, NamedPipeClientStream client) = await PipesAsync();
        await using RpcConnection caller = new(client);
        caller.Start();
        await server.WriteAsync(new byte[] { 0xFF, 0xFF, 0xFF, 0x7F }); // a frame length no reader accepts
        await caller.Completion.WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<IOException>(() => caller.CallRawAsync("anything", null).WaitAsync(TimeSpan.FromSeconds(5)));
        await server.DisposeAsync();
    }
}
