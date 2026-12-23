using DumpDebugger.Core.Contracts;
using DumpDebugger.Mcp;
using DumpDebugger.Session;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.UI;

namespace DumpDebugger.Host;

/// <summary>
/// The only window. Its client area is one WebView2; the web app draws everything, including
/// the titlebar (the system caption buttons sit on top of it, top-right). This class boots
/// WebView2, maps the bundled web assets to a virtual host, and pumps bridge messages between
/// the page and <see cref="HostRpcServer"/>.
/// </summary>
public sealed partial class MainWindow : Window, IHostPlatform
{
    private const string VirtualHost = "app.dumpdebugger.local";

    private readonly HostOptions _options;
    private readonly HostRpcServer _server;
    private readonly McpHost _mcp;
    private const string ProductName = "Sagaro Verdict";

    /// <summary>Standard minimum window size, in effective (DPI-independent) pixels.</summary>
    private const int MinWidth = 960;
    private const int MinHeight = 600;

    // Raised when Windows colours change, including turning a contrast theme on or off.
    private readonly Windows.UI.ViewManagement.UISettings _uiSettings = new();
    private ElementTheme _theme = ElementTheme.Dark;
    private AppTheme _appTheme = AppTheme.Dark;
    private AppSettings _settings;
    private string? _themeScriptId;

    public MainWindow(HostOptions options)
    {
        _options = options;
        InitializeComponent();
        Title = ProductName;

        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

        // Theme before first paint (Sagaro app standard §6): settings.json decides, and System
        // follows Windows, so the window never opens in the wrong theme.
        _settings = SettingsStore.Default.Load();
        ApplyTheme(ResolveTheme(_settings.Theme));
        string icon = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        AppWindow.Resize(new SizeInt32(1480, 920));
        Root.Loaded += (_, _) =>
        {
            ApplyMinimumSize();
            Root.XamlRoot.Changed += (_, _) => ApplyMinimumSize();
        };
        _uiSettings.ColorValuesChanged += (_, _) => DispatcherQueue.TryEnqueue(() =>
            ApplyTheme(_settings.Theme == ThemePreference.System ? ResolveTheme(ThemePreference.System) : _appTheme));

        _server = new HostRpcServer(this, SendToWebAsync, new HostRpcServerOptions(options.StartupDumpPath, WebViewVersion: WebViewVersion()));
        _server.SettingsChanged += settings => DispatcherQueue.TryEnqueue(() => _ = ApplySettingsAsync(settings));

        // The MCP server shares the dump on screen with AI agents. It stays off until the user
        // turns it on in the status bar; if they left it on, it comes back with the app.
        _mcp = new McpHost(() => _server.CurrentDump, log: message =>
            _ = _server.NotifyWebAsync("debug.event", new DebugNotification("host", "mcp", message, true)));
        _server.Mcp = _mcp;
        _ = _mcp.StartIfEnabledAsync();

        Closed += async (_, _) =>
        {
            await _mcp.DisposeAsync();
            await _server.DisposeAsync();
        };
        _ = InitializeWebViewAsync();
    }

    private async Task InitializeWebViewAsync()
    {
        CoreWebView2EnvironmentOptions envOptions = new();
        if (_options.CdpPort is { } port)
        {
            envOptions.AdditionalBrowserArguments = $"--remote-debugging-port={port}";
        }

        CoreWebView2Environment environment = await CoreWebView2Environment.CreateWithOptionsAsync(
            browserExecutableFolder: null,
            userDataFolder: AppPaths.Ensure("WebView2"),
            options: envOptions);
        await Web.EnsureCoreWebView2Async(environment);

        CoreWebView2 core = Web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.IsZoomControlEnabled = false;
        core.Settings.IsGeneralAutofillEnabled = false;
        core.WebMessageReceived += OnWebMessageReceived;
        // A file dropped outside a drop zone would otherwise replace the app, with the bridge in its reach.
        core.NavigationStarting += (_, args) => args.Cancel = !IsAppPage(args.Uri);
        await SetThemeScriptAsync(_appTheme);
        await ApplyReducedMotionAsync(_settings.ReducedMotion);
        // Emulated media is per page; re-apply it after every navigation (reloads included).
        core.NavigationCompleted += (_, _) => _ = ApplyReducedMotionAsync(_settings.ReducedMotion);
        // The page keeps document.title as "<dump> — Sagaro Verdict"; the taskbar and Alt+Tab show it.
        core.DocumentTitleChanged += (_, _) =>
            Title = string.IsNullOrWhiteSpace(core.DocumentTitle) ? ProductName : core.DocumentTitle;

        if (_options.DevServerUrl is { } devUrl)
        {
            core.Navigate(devUrl);
        }
        else
        {
            string webRoot = Path.Combine(AppContext.BaseDirectory, "web");
            core.SetVirtualHostNameToFolderMapping(VirtualHost, webRoot, CoreWebView2HostResourceAccessKind.DenyCors);
            core.Navigate($"https://{VirtualHost}/index.html");
        }
    }

    /// <summary>The bridge opens files and hands out the MCP token, so only the app's own page may use it.</summary>
    private bool IsAppPage(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out Uri? page)
        && Uri.TryCreate(_options.DevServerUrl ?? $"https://{VirtualHost}", UriKind.Absolute, out Uri? app)
        && Uri.Compare(page, app, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        if (!IsAppPage(args.Source))
        {
            return;
        }

        string json;
        try
        {
            json = args.TryGetWebMessageAsString();
        }
        catch (ArgumentException)
        {
            json = args.WebMessageAsJson;
        }

        List<string> files = new();
        if (args.AdditionalObjects is { } objects)
        {
            foreach (object item in objects)
            {
                if (item is CoreWebView2File file)
                {
                    files.Add(file.Path);
                }
            }
        }

        _ = _server.HandleWebMessageAsync(json, files);
    }

    private Task SendToWebAsync(string json)
    {
        TaskCompletionSource tcs = new();
        bool queued = DispatcherQueue.TryEnqueue(() =>
        {
            try
            {
                Web.CoreWebView2?.PostWebMessageAsString(json);
            }
#pragma warning disable CA1031 // The page may be gone in ways WebView2 doesn't list, and an escape here would end the app.
            catch (Exception)
#pragma warning restore CA1031
            {
                // The page may be mid-navigation; dropping a message then is harmless.
            }

            tcs.TrySetResult();
        });
        if (!queued)
        {
            tcs.TrySetResult();
        }

        return tcs.Task;
    }

    public Task<string?> PickDumpFileAsync() => OnUiThreadAsync(async () =>
    {
        FileOpenPicker picker = new()
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
        };
        picker.FileTypeFilter.Add(".dmp");
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile file = await picker.PickSingleFileAsync();
        return file?.Path;
    });

    public Task<string?> PickFolderAsync() => OnUiThreadAsync(async () =>
    {
        FolderPicker picker = new()
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder,
            ViewMode = Windows.Storage.Pickers.PickerViewMode.List,
        };
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFolder folder = await picker.PickSingleFolderAsync();
        return folder?.Path;
    });

    public Task<string?> PickSaveFileAsync(string suggestedName, string extension) => OnUiThreadAsync(async () =>
    {
        FileSavePicker picker = new()
        {
            SuggestedFileName = Path.GetFileNameWithoutExtension(suggestedName),
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
        };
        picker.FileTypeChoices.Add(extension.TrimStart('.').ToUpperInvariant(), [extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        StorageFile file = await picker.PickSaveFileAsync();
        return file?.Path;
    });

    public Task<bool> RequestDacDownloadAsync(Core.Dump.DumpMetadata metadata, CancellationToken ct) => OnUiThreadAsync(async () =>
    {
        ct.ThrowIfCancellationRequested();
        IEnumerable<string> missing = metadata.Runtimes.Where(r => !r.IsManagedAnalysisAvailable)
            .Select(r => $"{r.Family} {r.ProductVersion} (build {r.Version})");
        ContentDialog dialog = new()
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = _theme,
            Title = "Download matching debugging DLLs?",
            Content = "These runtimes need a matching DAC to read .NET memory:\n\n" + string.Join("\n", missing)
                + "\n\nDownload them from the Microsoft symbol server (msdl.microsoft.com)? Runtime identifiers are sent; the dump stays on this computer. Downloaded DACs are cached for offline use.",
            PrimaryButtonText = "Download",
            CloseButtonText = "Stay offline",
            DefaultButton = Microsoft.UI.Xaml.Controls.ContentDialogButton.Close,
        };
        using CancellationTokenRegistration registration = ct.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
        ContentDialogResult result = await dialog.ShowAsync();
        ct.ThrowIfCancellationRequested();
        return result == Microsoft.UI.Xaml.Controls.ContentDialogResult.Primary;
    });

    public void SetTitlebarPassthrough(IReadOnlyList<Rect> rects)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            double scale = Content?.XamlRoot?.RasterizationScale ?? 1.0;
            InputNonClientPointerSource source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            source.SetRegionRects(NonClientRegionKind.Passthrough, rects.Select(r => new RectInt32(
                (int)Math.Round(r.X * scale),
                (int)Math.Round(r.Y * scale),
                (int)Math.Round(r.Width * scale),
                (int)Math.Round(r.Height * scale))).ToArray());
        });
    }

    public void SetTheme(AppTheme theme) => DispatcherQueue.TryEnqueue(() => ApplyTheme(theme));

    /// <summary>
    /// Matches the caption buttons, window background and native dialogs to the page's theme,
    /// using the Gauge colours generated from tokens.json (PLATFORMS.md "Native window chrome").
    /// In a high-contrast theme the system draws the caption buttons and the background.
    /// </summary>
    private void ApplyTheme(AppTheme theme)
    {
        _appTheme = theme;
        bool light = theme == AppTheme.Light;
        _theme = light ? ElementTheme.Light : ElementTheme.Dark;
        Root.RequestedTheme = _theme;
        AppWindowTitleBar bar = AppWindow.TitleBar;

        if (NativeMethods.IsHighContrastOn())
        {
            Color window = _uiSettings.UIElementColor(Windows.UI.ViewManagement.UIElementType.Window);
            Root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(window);
            Web.DefaultBackgroundColor = window;
            bar.ButtonForegroundColor = null;
            bar.ButtonInactiveForegroundColor = null;
            bar.ButtonHoverBackgroundColor = null;
            bar.ButtonHoverForegroundColor = null;
            bar.ButtonPressedBackgroundColor = null;
            bar.ButtonPressedForegroundColor = null;
            return;
        }

        Color bg0 = light ? GaugeColors.Light.Bg0 : GaugeColors.Dark.Bg0;
        Root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(bg0);
        Web.DefaultBackgroundColor = bg0;

        // Glyphs fg-2 (fg-3 when inactive), hover bg-3, pressed bg-4. The close button's hover
        // stays the system red, which Windows draws itself.
        bar.ButtonForegroundColor = light ? GaugeColors.Light.Fg2 : GaugeColors.Dark.Fg2;
        bar.ButtonInactiveForegroundColor = light ? GaugeColors.Light.Fg3 : GaugeColors.Dark.Fg3;
        bar.ButtonHoverBackgroundColor = light ? GaugeColors.Light.Bg3 : GaugeColors.Dark.Bg3;
        bar.ButtonHoverForegroundColor = light ? GaugeColors.Light.Fg0 : GaugeColors.Dark.Fg0;
        bar.ButtonPressedBackgroundColor = light ? GaugeColors.Light.Bg4 : GaugeColors.Dark.Bg4;
        bar.ButtonPressedForegroundColor = light ? GaugeColors.Light.Fg0 : GaugeColors.Dark.Fg0;
    }

    /// <summary>
    /// 960x600 effective pixels. The presenter takes physical pixels, so this is re-applied when
    /// the window moves to a monitor with another scale.
    /// </summary>
    private void ApplyMinimumSize()
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
            presenter.PreferredMinimumWidth = (int)Math.Ceiling(MinWidth * scale);
            presenter.PreferredMinimumHeight = (int)Math.Ceiling(MinHeight * scale);
        }
    }

    /// <summary>A saved settings change: re-apply the theme (chrome and injected script) and motion.</summary>
    private async Task ApplySettingsAsync(AppSettings settings)
    {
        bool themeChanged = settings.Theme != _settings.Theme;
        bool motionChanged = settings.ReducedMotion != _settings.ReducedMotion;
        _settings = settings;
        if (themeChanged)
        {
            AppTheme theme = ResolveTheme(settings.Theme);
            ApplyTheme(theme);
            await SetThemeScriptAsync(theme);
        }

        if (motionChanged)
        {
            await ApplyReducedMotionAsync(settings.ReducedMotion);
        }
    }

    /// <summary>System follows the Windows app mode: a light background colour means light.</summary>
    private AppTheme ResolveTheme(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => AppTheme.Light,
        ThemePreference.Dark => AppTheme.Dark,
        _ => _uiSettings.GetColorValue(Windows.UI.ViewManagement.UIColorType.Background) is { R: > 128 } ? AppTheme.Light : AppTheme.Dark,
    };

    /// <summary>
    /// Sets data-theme on the page's root before any page script runs, so the first paint is in
    /// the right theme. Re-registered when the theme changes so a reload stays right too.
    /// </summary>
    private async Task SetThemeScriptAsync(AppTheme theme)
    {
        if (Web.CoreWebView2 is not { } core)
        {
            return;
        }

        if (_themeScriptId is { } old)
        {
            core.RemoveScriptToExecuteOnDocumentCreated(old);
        }

        // The script runs before the document is parsed, when <html> may not exist yet: set the
        // attribute as soon as the root element appears.
        string name = theme == AppTheme.Light ? "light" : "dark";
        _themeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(
            "(function (t) {" +
            "  var set = function () { var r = document.documentElement; if (r) { r.dataset.theme = t; return true; } return false; };" +
            "  if (!set()) new MutationObserver(function (_, o) { if (set()) o.disconnect(); }).observe(document, { childList: true });" +
            $"}})('{name}');");
    }

    /// <summary>
    /// The ReducedMotion setting, applied as emulated prefers-reduced-motion so the Gauge motion
    /// tokens (theme.css, components.css) and app CSS all follow it. System clears the override.
    /// </summary>
    private async Task ApplyReducedMotionAsync(ReducedMotionPreference preference)
    {
        if (Web.CoreWebView2 is not { } core)
        {
            return;
        }

        string features = preference switch
        {
            ReducedMotionPreference.On => "[{\"name\":\"prefers-reduced-motion\",\"value\":\"reduce\"}]",
            ReducedMotionPreference.Off => "[{\"name\":\"prefers-reduced-motion\",\"value\":\"no-preference\"}]",
            _ => "[]",
        };
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Emulation.setEmulatedMedia", $"{{\"features\":{features}}}");
        }
#pragma warning disable CA1031 // WebView2 doesn't list what this throws. The callers don't wait for it, or go on to load the page.
        catch (Exception)
#pragma warning restore CA1031
        {
            // The DevTools protocol is unavailable (for example mid-navigation); the next
            // navigation re-applies it.
        }
    }

    private static string? WebViewVersion()
    {
        try
        {
            return CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
#pragma warning disable CA1031 // Only the version shown in About. The window has to open without it.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private Task<T> OnUiThreadAsync<T>(Func<Task<T>> work)
    {
        TaskCompletionSource<T> tcs = new();
        DispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                tcs.TrySetResult(await work());
            }
#pragma warning disable CA1031 // Handed to the caller. An escape from this async void callback would end the app.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }
}
