# watchtower15-dotnet

The WatchTower15 SDK for .NET: the public REST API, custom-metric and log ingest, an aggregator, an `ILoggerProvider`, ASP.NET Core and
Worker Service wiring, a Serilog sink and test fakes. One thread-safe client, for .NET 10 and later and every .NET Standard 2.0 runtime.

```sh
dotnet add package WatchTower15 --version 1.0.0
```

| You use | Install |
|---|---|
| Any .NET application | `WatchTower15` |
| ASP.NET Core or a Worker Service (the Generic Host) | `WatchTower15.Extensions.Hosting`, which brings the core |
| Serilog | `WatchTower15.Serilog`, which brings the core |

All three packages are released together, at one version.

## Quick start

```csharp
using WatchTower15;

var client = WatchTower15Client.FromEnvironment(o => o.AppInfo = "acme-billing/2.1"); // or new WatchTower15Client("wt15ak_...")

var me = await client.MeAsync();
Console.WriteLine(me.Value.Organisation.Name);

await foreach (var server in client.Servers.ListAsync(new ServersListOptions { PerPage = 100 }))
{
    Console.WriteLine($"{server.Name} {server.HealthStatus}");
}
```

Metrics and logs in ASP.NET Core:

```csharp
builder.Services.AddWatchTower15(builder.Configuration.GetSection("WatchTower15"));
builder.Logging.AddWatchTower15(o => o.Stream = "checkout");

app.MapPost("/ship", (WatchTower15Aggregator metrics) => metrics.Increment("orders.shipped"));
```

## The three credentials

| Credential | Option | Variable | Used for |
|---|---|---|---|
| API key (`wt15ak_…`) | `ApiKey` | `WT15_API_KEY` | the REST API |
| Metric source token (`wt15ms_…`) | `MetricsToken` | `WT15_METRICS_TOKEN` | custom-metric ingest |
| Log source token (`wt15ls_…`) | `LogsToken` | `WT15_LOGS_TOKEN` | log ingest |

`WatchTower15Client.FromEnvironment()` reads them, and `WT15_API_URL` and `WT15_INGEST_URL` for the two hosts. Each credential is checked locally for
its shape, and one given as the wrong kind is refused before any request. A host with the WatchTower15 agent installed is better served by the
agent's file tail than by the log provider.

## Guides

<https://developer.watchtower15.com/sdks/dotnet/>: [configuration](https://developer.watchtower15.com/sdks/dotnet/configuration/),
[the REST API](https://developer.watchtower15.com/sdks/dotnet/api/), [custom metrics](https://developer.watchtower15.com/sdks/dotnet/metrics/),
[logs](https://developer.watchtower15.com/sdks/dotnet/logs/), [ASP.NET Core and Worker Services](https://developer.watchtower15.com/sdks/dotnet/hosting/),
[Serilog](https://developer.watchtower15.com/sdks/dotnet/serilog/) and [testing your integration](https://developer.watchtower15.com/sdks/dotnet/testing/).

**Read-only split: pull requests are not accepted.** This repository is split from a private monorepo on each
published release; a change made here would be overwritten. Report a problem by email to contact@watchtower15.com.

## Support policy

- **.NET.** Every .NET release Microsoft supports (.NET 10 and .NET 11 today), through the `net10.0` asset. A new release joins the tested cells
  by its general availability (.NET 12: November 2027); a target for a new LTS release is added in a minor release; a target out of support is
  removed in the first minor release after its end, announced one release ahead.
- **.NET Standard.** Other .NET Standard 2.0 runtimes through the `netstandard2.0` asset, .NET Framework 4.7.2 and later among them. That asset
  is tested on the .NET 10 runtime only, until a Windows cell runs it on .NET Framework. Removing `netstandard2.0` is a major release.
- **Languages.** C# 7.3 and later and Visual Basic construct every options class and call every operation: no member is `required` or
  `init`-only. `await foreach` over a pageable needs C# 8.
- **Versions.** Semantic Versioning, independent of the API's `v1`. A new API operation is a minor release; a change to the SDK's own signatures
  or types is a major one. All three packages release together, at one version.
- **Tested.** Each release passes these cells, each one restoring with the NuGet audit, checking the format, and building with warnings as
  errors first:

  | Runtime | Cell | Steps |
  |---|---|---|
  | .NET 10 | core | the `net10.0` asset's tests, the three packages packed and checked (Package Validation), the conformance suite |
  | .NET 10 | `netstandard2.0` | the same tests against the `netstandard2.0` asset |
  | .NET 10 | `WatchTower15.Extensions.Hosting` | its tests |
  | .NET 10 | `WatchTower15.Serilog` | its tests |
  | .NET 10 | trim | a trimmed application, published with the trim and AOT analyzers as errors, then run |
  | .NET 11 | core | the `net10.0` asset's tests, the conformance suite |
  | .NET 11 | `WatchTower15.Extensions.Hosting` | its tests |
  | .NET 11 | `WatchTower15.Serilog` | its tests |

- **Security fixes** ship in the newest minor as a patch release at once. Report a vulnerability to the address in `SECURITY.md`, never in a
  public issue.

## What becomes public

This folder's whole history: its commit subjects and their authors, in the public repository `watchtower15/watchtower15-dotnet`.
