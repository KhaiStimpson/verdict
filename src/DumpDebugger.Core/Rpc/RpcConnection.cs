using System.Collections.Concurrent;
using System.Text.Json;

namespace DumpDebugger.Core.Rpc;

/// <summary>Context handed to a request handler: its cancellation, and a way
/// to push notifications (progress, streamed findings) while it runs.</summary>
public sealed class RpcCallContext(CancellationToken cancellation, RpcConnection connection)
{
    public CancellationToken Cancellation { get; } = cancellation;

    public Task NotifyAsync<T>(string method, T payload) => connection.NotifyAsync(method, payload);
}

public delegate Task<JsonElement?> RpcRequestHandler(string method, JsonElement? @params, RpcCallContext context);

/// <summary>
/// Symmetric JSON-RPC endpoint over a length-prefixed stream (see <see cref="RpcFrame"/>). Both
/// sides can call, notify and handle. Incoming requests run concurrently, each with its own
/// cancellation source, so a <c>$/cancel</c> notification aborts one request without touching
/// the others. Writes are serialized because notifications and responses interleave.
/// </summary>
public sealed class RpcConnection : IAsyncDisposable
{
    public const string CancelMethod = "$/cancel";

    private readonly Stream _stream;
    private readonly RpcRequestHandler? _handler;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement?>> _pending = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inflight = new();
    private readonly CancellationTokenSource _lifetime = new();
    private long _nextId;
    private Task? _readLoop;
    private volatile bool _closed;

    public RpcConnection(Stream stream, RpcRequestHandler? handler = null)
    {
        _stream = stream;
        _handler = handler;
    }

    public event Action<string, JsonElement?>? NotificationReceived;

    public Task Completion => _readLoop ?? Task.CompletedTask;

    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    public async Task<JsonElement?> CallRawAsync(string method, JsonElement? @params, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        string id = $"c{Interlocked.Increment(ref _nextId)}";
        TaskCompletionSource<JsonElement?> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;

        // The read loop marks itself closed before it fails what is pending, so one of the two sees this call.
        if (_closed)
        {
            _pending.TryRemove(id, out _);
            throw new IOException("RPC connection closed.");
        }

        try
        {
            await SendAsync(RpcMessage.Request(id, method, @params)).ConfigureAwait(false);
        }
        catch
        {
            _pending.TryRemove(id, out _);
            throw;
        }

        // Registered once the request is out: a cancel sent ahead of it would find nothing to cancel.
        await using CancellationTokenRegistration registration = ct.Register(() =>
        {
            if (_pending.TryRemove(id, out TaskCompletionSource<JsonElement?>? removed))
            {
                removed.TrySetCanceled(ct);
                _ = NotifyAsync(CancelMethod, new CancelParams(id));
            }
        });
        return await tcs.Task.ConfigureAwait(false);
    }

    public async Task<TResult?> CallAsync<TResult>(string method, object? @params = null, CancellationToken ct = default)
    {
        JsonElement? element = @params is null ? (JsonElement?)null : JsonSerializer.SerializeToElement(@params, @params.GetType(), ContractJson.Options);
        JsonElement? result = await CallRawAsync(method, element, ct).ConfigureAwait(false);
        return ContractJson.FromElement<TResult>(result);
    }

    public Task NotifyAsync<T>(string method, T payload) =>
        SendAsync(RpcMessage.Notification(method, ContractJson.ToElement(payload)));

    public async Task SendAsync(RpcMessage message)
    {
        byte[] frame = RpcFrame.Encode(message);
        await _writeLock.WaitAsync(_lifetime.Token).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(frame, _lifetime.Token).ConfigureAwait(false);
            await _stream.FlushAsync(_lifetime.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? failure = null;
        try
        {
            while (!_lifetime.IsCancellationRequested)
            {
                RpcMessage? message = await RpcFrame.ReadAsync(_stream, _lifetime.Token).ConfigureAwait(false);
                if (message is null)
                {
                    break;
                }

                Dispatch(message);
            }
        }
        catch (OperationCanceledException)
        {
        }
#pragma warning disable CA1031 // Whatever ends the loop, a notification handler included, is passed to the calls still waiting.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            failure = ex;
        }
        finally
        {
            _closed = true;
            foreach (TaskCompletionSource<JsonElement?> pending in _pending.Values)
            {
                pending.TrySetException(new IOException("RPC connection closed.", failure));
            }

            _pending.Clear();
        }
    }

    private void Dispatch(RpcMessage message)
    {
        if (message.IsResponse)
        {
            if (_pending.TryRemove(message.Id!, out TaskCompletionSource<JsonElement?>? tcs))
            {
                if (message.Error is not null)
                {
                    tcs.TrySetException(new RpcException(message.Error));
                }
                else
                {
                    tcs.TrySetResult(message.Result);
                }
            }

            return;
        }

        if (message.IsNotification)
        {
            if (message.Method == CancelMethod)
            {
                CancelParams? cancel = ContractJson.FromElement<CancelParams>(message.Params);
                if (cancel is not null && _inflight.TryGetValue(cancel.Id, out CancellationTokenSource? cts))
                {
                    try
                    {
                        cts.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // It finished just now; there is nothing left to cancel.
                    }
                }

                return;
            }

            NotificationReceived?.Invoke(message.Method!, message.Params);
            return;
        }

        if (message.IsRequest)
        {
            // Known before the next frame is read, which may be its cancel.
            CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            _inflight[message.Id!] = cts;
            _ = Task.Run(() => HandleRequestAsync(message, cts));
        }
    }

    private async Task HandleRequestAsync(RpcMessage request, CancellationTokenSource cts)
    {
        string id = request.Id!;
        using CancellationTokenSource disposing = cts;
        RpcMessage response;
        try
        {
            if (_handler is null)
            {
                throw new RpcException(new RpcError(RpcError.MethodNotFound, $"No handler for '{request.Method}'."));
            }

            JsonElement? result = await _handler(request.Method!, request.Params, new RpcCallContext(cts.Token, this)).ConfigureAwait(false);
            response = RpcMessage.Success(id, result ?? NullElement);
        }
        catch (RpcException ex)
        {
            response = RpcMessage.Failure(id, ex.Error);
        }
        catch (OperationCanceledException)
        {
            response = RpcMessage.Failure(id, new RpcError(RpcError.Cancelled, "Request cancelled."));
        }
#pragma warning disable CA1031 // The caller is waiting for an answer: any failure becomes one.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            response = RpcMessage.Failure(id, new RpcError(RpcError.InternalError, ex.Message, ex.ToString()));
        }
        finally
        {
            _inflight.TryRemove(id, out _);
        }

        try
        {
            await SendAsync(response).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The connection is closing, so the answer has nowhere to go.
        catch (Exception) when (_lifetime.IsCancellationRequested)
#pragma warning restore CA1031
        {
        }
        catch (IOException)
        {
        }
    }

    public static readonly JsonElement NullElement = JsonElement.Parse("null");

    public async ValueTask DisposeAsync()
    {
#pragma warning disable CA1849 // Reads, writes and handlers have to be cancelled before the stream closes, without waiting for a free thread.
        _lifetime.Cancel();
#pragma warning restore CA1849
        try
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // Closing goes on to stop the worker, whatever is wrong with its pipe.
        catch
#pragma warning restore CA1031
        {
        }

        if (_readLoop is not null)
        {
            await _readLoop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}

public sealed record CancelParams(string Id);
