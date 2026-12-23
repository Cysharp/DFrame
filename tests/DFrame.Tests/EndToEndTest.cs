using DFrame.RestSdk;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace DFrame.Tests;

// Runs a controller and two workers in this process, and operates them by the REST API.
public sealed class DFrameFixture : IAsyncLifetime
{
    public const int WorkerCount = 2;

    Task? app;

    public DFrameClient Client { get; private set; } = default!;

    public async ValueTask InitializeAsync()
    {
        var (web, worker) = GetFreePorts();

        var builder = DFrameApp.CreateBuilder(web, worker);
        builder.ConfigureWorker(options => options.VirtualProcess = WorkerCount);
        app = builder.RunAsync();

        Client = new DFrameClient($"http://localhost:{web}");
        await WaitAsync(async () =>
        {
            if (app.IsCompleted) await app; // throws the reason of the exit
            try
            {
                return await Client.GetConnectionCountAsync() == WorkerCount;
            }
            catch (HttpRequestException)
            {
                return false; // not listening yet
            }
        });
    }

    // The app has no API to stop it, it ends with the test process.
    public ValueTask DisposeAsync() => default;

    public async Task<ExecutionResult> WaitResultAsync()
    {
        await WaitAsync(async () => !await Client.IsRunningAsync());
        return (await Client.GetLatestResultAsync())!;
    }

    public static async Task WaitAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!await condition())
        {
            await Task.Delay(50, timeout.Token);
        }
    }

    static (int, int) GetFreePorts()
    {
        using var a = new TcpListener(IPAddress.Loopback, 0);
        using var b = new TcpListener(IPAddress.Loopback, 0);
        a.Start();
        b.Start();
        return (((IPEndPoint)a.LocalEndpoint).Port, ((IPEndPoint)b.LocalEndpoint).Port);
    }
}

public class EndToEndTest(DFrameFixture fixture) : IClassFixture<DFrameFixture>
{
    [Fact]
    public async Task Request()
    {
        await fixture.Client.ExecuteRequestAsync(new() { Workload = nameof(SuccessWorkload), Concurrency = 4, TotalRequest = 10000 }, TestContext.Current.CancellationToken);
        var result = await fixture.WaitResultAsync();

        Assert.Equal(10000, result.Summary.SucceedSum);
        Assert.Equal(0, result.Summary.ErrorSum);
        Assert.Equal(DFrameFixture.WorkerCount, result.Results.Length);
    }

    [Fact]
    public async Task Error()
    {
        await fixture.Client.ExecuteRequestAsync(new() { Workload = nameof(ErrorWorkload), Concurrency = 1, TotalRequest = 4 }, TestContext.Current.CancellationToken);
        var result = await fixture.WaitResultAsync();

        Assert.Equal(4, result.Summary.ErrorSum);
        Assert.Contains(result.Results, x => x.ErrorMessage?.Contains("エラー") == true);
    }

    [Fact]
    public async Task Parameters()
    {
        await fixture.Client.ExecuteRequestAsync(new()
        {
            Workload = nameof(ParameterWorkload),
            Concurrency = 1,
            TotalRequest = DFrameFixture.WorkerCount,
            Parameters = new()
            {
                { "guid", "00112233-4455-6677-8899-aabbccddeeff" },
                { "fruit", "Orange" },
                { "array", "1,2,3" },
            },
        }, TestContext.Current.CancellationToken);
        var result = await fixture.WaitResultAsync();

        var values = result.Results.SelectMany(x => x.Results!.Values).Select(x => x!["values"]).ToArray();
        Assert.Equal(DFrameFixture.WorkerCount, values.Length);
        Assert.All(values, x => Assert.Equal("00112233-4455-6677-8899-aabbccddeeff|Orange|1,2,3|Grape|True|x|18446744073709551615|3.75|default||", x));
    }

    [Fact]
    public async Task Repeat()
    {
        var before = await fixture.Client.GetResultsCountAsync(TestContext.Current.CancellationToken);
        await fixture.Client.ExecuteRepeatAsync(new() { Workload = nameof(SuccessWorkload), Concurrency = 1, TotalRequest = 100, IncreaseTotalRequest = 50, RepeatCount = 3 }, TestContext.Current.CancellationToken);
        await DFrameFixture.WaitAsync(async () => await fixture.Client.GetResultsCountAsync() == before + 3 && !await fixture.Client.IsRunningAsync());

        var results = await fixture.Client.GetResultsListAsync(TestContext.Current.CancellationToken);
        Assert.Equal([100L, 150L, 200L], results.OrderBy(x => x.StartTime).TakeLast(3).Select(x => x.SucceedSum!.Value));
    }
}

public enum Fruit { Apple, Orange, Grape }

public class SuccessWorkload : Workload
{
    public override Task ExecuteAsync(WorkloadContext context) => Task.CompletedTask;
}

public class ErrorWorkload : Workload
{
    public override Task ExecuteAsync(WorkloadContext context) => throw new InvalidOperationException("エラー");
}

public class ParameterWorkload(Guid guid, Fruit fruit, int[] array, Fruit enumDefault = Fruit.Grape, bool b = true, char c = 'x', ulong ul = ulong.MaxValue, decimal m = 3.75m, string s = "default", Fruit? nullableEnum = null, Fruit[]? enumArray = null) : Workload
{
    public override Task ExecuteAsync(WorkloadContext context) => Task.CompletedTask;

    public override Dictionary<string, string>? Complete(WorkloadContext context) => new()
    {
        { "values", FormattableString.Invariant($"{guid}|{fruit}|{string.Join(",", array)}|{enumDefault}|{b}|{c}|{ul}|{m}|{s}|{nullableEnum}|{string.Join(",", enumArray ?? [])}") },
    };
}
