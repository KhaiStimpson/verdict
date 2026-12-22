using DumpDebugger.Analysis.Frames;
using DumpDebugger.Analysis.Threads;
using DumpDebugger.Core.Contracts;

namespace DumpDebugger.Tests;

public class TextHelpersTests
{
    [Theory]
    [InlineData("/api/orders/A-88200/notes", "/api/orders/{id}/notes")]
    [InlineData("/api/inventory/SKU-2001", "/api/inventory/{id}")]
    [InlineData("/api/v2/orders/42?x=1", "/api/v2/orders/{id}")]
    [InlineData("/health", "/health")]
    public void Request_paths_normalize_to_route_shapes(string path, string expected) =>
        Assert.Equal(expected, RequestContextReader.NormalizePath(path));

    [Theory]
    [InlineData("Contoso.Orders.InventoryCache", "InventoryCache")]
    [InlineData("System.Collections.Generic.Dictionary<System.String,Contoso.Orders.StockItem>", "Dictionary<string,StockItem>")]
    [InlineData("Microsoft.AspNetCore.Server.Kestrel.Core.Internal.Http.HttpProtocol+<ProcessRequests>d__236<System.__Canon>", "HttpProtocol")]
    [InlineData("System.Byte[]", "byte[]")]
    public void Type_names_shorten_for_display(string full, string expected) =>
        Assert.Equal(expected, FrameClassifier.ShortTypeName(full));

    [Theory]
    [InlineData("Presentation.Api.OrdersController", "Presentation", FrameKind.App)]
    [InlineData("PresentationLayer.Startup", "PresentationLayer", FrameKind.App)]
    [InlineData("InteropServices.Bridge", "InteropServices", FrameKind.App)]
    [InlineData("MS.Internal.Data.DataBindEngine", "PresentationFramework", FrameKind.Framework)]
    [InlineData("Theme.Chrome", "PresentationFramework.Aero2", FrameKind.Framework)]
    [InlineData("Interop+Kernel32", null, FrameKind.Framework)]
    [InlineData("System.String", "System.Private.CoreLib", FrameKind.Framework)]
    public void An_app_whose_name_starts_like_a_framework_assembly_is_still_the_app(string type, string? module, FrameKind expected) =>
        Assert.Equal(expected, FrameClassifier.KindOf(type, module));

    [Theory]
    [InlineData("System.String", "Join", false)]
    [InlineData("Contoso.Orders.StatusClient", "Poll", false)]
    [InlineData("System.Threading.Thread", "Join", true)]
    [InlineData("System.Threading.Thread", "Sleep", true)]
    [InlineData("System.Net.Sockets.Socket", "Poll", true)]
    [InlineData("System.Threading.Monitor", "Enter", true)]
    [InlineData("System.Threading.WaitHandle", "WaitOneNoCheck", true)]
    public void Only_methods_that_block_are_wait_frames(string type, string method, bool expected) =>
        Assert.Equal(expected, FrameClassifier.IsWaitFrame(type, method));
}
