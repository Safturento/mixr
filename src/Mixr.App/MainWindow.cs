using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Mixr.Core;
using Mixr.Windows;

namespace Mixr.App;

internal sealed class MainWindow : Form
{
    private const string Host = "mixr.example";
    private const string Home = $"https://{Host}/index.html";

    /// <summary>WebView2 fails with this when the window is destroyed before it has finished loading.</summary>
    private const int WindowGone = unchecked((int)0x80004004);

    private readonly Engine _engine;
    private readonly Action _installUpdate;
    private readonly string _browserFolder;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    public MainWindow(Engine engine, Action installUpdate, string browserFolder)
    {
        _engine = engine;
        _installUpdate = installUpdate;
        _browserFolder = browserFolder;
        Text = "mixr";
        Icon = TrayApp.AppIcon;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1100, 760);
        MinimumSize = SizeFromClientSize(new Size(820, 600));
        BackColor = Application.IsDarkModeEnabled ? Color.FromArgb(0x26, 0x30, 0x2e) : Color.FromArgb(0xd3, 0xda, 0xd8);
        _web.DefaultBackgroundColor = BackColor;
        Controls.Add(_web);
    }

    public void Send<T>(T message)
    {
        if (_web.CoreWebView2 is { } core)
        {
            core.PostWebMessageAsJson(Wire.Write(message));
        }
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, _browserFolder));
        }
        catch (System.Runtime.InteropServices.COMException error) when (error.HResult == WindowGone)
        {
            // A message here would keep mixr running when it was asked to quit.
            return;
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or ObjectDisposedException or InvalidOperationException)
        {
            Log.Write($"the window could not open: {error}");
            if (!IsDisposed)
            {
                MessageBox.Show(this, "mixr could not show its window. Install the Microsoft Edge WebView2 Runtime, then open mixr again. Your routes keep running.", "mixr", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                Close();
            }

            return;
        }

        var core = _web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Path.Combine(AppContext.BaseDirectory, "ui"), CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationStarting += (_, args) => args.Cancel = args.Uri != Home;
        core.NewWindowRequested += (_, args) => args.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.Navigate(Home);
        WatchMeters();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        WatchMeters();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _engine.WatchMeters(false);
        base.OnFormClosed(e);
    }

    private void WatchMeters() => _engine.WatchMeters(_web.CoreWebView2 is not null && WindowState != FormWindowState.Minimized);

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var message = Wire.Read(e.WebMessageAsJson);
            if (message is UiMessage.InstallUpdate)
            {
                _installUpdate();
            }
            else
            {
                _engine.Send(message);
            }
        }
        catch (JsonException error)
        {
            Log.Write($"the window sent something unreadable: {error.Message}");
        }
    }
}
