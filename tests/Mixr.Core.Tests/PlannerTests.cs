using System.Collections.Immutable;
using Mixr.Core.Routing;
using static Mixr.Core.Tests.Sample;

namespace Mixr.Core.Tests;

public class PlannerTests
{
    [Fact]
    public void Spotify_plays_on_both_speakers_while_the_bluetooth_ones_are_connected()
    {
        var plan = Planner.Build(Config(Downstairs), World());

        Assert.Equal(RouteState.Playing, plan.Routes["downstairs"].State);
        Assert.Equal(["spotify.exe"], plan.Parked.ToArray());
        Assert.Equal(
            [("downstairs", "edifier", 0), ("downstairs", "office", 150)],
            Heard(plan, "spotify.exe"));
        Assert.Equal([("windows", "office", 0)], Heard(plan, "chrome.exe"));
    }

    [Fact]
    public void Everything_returns_to_windows_when_the_bluetooth_speakers_leave()
    {
        var plan = Planner.Build(Config(Downstairs), World(without: "edifier"));

        Assert.Equal(RouteState.Waiting, plan.Routes["downstairs"].State);
        Assert.Empty(plan.Parked);
        Assert.Equal([("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Fact]
    public void Without_a_condition_the_connected_output_keeps_playing()
    {
        var plan = Planner.Build(Config(Downstairs with { Tests = [] }), World(without: "edifier"));

        Assert.Equal([("downstairs", "office", 150)], Heard(plan, "spotify.exe"));
        Assert.Contains(plan.Connections, c => c is { Device: "edifier", Status: ConnectionStatus.Missing });
    }

    [Fact]
    public void An_app_is_never_silenced_when_no_output_works()
    {
        var route = Downstairs with { Tests = [], Outputs = [new("edifier", 100, 0)] };

        var plan = Planner.Build(Config(route), World(without: "edifier"));

        Assert.Equal(RouteState.Stuck, plan.Routes["downstairs"].State);
        Assert.Empty(plan.Parked);
        Assert.Equal([("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Theory]
    [InlineData("disconnected")]
    [InlineData("blocked")]
    [InlineData("default")]
    [InlineData("used as an output")]
    public void An_app_stays_on_its_own_output_when_the_quiet_device_is(string problem)
    {
        var world = problem switch
        {
            "disconnected" => World(without: "quiet"),
            "blocked" => World() with { QuietBlocker = "Voicemeeter is running" },
            "default" => World() with { DefaultOut = "quiet" },
            _ => World(),
        };
        Route[] others = problem == "used as an output" ? [MicTo("quiet")] : [];

        var plan = Planner.Build(Config([Downstairs, .. others]), world);

        Assert.False(plan.QuietReady);
        Assert.Empty(plan.Parked);
        Assert.All(plan.Connections.Where(c => c.Route == "downstairs"), c => Assert.Equal(ConnectionStatus.NoQuiet, c.Status));
    }

    [Fact]
    public void A_route_that_cannot_move_the_app_leaves_the_output_to_one_that_only_adds()
    {
        var adds = Downstairs with { Id = "adds", Only = false, Outputs = [new("edifier", 60, 0)] };

        var plan = Planner.Build(Config(Downstairs, adds), World(without: "quiet"));

        Assert.Equal([("adds", "edifier", 0), ("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Fact]
    public void An_app_that_cannot_be_moved_can_still_be_copied()
    {
        var world = World();
        world = world with { Apps = [.. world.Apps.Select(a => a with { Refusal = Refusal.Move })] };
        var adds = Downstairs with { Id = "adds", Only = false, Outputs = [new("edifier", 60, 0)] };

        var plan = Planner.Build(Config(Downstairs, adds), world);

        Assert.Equal(RouteState.Stuck, plan.Routes["downstairs"].State);
        Assert.Equal([("adds", "edifier", 0), ("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Fact]
    public void An_app_windows_will_not_hand_over_stays_where_it_is()
    {
        var world = World();
        world = world with { Apps = [.. world.Apps.Select(a => a with { Refusal = a.Id == "spotify.exe" ? Refusal.Capture : Refusal.None })] };

        var plan = Planner.Build(Config(Downstairs), world);

        Assert.Equal(RouteState.Stuck, plan.Routes["downstairs"].State);
        Assert.Empty(plan.Parked);
        Assert.Equal([("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Fact]
    public void A_copy_does_not_double_an_app_that_fell_back_to_the_default()
    {
        var world = World(without: "headphones");
        world = world with { Apps = [.. world.Apps.Select(a => a with { OwnOutput = "headphones" })] };

        var plan = Planner.Build(Config(Downstairs with { Only = false }), world);

        Assert.Equal([("downstairs", "edifier", 0), ("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Fact]
    public void Default_output_follows_windows_as_an_endpoint_and_as_a_condition()
    {
        var follows = MicTo(DeviceKeys.Default) with
        {
            Tests = [new Test(TestKind.Default, Flow.Output, "office", false)],
        };

        var atOffice = Planner.Build(Config(follows), World());
        var onHeadphones = Planner.Build(Config(follows), World() with { DefaultOut = "headphones" });

        Assert.Equal(RouteState.Waiting, atOffice.Routes["mic"].State);
        Assert.Contains(onHeadphones.Connections, c => c is { Route: "mic", Device: "headphones", Runs: true });
    }

    [Fact]
    public void A_device_picked_by_name_beats_the_default_when_both_are_the_same_device()
    {
        var route = Downstairs with { Outputs = [new(DeviceKeys.Default, 100, 0), new("office", 80, 150)] };

        var plan = Planner.Build(Config(route), World());

        Assert.Equal([("downstairs", "office", 150)], Heard(plan, "spotify.exe"));
        Assert.Equal(ConnectionStatus.Covered, plan.Connections.Single(c => c.Asked == DeviceKeys.Default && c.Route == "downstairs").Status);
    }

    [Fact]
    public void Overlapping_routes_add_up_and_the_higher_one_sets_a_shared_device()
    {
        var late = Downstairs with { Id = "late", Tests = [], Outputs = [new("headphones", 100, 0), new("office", 30, 0)] };

        var plan = Planner.Build(Config(Downstairs, late), World());

        Assert.Equal(
            [("downstairs", "edifier", 0), ("downstairs", "office", 150), ("late", "headphones", 0)],
            Heard(plan, "spotify.exe"));
        var covered = plan.Connections.Single(c => c.Status == ConnectionStatus.Covered);
        Assert.Equal("downstairs", plan.Connections[covered.CoveredBy!.Value].Route);
    }

    [Fact]
    public void A_copy_that_would_feed_back_is_refused_and_the_rest_runs()
    {
        var there = CopyOf("office", "edifier") with { Id = "there" };
        var back = CopyOf("edifier", "office") with { Id = "back" };

        var plan = Planner.Build(Config(there, back), World());

        Assert.Equal(RouteState.Playing, plan.Routes["there"].State);
        Assert.Equal(RouteState.Stuck, plan.Routes["back"].State);
        Assert.Equal(ConnectionStatus.Loop, plan.Connections.Single(c => c.Route == "back").Status);
    }

    [Fact]
    public void A_loop_through_a_virtual_cable_is_refused()
    {
        var into = CopyOf("office", "cable") with { Id = "into" };
        var outOf = MicTo("office") with { Id = "outOf", Sources = [new(SourceKind.Input, "cable-out")] };

        var plan = Planner.Build(Config(into, outOf), World());

        Assert.Equal(ConnectionStatus.Loop, plan.Connections.Single(c => c.Route == "outOf").Status);
    }

    [Fact]
    public void A_device_copied_into_itself_is_refused()
    {
        var plan = Planner.Build(Config(CopyOf("office", DeviceKeys.Default)), World());

        Assert.Equal(ConnectionStatus.Loop, plan.Connections.Single(c => c.Route == "copy").Status);
    }

    [Fact]
    public void A_held_output_is_skipped_and_the_other_keeps_playing()
    {
        var world = World();
        world = world with { Outputs = [.. world.Outputs.Select(o => o.Id == "office" ? o with { Held = true } : o)] };

        var plan = Planner.Build(Config(Downstairs), world);

        Assert.Equal([("downstairs", "edifier", 0)], Heard(plan, "spotify.exe"));
        Assert.Equal(ConnectionStatus.Held, plan.Connections.Single(c => c is { Route: "downstairs", Device: "office" }).Status);
    }

    [Fact]
    public void A_copy_does_not_double_an_app_on_the_output_it_already_uses()
    {
        var plan = Planner.Build(Config(Downstairs with { Only = false }), World());

        Assert.Empty(plan.Parked);
        Assert.Equal([("downstairs", "edifier", 0), ("windows", "office", 0)], Heard(plan, "spotify.exe"));
    }

    [Fact]
    public void An_app_with_its_own_output_in_windows_settings_is_shown_there()
    {
        var world = World();
        world = world with { Apps = [.. world.Apps.Select(a => a.Id == "chrome.exe" ? a with { OwnOutput = "headphones" } : a)] };

        var plan = Planner.Build(Config(Downstairs), world);

        Assert.Equal([("windows", "headphones", 0)], Heard(plan, "chrome.exe"));
    }

    [Fact]
    public void Echo_is_reported_when_an_app_reaches_a_device_directly_and_inside_a_copy()
    {
        var plan = Planner.Build(Config(Downstairs, CopyOf("office", "edifier")), World());

        Assert.Equal([new Echo("spotify.exe", "edifier")], plan.Routes["copy"].Echo.ToArray());
    }

    [Fact]
    public void Pausing_puts_every_app_back()
    {
        var plan = Planner.Build(Config(Downstairs) with { Paused = true }, World());

        Assert.Equal(RouteState.Paused, plan.Routes["downstairs"].State);
        Assert.Empty(plan.Parked);
    }

    [Fact]
    public void Any_of_several_conditions_can_be_enough()
    {
        var route = Downstairs with
        {
            Match = Match.Any,
            Tests = [new(TestKind.Connected, Flow.Output, "headphones", true), new(TestKind.Connected, Flow.Output, "edifier", true)],
        };

        var plan = Planner.Build(Config(route), World(without: "headphones"));

        Assert.Equal(Gate.Active, plan.Routes["downstairs"].Gate);
        Assert.Equal([false, true], plan.Routes["downstairs"].Tests.ToArray());
    }

    [Fact]
    public void A_route_carries_sound_while_its_app_plays()
    {
        Assert.True(Planner.Build(Config(Downstairs), World()).CarriesSound);
    }

    [Fact]
    public void An_app_that_has_a_session_but_is_silent_carries_nothing()
    {
        var world = World() with { Apps = [.. World().Apps.Select(a => a with { Playing = false })] };

        Assert.False(Planner.Build(Config(Downstairs), world).CarriesSound);
    }

    [Fact]
    public void Sound_that_no_route_touches_is_not_cut_by_stopping_mixr()
    {
        Assert.False(Planner.Build(Config(), World()).CarriesSound);
        Assert.False(Planner.Build(Config(Downstairs) with { Paused = true }, World()).CarriesSound);
    }

    [Fact]
    public void A_routed_microphone_counts_as_sound_for_as_long_as_it_is_there()
    {
        Assert.True(Planner.Build(Config(MicTo("cable")), World()).CarriesSound);
    }

    private static (string Route, string Device, int Delay)[] Heard(Plan plan, string app) =>
    [
        .. plan.Connections
            .Where(c => c.Source.Id == app && c is { Status: ConnectionStatus.Ok, Present: true })
            .Select(c => (c.Route, c.Device!, c.Delay))
            .Order(),
    ];
}
