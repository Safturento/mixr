using System.Collections.Immutable;
using System.Diagnostics;
using Mixr.Core;
using Mixr.Core.Dsp;
using Mixr.Core.Routing;
using Mixr.LiveTest;
using Mixr.Windows;
using NAudio.CoreAudioApi;

using var neverQuit = new ManualResetEvent(false);
if (Guard.TryRun(args, neverQuit))
{
    return 0;
}

switch (args)
{
    case ["click"]:
        Clicker.Run();
        return 0;
    case ["engine", var configFolder]:
        RunEngine(configFolder);
        return 0;
    case ["soak", var outputName, var quietName, var minutes]:
        return Soak(outputName, quietName, int.Parse(minutes, System.Globalization.CultureInfo.InvariantCulture));
    case [var outputName, var quietName]:
        return RunAll(outputName, quietName);
    default:
        Console.WriteLine("Usage: Mixr.LiveTest [soak] <part of an output's name> <part of the quiet device's name> [minutes]");
        return 2;
}

static int RunAll(string outputName, string quietName)
{
    const string app = "mixr-test-clicker.exe";
    var here = AppContext.BaseDirectory;
    var exe = Path.Combine(here, app);
    File.Copy(Environment.ProcessPath!, exe, overwrite: true);
    var output = Find(outputName);
    var quiet = Find(quietName);
    var failures = 0;

    void Check(string what, bool passed, string saw)
    {
        failures += passed ? 0 : 1;
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {what}  [{saw}]");
    }

    var route = new Route(
        "test", "Test", 0, true, true, Match.All,
        [new Test(TestKind.Connected, Flow.Output, output, true)],
        [new SourceRef(SourceKind.App, app)],
        [new Target(output, 100, 150)]);

    using (var clicker = Clicker.Start(exe))
    {
        Thread.Sleep(800);
        var before = OutputOf(clicker);
        var folder = NewFolder();
        using (var held = TakeLock())
        {
            if (new Parking().Apps.Any())
            {
                throw new InvalidOperationException("mixr still has an app to put back. Open that app first.");
            }

            Guard.Start();
            using (var engine = StartEngine(folder, quiet, route, held, out var states))
            {
                WaitUntil(() => IsOn(clicker, quiet));
                Thread.Sleep(500);
                Check("a routed app moves to the quiet device", IsOn(clicker, quiet), Describe(clicker));
                Check("the route reports that it is playing", states().Plan.Routes["test"].State == RouteState.Playing, states().Plan.Routes["test"].State.ToString());

                var gaps = Gaps(Listener.Clicks(Environment.ProcessId, TimeSpan.FromSeconds(5)));
                Check("each click is heard once more, 150 ms later", gaps.Count >= 3 && gaps.All(g => Math.Abs(g - 150) < 25), Show(gaps));

                engine.Send(new Edit.PutRoute(route with { Outputs = [new(output, 100, 250)] }));
                Thread.Sleep(1500);
                var later = Gaps(Listener.Clicks(Environment.ProcessId, TimeSpan.FromSeconds(5)));
                var change = later.DefaultIfEmpty().Average() - gaps.DefaultIfEmpty().Average();
                Check("100 ms more delay is heard 100 ms later", Math.Abs(change - 100) < 15, $"{change:F1} ms");

                engine.Send(new Edit.PutRoute(route with { Enabled = false }));
                WaitUntil(() => SameAs(before, clicker));
                Check("switching the route off puts the app back", SameAs(before, clicker), Describe(clicker));
            }
        }

        TestDirect(clicker, quiet, output, route, before, Check);
        TestTwoOutputs(clicker, app, output, quiet, Check);

        using (var engine = Process.Start(EngineProcess(folder = NewFolder(), quiet, route))!)
        {
            WaitUntil(() => IsOn(clicker, quiet));
            Check("another mixr process parks the app", IsOn(clicker, quiet), Describe(clicker));
            engine.Kill();
            engine.WaitForExit();
            WaitUntil(() => SameAs(before, clicker));
            Check("the guard puts the app back after a crash", SameAs(before, clicker), Describe(clicker));
        }

        using (var engine = Process.Start(EngineProcess(folder = NewFolder(), quiet, route))!)
        {
            WaitUntil(() => IsOn(clicker, quiet));
            clicker.StandardInput.Close();
            clicker.WaitForExit();
            engine.Kill();
            engine.WaitForExit();
            using var reopened = Clicker.Start(exe);
            Thread.Sleep(300);
            WaitUntil(() => SameAs(before, reopened));
            Check("an app that closed while parked is put back when it reopens", SameAs(before, reopened), Describe(reopened));
            Thread.Sleep(1500);
            reopened.StandardInput.Close();
            reopened.WaitForExit();
        }
    }

    Console.WriteLine(failures == 0 ? "All live checks passed." : $"{failures} live checks failed.");
    return failures == 0 ? 0 : 1;
}

/// <summary>The app itself plays on the first output, and mixr adds a copy on the second one. No quiet device is set.</summary>
static void TestDirect(Process clicker, string first, string second, Route route, string?[] before, Action<string, bool, string> check)
{
    using var held = TakeLock();
    var direct = route with { Tests = [], Outputs = [new(first, 100, 0), new(second, 100, 150)] };
    using (var engine = StartEngine(NewFolder(), null, direct, held, out var states))
    {
        WaitUntil(() => IsOn(clicker, first));
        Thread.Sleep(1500);
        check("an app moves straight to an output without delay", IsOn(clicker, first), Describe(clicker));
        check("that needs no quiet device", states().Plan.Routes["test"].State == RouteState.Playing, states().Plan.Routes["test"].State.ToString());
        var gaps = Gaps(Listener.Clicks(Environment.ProcessId, TimeSpan.FromSeconds(5)));
        check("the copy is heard 150 ms after the app itself", gaps.Count >= 3 && gaps.All(g => Math.Abs(g - 150) < 25), Show(gaps));

        engine.Send(new Edit.PutRoute(direct with { Outputs = [new(second, 100, 0), new(first, 100, 150)] }));
        WaitUntil(() => IsOn(clicker, second));
        check("changing the outputs moves the app along", IsOn(clicker, second), Describe(clicker));
    }

    WaitUntil(() => SameAs(before, clicker));
    check("the app is put back from a direct output too", SameAs(before, clicker), Describe(clicker));
}

static void TestTwoOutputs(Process clicker, string app, string first, string second, Action<string, bool, string> check)
{
    using var graph = PlayOnTwo(clicker, app, first, second);
    Thread.Sleep(1000);
    var apart = Apart(TimeSpan.FromSeconds(6));
    check("one app is heard on two outputs, 150 ms apart", apart.Count >= 3 && apart.All(g => Math.Abs(g - 150) < 25), Show(apart));
    var byClocks = graph.LatencyTo(first) - graph.LatencyTo(second);
    check("the clocks of both outputs agree", Math.Abs(byClocks - 150) < 10, $"{graph.LatencyTo(first):F1} - {graph.LatencyTo(second):F1} = {byClocks:F1} ms");
}

/// <remarks>
/// The gap comes from the clocks of the outputs. Listening only proves that both play, because Windows mixes a recorded
/// process in 10 ms steps: the same running streams are heard 140 or 150 ms apart after the recording restarts.
/// </remarks>
static int Soak(string outputName, string quietName, int minutes)
{
    const string app = "mixr-test-clicker.exe";
    var exe = Path.Combine(AppContext.BaseDirectory, app);
    File.Copy(Environment.ProcessPath!, exe, overwrite: true);
    using var clicker = Clicker.Start(exe);
    using var self = Process.GetCurrentProcess();
    Thread.Sleep(800);
    var gaps = new List<double>();
    var (first, second) = (Find(outputName), Find(quietName));
    var dropouts = 0;
    using (var graph = PlayOnTwo(clicker, app, first, second))
    {
        var clock = Stopwatch.StartNew();
        for (var minute = 0; minute <= minutes; minute++)
        {
            while (clock.Elapsed < TimeSpan.FromMinutes(minute))
            {
                Thread.Sleep(200);
            }

            var apart = Apart(TimeSpan.FromSeconds(10));
            if (apart.Count < 5 || Math.Abs(apart.Average() - 150) > 25)
            {
                Console.WriteLine($"FAIL  minute {minute}: heard {Show(apart)}");
                return 1;
            }

            gaps.Add(graph.LatencyTo(first) - graph.LatencyTo(second));
            dropouts = graph.TimesEmpty;
            self.Refresh();
            Console.WriteLine($"minute {minute,3}  apart {gaps[^1]:F1} ms, heard {apart.Average():F1} ms  dropouts {dropouts}  memory {GC.GetTotalMemory(true) / 1024} KB managed, {self.PrivateMemorySize64 / 1048576} MB private");
        }
    }

    var steady = dropouts == 0 && gaps.Max() - gaps.Min() < 10 && gaps.All(g => Math.Abs(g - 150) < 10);
    Console.WriteLine($"{(steady ? "PASS" : "FAIL")}  the gap stayed between {gaps.Min():F1} and {gaps.Max():F1} ms, with {dropouts} dropouts");
    clicker.StandardInput.Close();
    clicker.WaitForExit();
    return steady ? 0 : 1;
}

static Graph PlayOnTwo(Process clicker, string app, string first, string second)
{
    var world = new World(
        [new(first, first, first, first, true), new(second, second, second, second, true)],
        [],
        null,
        null,
        [new App(app, app, true, false, null, [(uint)clicker.Id])]);
    Connection To(string device, int delay) =>
        new("test", new ResolvedSource(SourceKind.App, app), device, device, 100, delay, false, ConnectionStatus.Ok, true, Late: Timing.App + delay);
    var plan = new Plan(ImmutableDictionary<string, RouteReport>.Empty, [To(first, 150), To(second, 0)], ImmutableSortedDictionary<string, string>.Empty, true);

    var graph = new Graph(() => { });
    graph.Apply(plan, world, (id, code) => Console.WriteLine($"{id} refused 0x{code:X8}"), name => Console.WriteLine($"{name} refused"));
    graph.SetLevels(_ => true);
    return graph;
}

static List<double> Apart(TimeSpan duration)
{
    var clicks = Listener.Clicks(Environment.ProcessId, duration);
    return [.. clicks.Select(own => clicks.Where(c => c >= own && c < own + 600).ToList()).Where(second => second.Count == 3).Select(second => second[2] - second[1])];
}

static void RunEngine(string folder)
{
    using var held = TakeLock();
    Log.Open();
    Guard.Start();
    using var engine = new Engine(new EngineOptions(folder) { RefuseAudibleQuietDevice = false }, held);
    engine.Start();
    Thread.Sleep(Timeout.Infinite);
}

static EngineLock TakeLock() =>
    EngineLock.TryTake(TimeSpan.FromSeconds(5)) ?? throw new InvalidOperationException("mixr is running. Quit it from its tray icon first.");

static Engine StartEngine(string folder, string? quiet, Route route, EngineLock held, out Func<StateMessage> latest)
{
    WriteConfig(folder, quiet, route);
    StateMessage? last = null;
    Log.Open();
    var engine = new Engine(new EngineOptions(folder) { RefuseAudibleQuietDevice = false }, held);
    engine.StateChanged += state => last = state;
    engine.Start();
    latest = () => last!;
    return engine;
}

static ProcessStartInfo EngineProcess(string folder, string quiet, Route route)
{
    WriteConfig(folder, quiet, route);
    return new ProcessStartInfo(Environment.ProcessPath!, ["engine", folder]) { UseShellExecute = false };
}

static void WriteConfig(string folder, string? quiet, Route route) =>
    new JsonFile<Config>(Path.Combine(folder, "config.json"), Config.Empty)
        .Write(Config.Empty with { QuietDevice = quiet, Routes = [route] });

static string NewFolder() => Directory.CreateTempSubdirectory("mixr-live-").FullName;

static string Find(string name)
{
    using var devices = new MMDeviceEnumerator();
    return devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Single(d => d.FriendlyName.Contains(name)).ID;
}

static string?[] OutputOf(Process process) => AppOutputPolicy.Read((uint)process.Id) ?? ["unreadable"];

static bool IsOn(Process process, string endpointId) => OutputOf(process).All(role => role == endpointId);

static bool SameAs(string?[] before, Process process) => OutputOf(process).SequenceEqual(before);

static string Describe(Process process) => string.Join(", ", OutputOf(process).Select(role => role ?? "default").Distinct());

static void WaitUntil(Func<bool> done)
{
    var clock = Stopwatch.StartNew();
    while (!done() && clock.Elapsed < TimeSpan.FromSeconds(8))
    {
        Thread.Sleep(50);
    }
}

static List<double> Gaps(List<double> clicks) =>
    [.. clicks.Zip(clicks.Skip(1), (a, b) => b - a).Where(g => g < 600)];

static string Show(IEnumerable<double> gaps) => string.Join(", ", gaps.Select(g => $"{g:F1}")) + " ms";
