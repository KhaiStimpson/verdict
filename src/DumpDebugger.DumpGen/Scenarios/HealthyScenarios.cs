using System.Collections.Concurrent;
using Contoso.Pricing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Contoso.Scenarios;

/// <summary>
/// Healthy processes that look suspicious to a naive count: the false-positive corpus. Nothing
/// in them is a bug, so the analyzers should raise nothing above Info and the verdict should
/// say the process was idle. Garbage is promoted to gen 2 before it is dropped, so the
/// ephemeral collections that happen while the scenario parks don't sweep it away.
/// </summary>
public static class HealthyScenarios
{
    private const int NamedClients = 40;

    private static readonly List<object> Burst = [];

    public static async Task IdleFactoryAsync()
    {
        Uri? baseAddress = null;
        (WebApplication app, HttpClient client) = await WebHost.StartAsync(
            builder =>
            {
                for (int i = 0; i < NamedClients; i++)
                {
                    builder.Services.AddHttpClient($"partner-{i}", c => c.BaseAddress = baseAddress)
                        .SetHandlerLifetime(TimeSpan.FromSeconds(1));
                }

                builder.Services.AddHttpClient<QuoteApi>(c => c.BaseAddress = baseAddress);
                builder.Services.AddSingleton<QuoteDirectory>();
            },
            app =>
            {
                app.MapGet("/rates/{ccy}", (string ccy) => ccy);
                app.MapGet("/api/quote/{n:int}", async (int n, IHttpClientFactory factory) =>
                    await factory.CreateClient($"partner-{n % NamedClients}").GetStringAsync($"/rates/EUR{n}"));
            });
        baseAddress = client.BaseAddress;

        // A burst of traffic through the factory while handlers rotate every second: every call
        // creates a client, and each rotation a new handler and connection pool.
        for (int round = 0; round < 6; round++)
        {
            IEnumerable<Task<string>> calls = Enumerable.Range(0, NamedClients).Select(n => client.GetStringAsync($"/api/quote/{(round * NamedClients) + n}"));
            await Task.WhenAll(calls);
            IHttpClientFactory factory = app.Services.GetRequiredService<IHttpClientFactory>();
            for (int n = 0; n < NamedClients; n++)
            {
                Burst.Add(factory.CreateClient($"partner-{n}"));
            }

            await Task.Delay(1100);
        }

        // A singleton that keeps a few factory clients past their rotation: a smell, not a fault.
        app.Services.GetRequiredService<QuoteDirectory>().Warm(app.Services.GetRequiredService<IHttpClientFactory>());

        Telemetry.Start();

        // Promote the burst's clients to gen 2, then drop them: garbage the GC hasn't collected.
        GC.Collect();
        GC.Collect();
        Burst.Clear();
        await Task.Delay(2500);
        await ScenarioCatalog.ReadyAndParkAsync();
    }

    public static Task AfterBurstAsync()
    {
        PriceFeed? ticker = new();
        for (int i = 0; i < 40_000; i++)
        {
            try
            {
                throw new InvalidOperationException($"Quote {i % 50} is stale.");
            }
            catch (InvalidOperationException ex)
            {
                Burst.Add(ex);
            }
        }

        for (int i = 0; i < 300_000; i++)
        {
            Burst.Add(new string('x', 40) + "-" + (i % 3 == 0 ? "Pending" : "Shipped"));
        }

        for (int i = 0; i < 5_000; i++)
        {
            PriceListener listener = new();
            ticker.Changed += listener.OnChanged;
            Burst.Add(listener);
        }

        Burst.Add(ticker);

        GC.Collect();
        GC.Collect();
        Burst.Clear();
        ticker = null;
        return ScenarioCatalog.ReadyAndParkAsync();
    }

    /// <summary>Stands in for Application Insights and similar SDKs: a sender thread parked on its queue, and a flush timer.</summary>
    private static class Telemetry
    {
        private static readonly BlockingCollection<string> Queue = [];
        private static Timer? _flush;

        public static void Start()
        {
            new Thread(() =>
            {
                foreach (string item in Queue.GetConsumingEnumerable())
                {
                    _ = item.Length;
                }
            })
            { IsBackground = true, Name = "Telemetry sender" }.Start();
            _flush = new Timer(_ => Queue.Add("flush"), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
        }
    }
}
