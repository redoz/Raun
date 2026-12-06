using Aspire.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Raun.Aspire.Test;

/// <summary>
/// Unit coverage for the parts of Raun.Aspire that need no container runtime. Actually standing
/// up an AppHost is the sample's job.
/// </summary>
public class AspireRunOptionsTests
{
    private sealed class Marker;

    [Fact]
    public void WaitFor_is_additive_across_calls()
    {
        // Additive so a suite can compose its configuration from several helpers rather than being
        // forced into a single call site.
        var options = new AspireRunOptions();

        options.WaitFor("postgres");
        options.WaitFor("api", "worker");

        Assert.Equal(["postgres", "api", "worker"], options.WaitForResources);
    }

    [Fact]
    public void WaitFor_defaults_to_nothing()
    {
        Assert.Empty(new AspireRunOptions().WaitForResources);
    }

    [Fact]
    public void StartupTimeout_defaults_to_five_minutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), new AspireRunOptions().StartupTimeout);
    }

    [Fact]
    public void ShutdownTimeout_defaults_to_one_minute_and_rejects_what_cannot_be_waited_for()
    {
        var options = new AspireRunOptions();
        Assert.Equal(TimeSpan.FromMinutes(1), options.ShutdownTimeout);

        options.ShutdownTimeout = Timeout.InfiniteTimeSpan;
        Assert.Equal(Timeout.InfiniteTimeSpan, options.ShutdownTimeout);

        Assert.Throws<ArgumentOutOfRangeException>(() => options.ShutdownTimeout = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.ShutdownTimeout = TimeSpan.MaxValue);
    }

    [Fact]
    public void Every_setting_of_a_plain_suite_can_be_set_for_an_Aspire_one()
    {
        var options = new AspireRunOptions();

        options.Run.CleanupTimeout = TimeSpan.FromMinutes(2);
        options.Run.CancellationGracePeriod = TimeSpan.Zero;

        Assert.Equal(new Raun.Mtp.RaunTestOptions { CleanupTimeout = TimeSpan.FromMinutes(2), CancellationGracePeriod = TimeSpan.Zero }, options.Run);
    }

    [Fact]
    public void No_session_preflight_means_no_callback()
    {
        Assert.Null(new AspireRunOptions().SessionPreflightCallback);
    }

    [Fact]
    public async Task Session_preflights_run_in_registration_order_one_at_a_time_with_the_sessions_context()
    {
        var calls = new List<string>();
        var ctx = new ScenarioContext("s", "s", services: null, CancellationToken.None);
        var options = new AspireRunOptions();
        options.SessionPreflight(async c =>
        {
            Assert.Same(ctx, c);
            await Task.Yield();
            calls.Add("first");
        });
        options.SessionPreflight(_ =>
        {
            calls.Add("second");
            return Task.CompletedTask;
        });

        await options.SessionPreflightCallback!(ctx);

        Assert.Equal(["first", "second"], calls);
    }

    [Fact]
    public async Task A_failing_session_preflight_stops_the_ones_after_it()
    {
        var ranSecond = false;
        var options = new AspireRunOptions();
        options.SessionPreflight(_ => Task.FromException(new InvalidOperationException("reset failed")));
        options.SessionPreflight(_ =>
        {
            ranSecond = true;
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => options.SessionPreflightCallback!(new ScenarioContext("s", "s", services: null, CancellationToken.None)));

        Assert.False(ranSecond);
    }
    [Fact]
    public void Service_registrations_accumulate_and_all_are_applied()
    {
        var options = new AspireRunOptions();
        options.Services(s => s.AddSingleton("first"));
        options.Services(s => s.AddSingleton(new Marker()));

        var services = new ServiceCollection();
        options.ApplyServices(services);
        using var provider = services.BuildServiceProvider();

        Assert.Equal("first", provider.GetRequiredService<string>());
        Assert.NotNull(provider.GetRequiredService<Marker>());
    }

    [Fact]
    public void Aspire_throws_an_actionable_message_when_no_application_is_registered()
    {
        var ctx = new ScenarioContext("s", "s", services: null, CancellationToken.None);

        var ex = Assert.Throws<InvalidOperationException>(ctx.Aspire);

        Assert.Contains("RaunAspire.RunAsync", ex.Message, StringComparison.Ordinal);
        Assert.Contains("RaunGenerateProgram", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Aspire_throws_when_services_exist_but_hold_no_application()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var ctx = new ScenarioContext("s", "s", provider, CancellationToken.None);

        Assert.Throws<InvalidOperationException>(ctx.Aspire);
    }

    [Fact]
    public void Aspire_returns_the_registered_application()
    {
        // DistributedApplication cannot be constructed here without an AppHost, so the registration
        // is exercised through the same resolution path with a stand-in provider.
        var app = (DistributedApplication?)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(typeof(DistributedApplication));
        using var provider = new ServiceCollection().AddSingleton(app!).BuildServiceProvider();
        var ctx = new ScenarioContext("s", "s", provider, CancellationToken.None);

        Assert.Same(app, ctx.Aspire());
    }
}
