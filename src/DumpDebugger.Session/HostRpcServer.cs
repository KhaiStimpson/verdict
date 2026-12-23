using System.Collections.Concurrent;
using System.Text.Json;
using DumpDebugger.Core.Contracts;
using DumpDebugger.Core.Dump;
using DumpDebugger.Core.Rpc;

namespace DumpDebugger.Session;

/// <summary>Native capabilities the dispatcher needs from whatever window hosts it.</summary>
public interface IHostPlatform
{
    Task<string?> PickDumpFileAsync();

    Task<string?> PickSaveFileAsync(string suggestedName, string extension);

    Task<string?> PickFolderAsync();

    Task<bool> RequestDacDownloadAsync(Core.Dump.DumpMetadata metadata, CancellationToken ct);

    void SetTitlebarPassthrough(IReadOnlyList<Rect> rects);

    void SetTheme(AppTheme theme);
}

/// <param name="SymbolSettingsFile">Where symbol settings are kept; the per-user file when null (tests point it elsewhere).</param>
/// <param name="SettingsFile">The settings.json to use; the per-user file when null (tests point it elsewhere).</param>
/// <param name="WebViewVersion">The WebView2 runtime version, for About's "Copy version info".</param>
/// <param name="Clock">Dates pins and recents; the system clock when null.</param>
public sealed record HostRpcServerOptions(
    string? StartupDumpPath = null,
    string? SymbolSettingsFile = null,
    string? SettingsFile = null,
    string? WebViewVersion = null,
    TimeProvider? Clock = null);

/// <summary>
/// The host end of the WebView2 bridge. Each message from the web app is routed by
/// <see cref="RpcCatalog"/>: host methods run here, worker methods are forwarded to the open
/// <see cref="WorkerSession"/> with their params untouched, and worker notifications are
/// relayed back. Nothing here touches UI types, so tests can drive it with plain JSON.
/// </summary>
public sealed partial class HostRpcServer : IAsyncDisposable
{
    private readonly IHostPlatform _platform;
    private readonly Func<string, Task> _sendToWeb;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _inflight = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly HostRpcServerOptions _options;
    private readonly TimeProvider _clock;
    private readonly RecentsStore _recents;
    private DumpSession? _dump;

    public HostRpcServer(IHostPlatform platform, Func<string, Task> sendToWeb, HostRpcServerOptions? options = null)
    {
        _platform = platform;
        _sendToWeb = sendToWeb;
        _options = options ?? new HostRpcServerOptions();
        _clock = _options.Clock ?? TimeProvider.System;
        _recents = new RecentsStore(clock: _clock);
        _symbols = new SymbolSettingsStore(_options.SymbolSettingsFile);
        _settings = _options.SettingsFile is { } file ? new SettingsStore(file) : SettingsStore.Default;
    }

    /// <summary>Raised after settings.set saves a change, so the host can re-apply the theme and motion.</summary>
    public event Action<AppSettings>? SettingsChanged;

    public WorkerSession? Session => _dump?.Worker;

    /// <summary>The dump open in the app, if any. The MCP server reads it so an agent can work on what's on screen.</summary>
    public DumpSession? CurrentDump => _dump;

    /// <summary>Set by the host when it can run the MCP server; null in tests and headless use.</summary>
    public IMcpControl? Mcp { get; set; }

    /// <summary>Handles one raw message from the web app. Never throws: failures become RPC errors.</summary>
    public async Task HandleWebMessageAsync(string json, IReadOnlyList<string>? attachedFiles = null)
    {
        RpcMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<RpcMessage>(json, ContractJson.Options);
        }
        catch (JsonException)
        {
            return;
        }

        if (message is null)
        {
            return;
        }

        if (message is { IsNotification: true, Method: RpcConnection.CancelMethod })
        {
            CancelParams? cancel = ContractJson.FromElement<CancelParams>(message.Params);
            if (cancel is not null && _inflight.TryGetValue(cancel.Id, out CancellationTokenSource? cts))
            {
                Cancel(cts);
            }

            return;
        }

        if (!message.IsRequest)
        {
            return;
        }

        string id = message.Id!;
        using CancellationTokenSource requestCts = new();
        _inflight[id] = requestCts;
        RpcMessage response;
        try
        {
            JsonElement? result = await DispatchAsync(message.Method!, message.Params, attachedFiles ?? [], requestCts.Token).ConfigureAwait(false);
            response = RpcMessage.Success(id, result ?? RpcConnection.NullElement);
        }
        catch (RpcException ex)
        {
            response = RpcMessage.Failure(id, ex.Error);
        }
        catch (OperationCanceledException)
        {
            response = RpcMessage.Failure(id, new RpcError(RpcError.Cancelled, "Request cancelled."));
        }
#pragma warning disable CA1031 // The page is waiting for an answer: any failure becomes one.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            response = RpcMessage.Failure(id, new RpcError(RpcError.InternalError, ex.Message, ex.ToString()));
        }
        finally
        {
            _inflight.TryRemove(id, out _);
        }

        await SendAsync(response).ConfigureAwait(false);
    }

    public Task NotifyWebAsync<T>(string method, T payload) =>
        SendAsync(RpcMessage.Notification(method, ContractJson.ToElement(payload)));

    private Task DebugAsync(string stage, string detail, bool error = false) =>
        NotifyWebAsync("debug.event", new DebugNotification("host", stage, detail, error));

    private Task SendAsync(RpcMessage message) =>
        _sendToWeb(JsonSerializer.Serialize(message, ContractJson.Options));

    private async Task<JsonElement?> DispatchAsync(string method, JsonElement? @params, IReadOnlyList<string> attachedFiles, CancellationToken ct)
    {
        RpcMethodInfo info = RpcCatalog.Find(method)
            ?? throw new RpcException(new RpcError(RpcError.MethodNotFound, $"Unknown method '{method}'."));

        if (info.Target == RpcTarget.Worker)
        {
            DumpSession dump = _dump ?? throw new RpcException(new RpcError(RpcError.NoDumpOpen, "No dump is open."));
            if (dump.Worker.HasExited)
            {
                throw WorkerGone();
            }

            try
            {
                return await dump.Connection.CallRawAsync(method, @params, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // The pipe closed under the call: the worker died (or the dump was closed) mid-request.
                throw WorkerGone();
            }
        }

        return await DispatchHostAsync(method, @params, attachedFiles, ct).ConfigureAwait(false);
    }

    private async Task<JsonElement?> DispatchHostAsync(string method, JsonElement? @params, IReadOnlyList<string> attachedFiles, CancellationToken ct)
    {
        switch (method)
        {
            case "app.info":
                string sessionAssembly = typeof(HostRpcServer).Assembly.Location;
                await DebugAsync("build", $"Session DLL: {sessionAssembly}; modified {File.GetLastWriteTimeUtc(sessionAssembly):O}").ConfigureAwait(false);
                return ContractJson.ToElement(new AppInfo(
                    typeof(HostRpcServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
                    System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                    AppPaths.DataRoot,
                    _options.StartupDumpPath,
                    BuildCommit(),
                    $"Windows {Environment.OSVersion.Version}",
                    System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    _options.WebViewVersion));

            case "settings.get":
                return ContractJson.ToElement(_settings.Load());

            case "settings.set":
                {
                    AppSettings saved = await _settings.UpdateAsync(Params<SettingsPatch>(@params)).ConfigureAwait(false);
                    SettingsChanged?.Invoke(saved);
                    return ContractJson.ToElement(saved);
                }

            case "shell.openExternal":
                {
                    // Only web pages: the page can't be used to start programs or open files.
                    string url = Params<UrlParams>(@params).Url;
                    if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? target) || target.Scheme != Uri.UriSchemeHttps)
                    {
                        throw new RpcException(new RpcError(RpcError.InvalidParams, "Only https links can be opened."));
                    }

                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target.AbsoluteUri) { UseShellExecute = true })?.Dispose();
                    return ContractJson.ToElement(new Ack());
                }

            case "window.setTitlebar":
                _platform.SetTitlebarPassthrough(Params<TitlebarRegions>(@params).Passthrough);
                return ContractJson.ToElement(new Ack());

            case "window.setTheme":
                _platform.SetTheme(Params<ThemeParams>(@params).Theme);
                return ContractJson.ToElement(new Ack());

            case "dump.pick":
                return ContractJson.ToElement(new PickedFile(await _platform.PickDumpFileAsync().ConfigureAwait(false)));

            case "dump.open":
                {
                    OpenDumpParams p = Params<OpenDumpParams>(@params);
                    string path = string.IsNullOrEmpty(p.Path) && attachedFiles.Count > 0 ? attachedFiles[0] : p.Path;
                    return ContractJson.ToElement(await OpenDumpAsync(path, ct).ConfigureAwait(false));
                }

            case "dump.close":
                await CloseDumpAsync().ConfigureAwait(false);
                return ContractJson.ToElement(new Ack());

            case "analysis.get":
                return ContractJson.ToElement(new AnalysisState(_dump?.Latest, _dump?.AnalysisRunning ?? false));

            case "recents.list":
                return ContractJson.ToElement(await _recents.ListAsync().ConfigureAwait(false));

            case "recents.remove":
                await _recents.RemoveAsync(Params<PathParams>(@params).Path).ConfigureAwait(false);
                return ContractJson.ToElement(new Ack());

            case "samples.list":
                return ContractJson.ToElement(SampleGenerator.Scenarios);

            case "samples.generate":
                return ContractJson.ToElement(await GenerateSampleAsync(Params<GenerateSampleParams>(@params).Scenario, ct).ConfigureAwait(false));

            case "pins.list":
                return ContractJson.ToElement(ListPins());

            case "pins.upsert":
                return ContractJson.ToElement(UpsertPin(Params<PinUpsert>(@params)));

            case "pins.remove":
                return ContractJson.ToElement(RemovePin(Params<UriParams>(@params).Uri));

            case "report.save":
                {
                    SaveReportParams p = Params<SaveReportParams>(@params);
                    string extension = p.Format == ReportFormat.Html ? ".html" : ".md";
                    string? path = await _platform.PickSaveFileAsync(Path.ChangeExtension(p.FileName, extension), extension).ConfigureAwait(false);
                    if (path is not null)
                    {
                        await File.WriteAllTextAsync(path, p.Content, ct).ConfigureAwait(false);
                    }

                    return ContractJson.ToElement(new SavedReport(path));
                }

            case "compare.candidates":
                return ContractJson.ToElement(await CompareCandidatesAsync().ConfigureAwait(false));

            case "compare.run":
                return ContractJson.ToElement(await CompareAsync(Params<CompareParams>(@params), ct).ConfigureAwait(false));

            case "analysis.cancel":
                _dump?.CancelAnalysis();
                return ContractJson.ToElement(new Ack());

            case "analysis.restart":
                {
                    DumpSession dump = _dump ?? throw new RpcException(new RpcError(RpcError.NoDumpOpen, "No dump is open."));
                    if (dump.Worker.HasExited)
                    {
                        throw WorkerGone();
                    }

                    AnalysisRestartParams p = ContractJson.FromElement<AnalysisRestartParams>(@params) ?? new AnalysisRestartParams();
                    if (dump.AnalysisTask is { IsCompleted: false } running)
                    {
                        // A cancelled run takes a moment to unwind in the worker; wait so one click is enough.
                        dump.CancelAnalysis();
                        await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(10), ct)).ConfigureAwait(false);
                    }

                    if (!dump.RestartAnalysis(p.Force))
                    {
                        throw new RpcException(new RpcError(RpcError.InvalidParams, dump.AnalysisError ?? "Analysis is already complete or still running."));
                    }

                    return ContractJson.ToElement(new Ack());
                }

            case "symbols.get":
                return ContractJson.ToElement(_symbols.Load());

            case "symbols.set":
                {
                    SymbolSettings saved = await _symbols.SaveAsync(Params<SymbolSettings>(@params)).ConfigureAwait(false);
                    if (_dump is { } dump)
                    {
                        try
                        {
                            await dump.ApplySymbolsAsync(saved, ct).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                        {
                            // The worker is gone; the folders are saved and apply to the next open.
                        }
                    }

                    return ContractJson.ToElement(saved);
                }

            case "symbols.pickFolder":
                return ContractJson.ToElement(new PickedFolder(await _platform.PickFolderAsync().ConfigureAwait(false)));

            case "mcp.get":
                return ContractJson.ToElement(Mcp?.Status ?? McpUnavailable);

            case "mcp.set":
                return ContractJson.ToElement(Mcp is { } mcp ? await mcp.ConfigureAsync(Params<McpSettingsParams>(@params), ct).ConfigureAwait(false) : McpUnavailable);

            case "mcp.regenerateToken":
                return ContractJson.ToElement(Mcp is { } control ? await control.RegenerateTokenAsync(ct).ConfigureAwait(false) : McpUnavailable);

            default:
                throw new RpcException(new RpcError(RpcError.MethodNotFound, $"Host method '{method}' is not implemented."));
        }
    }

    private readonly SymbolSettingsStore _symbols;
    private readonly SettingsStore _settings;

    /// <summary>The short commit stamped into the informational version ("2.0.0+&lt;sha&gt;"), if any.</summary>
    private static string? BuildCommit()
    {
        string? info = typeof(HostRpcServer).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .FirstOrDefault()?.InformationalVersion;
        int plus = info?.IndexOf('+') ?? -1;
        return plus < 0 ? null : info![(plus + 1)..][..Math.Min(7, info.Length - plus - 1)];
    }

    private static RpcException WorkerGone() => new(new RpcError(RpcError.WorkerUnavailable,
        "The analysis worker for this dump has stopped. Reopen the dump to continue."));

    private static readonly McpStatus McpUnavailable =
        new(false, false, false, 0, "", "", false, "The MCP server isn't available in this build.");

    /// <summary>
    /// Opens the dump in a new <see cref="DumpSession"/> (closing the previous one). Returns as
    /// soon as the dump is open, so the UI can show the Analyzing screen while stages complete.
    /// </summary>
    public async Task<DumpOpened> OpenDumpAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            throw new RpcException(new RpcError(RpcError.InvalidParams, $"File not found: {path}"));
        }

        await _sessionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await CloseDumpCoreAsync().ConfigureAwait(false);

            DumpSession dump = await DumpSession.OpenAsync(path, new DumpSessionHooks(
                Notify: (method, payload) => SendAsync(RpcMessage.Notification(method, payload)),
                RequestDacDownload: _platform.RequestDacDownloadAsync,
                AnalysisCompleted: (workspace, diagnosis) => _recents.UpdateVerdictAsync(workspace.DumpPath, diagnosis),
                Symbols: _symbols.Load), ct).ConfigureAwait(false);
            _dump = dump;
            try
            {
                await _recents.TouchAsync(dump.Metadata, dump.Latest).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The dump is open; only its row on Home is missing.
                await NotifyWebAsync("debug.event", new DebugNotification("host", "workspace", $"Couldn't update recents: {ex.Message}", true)).ConfigureAwait(false);
            }

            return new DumpOpened(dump.Metadata, dump.Workspace.Directory, dump.CachedAnalysis, dump.AnalysisError, WorkspaceNotice(dump.Workspace));
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public Task? AnalysisTask => _dump?.AnalysisTask;

    public Diagnosis? LatestDiagnosis => _dump?.Latest;

    public async Task CloseDumpAsync()
    {
        await _sessionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await CloseDumpCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private async Task CloseDumpCoreAsync()
    {
        if (_dump is { } old)
        {
            _dump = null;
            await old.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static T Params<T>(JsonElement? element) =>
        ContractJson.FromElement<T>(element)
        ?? throw new RpcException(new RpcError(RpcError.InvalidParams, $"Expected {typeof(T).Name} params."));

    /// <summary>Not CancelAsync: the callbacks are short, and have to run before the page's next message and before the dump closes.</summary>
    private static void Cancel(CancellationTokenSource request)
    {
        try
        {
            request.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It finished just now; there is nothing left to cancel.
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            foreach (CancellationTokenSource cts in _inflight.Values)
            {
                Cancel(cts);
            }
        }
        finally
        {
            await CloseDumpAsync().ConfigureAwait(false);
        }
    }
}
