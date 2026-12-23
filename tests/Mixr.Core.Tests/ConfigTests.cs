using System.Text.Json;
using Mixr.Core.Routing;
using static Mixr.Core.Tests.Sample;

namespace Mixr.Core.Tests;

public class ConfigTests
{
    private const string MicName = "Microphone (6- ATR2500x-USB Microphone)";

    [Fact]
    public void A_slider_drag_undoes_in_one_step()
    {
        var editor = new ConfigEditor(Config(Downstairs), TimeProvider.System);
        for (var level = 79; level >= 40; level--)
        {
            editor.Apply(new Edit.PutRoute(WithOfficeLevel(level), "level1"), World());
        }

        editor.Apply(new Edit.Undo(), World());

        Assert.Equal(80, editor.Config.Routes[0].Outputs[1].Level);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Values_from_outside_are_forced_into_range()
    {
        var editor = new ConfigEditor(Config(), TimeProvider.System);
        var wild = Downstairs with { Name = "  ", Outputs = [new("office", 900, -5), new("office", 1, 1)] };

        editor.Apply(new Edit.PutRoute(wild), World());

        Assert.Equal([new Target("office", 100, 0)], editor.Config.Routes[0].Outputs.ToArray());
        Assert.Null(editor.Config.Routes[0].Name);
    }

    [Fact]
    public void Moving_past_the_end_stops_at_the_end()
    {
        var editor = new ConfigEditor(Config(Downstairs, MicTo("cable")), TimeProvider.System);

        editor.Apply(new Edit.MoveRoute("downstairs", 5), World());

        Assert.Equal(["mic", "downstairs"], editor.Config.Routes.Select(r => r.Id));
    }

    [Fact]
    public void A_mic_moved_to_another_port_is_still_the_same_mic()
    {
        KnownDevice known = new("mic-key", Flow.Input, "old-id", DeviceNames.Plain(MicName));
        Endpoint moved = new("new-id", Flow.Input, MicName.Replace("6-", "7-"), "7- ATR2500x-USB Microphone", true, false, false);

        var (_, inputs, updated) = DeviceNames.Identify([moved], [known]);

        Assert.Equal(("mic-key", "new-id", "ATR2500x-USB Microphone"), (inputs[0].Id, inputs[0].EndpointId, inputs[0].Name));
        Assert.Equal("new-id", updated[0].EndpointId);
    }

    [Fact]
    public void Two_devices_with_the_same_name_are_not_guessed_between()
    {
        KnownDevice known = new("mic-key", Flow.Input, "old-id", DeviceNames.Plain(MicName));
        Endpoint one = new("a", Flow.Input, MicName, "6- ATR2500x-USB Microphone", true, false, false);

        var (_, inputs, _) = DeviceNames.Identify([one, one with { Id = "b" }], [known]);

        Assert.False(inputs.Single(d => d.Id == "mic-key").Connected);
    }

    [Fact]
    public void A_device_that_returns_after_its_twin_took_its_place_gets_a_key_of_its_own()
    {
        KnownDevice known = new("first-id", Flow.Input, "first-id", DeviceNames.Plain(MicName));
        Endpoint second = new("second-id", Flow.Input, MicName, "6- ATR2500x-USB Microphone", true, false, false);
        var (_, _, rebound) = DeviceNames.Identify([second], [known]);

        var (_, inputs, _) = DeviceNames.Identify([second, second with { Id = "first-id" }], rebound);

        Assert.Equal("second-id", inputs.Single(d => d.Id == "first-id").EndpointId);
        Assert.Equal(2, inputs.Select(d => d.Id).Distinct().Count());
    }

    [Fact]
    public void One_new_device_does_not_replace_two_missing_ones()
    {
        KnownDevice one = new("one", Flow.Input, "old-1", DeviceNames.Plain(MicName));
        Endpoint only = new("new", Flow.Input, MicName, "6- ATR2500x-USB Microphone", true, false, false);

        var (_, inputs, _) = DeviceNames.Identify([only], [one, one with { Key = "two", EndpointId = "old-2" }]);

        Assert.Equal("new", inputs.Single(d => d.Connected).Id);
        Assert.Equal(["one", "two"], inputs.Where(d => !d.Connected).Select(d => d.Id));
    }

    [Fact]
    public void A_mentioned_device_is_remembered_after_it_disappears()
    {
        var editor = new ConfigEditor(Config(), TimeProvider.System);
        editor.Apply(new Edit.PutRoute(Downstairs), World());

        var (outputs, _, _) = DeviceNames.Identify([], editor.Config.Devices);

        Assert.Contains(outputs, d => d is { Id: "edifier", Connected: false });
    }

    [Fact]
    public void Config_and_messages_survive_the_trip_through_json()
    {
        var config = Config(Downstairs, MicTo(DeviceKeys.Default));

        var back = JsonSerializer.Deserialize<Config>(Wire.Write(config), Wire.Options)!;
        var edit = Assert.IsType<Edit.PutRoute>(Wire.Read(Wire.Write<UiMessage>(new Edit.PutRoute(Downstairs, "name"))));

        Assert.Equal(Wire.Write(config), Wire.Write(back));
        Assert.Equal(Wire.Write(Downstairs), Wire.Write(edit.Route));
        Assert.Throws<JsonException>(() => Wire.Read("""{"type":"putRoute"}"""));
        Assert.Throws<JsonException>(() => Wire.Read("""{"type":"nope"}"""));
    }

    [Fact]
    public void A_fresh_config_takes_the_only_virtual_output_as_quiet_device()
    {
        var world = World();
        var oneVirtual = world with { Outputs = [.. world.Outputs.Select(o => o with { Virtual = o.Id == "quiet" })] };
        var twoVirtual = world with { Outputs = [.. world.Outputs.Select(o => o with { Virtual = o.Id is "quiet" or "cable" })] };

        Assert.Equal("quiet", Picked(oneVirtual));
        Assert.Null(Picked(twoVirtual));
        Assert.Null(Picked(oneVirtual with { DefaultOut = "quiet" }));

        static string? Picked(World world)
        {
            var editor = new ConfigEditor(Mixr.Core.Routing.Config.Empty, TimeProvider.System);
            editor.PickQuietDevice(world);
            return editor.Config.QuietDevice;
        }
    }

    [Fact]
    public void A_quiet_device_the_user_turned_off_stays_off()
    {
        var world = World();
        world = world with { Outputs = [.. world.Outputs.Select(o => o with { Virtual = o.Id == "quiet" })] };
        var editor = new ConfigEditor(Mixr.Core.Routing.Config.Empty, TimeProvider.System);
        editor.PickQuietDevice(world);

        editor.Apply(new Edit.SetQuietDevice(null), world);

        Assert.False(editor.PickQuietDevice(world));
        Assert.Null(editor.Config.QuietDevice);
    }

    private static Route WithOfficeLevel(int level) =>
        Downstairs with { Outputs = Downstairs.Outputs.SetItem(1, new Target("office", level, 150)) };
}
