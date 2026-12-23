using Microsoft.Win32;
using Mixr.Core;
using Mixr.Core.Routing;
using Mixr.Windows;

namespace Mixr.App;

/// <summary>Owns the engine for as long as mixr runs. The window comes and goes, the tray icon stays.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly string _folder;
    private readonly Engine _engine;
    private readonly NotifyIcon _icon;
    private readonly SynchronizationContext _uiThread;
    private readonly RegisteredWaitHandle _showWait;
    private MainWindow? _window;
    private StateMessage? _state;

    public TrayApp(string folder, EngineLock engineLock, WaitHandle showRequested)
    {
        _folder = folder;
        _uiThread = new WindowsFormsSynchronizationContext();
        _engine = new Engine(new EngineOptions(folder), engineLock);
        _engine.StateChanged += state => _uiThread.Post(_ => Receive(state), null);
        _engine.MetersRead += meters => _uiThread.Post(_ => _window?.Send(meters), null);

        var menu = new ContextMenuStrip();
        menu.Opening += (_, e) =>
        {
            FillMenu(menu.Items);
            e.Cancel = false;
        };
        _icon = new NotifyIcon { Icon = AppIcon, Text = "mixr", ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowWindow();
            }
        };

        _showWait = ThreadPool.RegisterWaitForSingleObject(showRequested, (_, _) => _uiThread.Post(_ => ShowWindow(), null), null, Timeout.Infinite, executeOnlyOnce: false);
        SystemEvents.SessionEnded += OnSessionEnded;
        _engine.Start();
    }

    public static Icon AppIcon { get; } = Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;

    public void ShowWindow()
    {
        if (_window is null)
        {
            _window = new MainWindow(_engine, Path.Combine(_folder, "webview"));
            _window.FormClosed += (_, _) => _window = null;
            _window.Show();
        }

        if (_window.WindowState == FormWindowState.Minimized)
        {
            _window.WindowState = FormWindowState.Normal;
        }

        _window.Activate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.SessionEnded -= OnSessionEnded;
            _showWait.Unregister(null);
            _icon.Dispose();
            _window?.Dispose();
            _engine.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>Windows ends the process soon after this returns, so apps are put back here and not on the way out of Main.</summary>
    private void OnSessionEnded(object sender, SessionEndedEventArgs e) => _engine.Dispose();

    private void Receive(StateMessage state)
    {
        _state = state;
        _icon.Text = state.Config.Paused ? "mixr (paused)" : "mixr";
        _window?.Send(state);
    }

    private void FillMenu(ToolStripItemCollection items)
    {
        items.Clear();
        if (_state is { } state)
        {
            foreach (var route in state.Config.Routes)
            {
                items.Add(new ToolStripMenuItem(
                    NameOf(route, state).Replace("&", "&&", StringComparison.Ordinal),
                    null,
                    (_, _) => _engine.Send(new Edit.PutRoute(route with { Enabled = !route.Enabled })))
                {
                    Checked = route.Enabled,
                });
            }

            if (items.Count > 0)
            {
                items.Add(new ToolStripSeparator());
            }

            var paused = state.Config.Paused;
            items.Add(paused ? "Resume all routes" : "Pause all routes", null, (_, _) => _engine.Send(new Edit.SetPaused(!paused)));
        }

        items.Add("Open mixr", null, (_, _) => ShowWindow());
        items.Add("Quit", null, (_, _) => ExitThread());
    }

    private static string NameOf(Route route, StateMessage state)
    {
        string Device(Flow flow, string id) => id == DeviceKeys.Default
            ? "Windows default"
            : state.Config.Names.GetValueOrDefault(id) ?? state.World.Device(flow, id)?.Name ?? id;
        string Source(SourceRef source) => source.Kind switch
        {
            SourceKind.App => state.World.App(source.Id)?.Name ?? source.Id,
            SourceKind.Input => Device(Flow.Input, source.Id),
            _ => "All of " + Device(Flow.Output, source.Id),
        };
        string Join(IEnumerable<string> names, string none) => string.Join(", ", names) is { Length: > 0 } text ? text : none;

        return route.Name
            ?? (route.Sources.IsEmpty && route.Outputs.IsEmpty
                ? "New route"
                : $"{Join(route.Sources.Select(Source), "Nothing yet")} to {Join(route.Outputs.Select(o => Device(Flow.Output, o.Device)), "nowhere yet")}");
    }
}
