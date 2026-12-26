using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NLog;
using NLog.Targets.Wrappers;
using NLog.Web;
using Xunit;

namespace NewWords.Api.Tests.Logging;

/// <summary>
/// Runs the shipped NLog.config against a Seq server that accepts connections and never answers.
/// LogManager is global to the process, so every test that uses it belongs in this collection.
/// </summary>
[Collection("NLog")]
public sealed class NLogConfigTests : IAsyncLifetime
{
    private static readonly TimeSpan HangLimit = TimeSpan.FromSeconds(10);

    // NLog keeps the SeqServerUrl of the first host in the process, so all tests share one port.
    private static int _seqPort;

    private readonly TcpListener _hungSeq = new(IPAddress.Loopback, _seqPort);
    private readonly HttpClient _client = new() { Timeout = HangLimit };
    private WebApplication? _app;

    public Task InitializeAsync()
    {
        _hungSeq.Start();
        _seqPort = ((IPEndPoint)_hungSeq.LocalEndpoint).Port;
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        // Closing the listener resets the pending connections, which releases the blocked Seq writer.
        _hungSeq.Stop();
        _client.Dispose();
        if (_app != null) await _app.DisposeAsync();
        // Leaves NLog without a configuration, so the next UseNLog() loads the file again.
        LogManager.Shutdown();
    }

    [Fact]
    public async Task Requests_DoNotWaitForAHungSeq()
    {
        await StartAppAsync();

        for (var i = 0; i < 20; i++)
        {
            var elapsed = Stopwatch.StartNew();
            await _client.GetStringAsync("/log?lines=3");
            elapsed.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(1), "request {0} must not wait for Seq", i);
        }

        _hungSeq.Pending().Should().BeTrue("the Seq target must have connected, or the test proves nothing");
    }

    [Fact]
    public async Task FullQueue_DropsLinesInsteadOfBlocking()
    {
        await StartAppAsync();
        var seq = LogManager.Configuration.FindTargetByName<AsyncTargetWrapper>("seq");
        var dropped = 0;
        seq.LogEventDropped += (_, _) => Interlocked.Increment(ref dropped);

        // The writer takes one batch out of the queue before it blocks.
        await _client.GetStringAsync($"/log?lines={seq.QueueLimit + seq.BatchSize + 1000}");

        dropped.Should().BePositive();
    }

    [Fact]
    public async Task Shutdown_WritesTheLastLineToTheFile()
    {
        _hungSeq.Stop();
        await StartAppAsync();
        var lastLine = $"last line {Guid.NewGuid()}";
        var logger = _app!.Services.GetRequiredService<ILogger<NLogConfigTests>>();
        for (var i = 0; i < 5000; i++) logger.LogInformation("line {Number}", i);
        logger.LogInformation("{LastLine}", lastLine);

        // app.Run() stops and disposes the host in the same way before the process exits.
        await _app.StopAsync();
        await _app.DisposeAsync();
        _app = null;

        var logs = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "logs"), "*.log");
        logs.SelectMany(File.ReadLines).Should().Contain(line => line.EndsWith(lastLine));
    }

    private async Task StartAppAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration["SeqServerUrl"] = $"http://127.0.0.1:{_seqPort}";
        builder.Configuration["SeqApiKey"] = "test";
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseNLog();
        _app = builder.Build();
        _app.MapGet("/log", (int lines, ILogger<NLogConfigTests> logger) =>
        {
            for (var i = 0; i < lines; i++) logger.LogInformation("line {Number}", i);
        });

        // Startup writes log lines too: with synchronous targets it blocks its thread on Seq.
        await Task.Run(() => _app.StartAsync()).WaitAsync(HangLimit);
        _client.BaseAddress = new Uri(_app.Urls.Single());
    }
}
