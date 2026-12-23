using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Contoso.Scenarios;

/// <summary>A real Kestrel app on a loopback port, so dumps carry genuine HttpContext objects.</summary>
public static class WebHost
{
    public static Task<(WebApplication App, HttpClient Client)> StartAsync(Action<WebApplication> mapEndpoints) =>
        StartAsync(_ => { }, mapEndpoints);

    /// <summary>Like <see cref="StartAsync(Action{WebApplication})"/>, with a chance to register services first.</summary>
    public static async Task<(WebApplication App, HttpClient Client)> StartAsync(Action<WebApplicationBuilder> configure, Action<WebApplication> mapEndpoints)
    {
        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        configure(builder);
        WebApplication app = builder.Build();
        mapEndpoints(app);
        await app.StartAsync();

        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        HttpClient client = new() { BaseAddress = new Uri(address), Timeout = Timeout.InfiniteTimeSpan };
        return (app, client);
    }

    /// <summary>Starts a request without waiting for it (it may never complete).</summary>
    public static void Fire(HttpClient client, HttpMethod method, string path) =>
        _ = client.SendAsync(new HttpRequestMessage(method, path)).ContinueWith(_ => { }, TaskScheduler.Default);
}

/// <summary>
/// Counts calls that have reached the endpoint that never answers, so the capture waits for all of
/// them. A fixed delay isn't enough on a busy machine.
/// </summary>
public static class Arrivals
{
    private static int s_count;

    public static void Add() => Interlocked.Increment(ref s_count);

    public static async Task ReachAsync(int count)
    {
        Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref s_count) < count)
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(60))
            {
                throw new TimeoutException($"Only {s_count} of {count} calls arrived within a minute.");
            }

            await Task.Delay(50);
        }

        await Task.Delay(1500); // the last ones reach their await
    }
}
