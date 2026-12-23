using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Mixr.Core;
using Mixr.Sim;

// Serves the real UI with the real planner and a pretend Windows, so the UI can be worked on and tested
// without audio devices. Usage: dotnet run --project tools/Mixr.Sim [scene], then open http://localhost:5180
var ui = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../ui"));
var builder = WebApplication.CreateSlimBuilder();
builder.WebHost.UseUrls("http://localhost:5180");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();
app.UseWebSockets();
app.UseFileServer(new FileServerOptions { FileProvider = new PhysicalFileProvider(ui) });

app.Map("/engine", async context =>
{
    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var pc = new PretendPc(context.Request.Query["scene"].FirstOrDefault() ?? args.FirstOrDefault() ?? "example");
    using var turn = new SemaphoreSlim(1);
    var meters = Task.Run(async () =>
    {
        while (socket.State == WebSocketState.Open)
        {
            await Send(Wire.Write(pc.Meters()));
            await Task.Delay(50);
        }
    });

    while (await Receive() is { } text)
    {
        using var json = JsonDocument.Parse(text);
        if (json.RootElement.TryGetProperty("sim", out var action))
        {
            pc.Do(action.GetString()!, json.RootElement);
        }
        else
        {
            pc.Handle(Wire.Read(text));
        }

        await Send(Wire.Write(pc.State()));
    }

    await meters;

    async Task Send(string text)
    {
        await turn.WaitAsync();
        try
        {
            if (socket.State == WebSocketState.Open)
            {
                await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
        catch (WebSocketException)
        {
            // The page was closed.
        }
        finally
        {
            turn.Release();
        }
    }

    async Task<string?> Receive()
    {
        var buffer = new byte[1 << 20];
        var length = 0;
        try
        {
            while (true)
            {
                var part = await socket.ReceiveAsync(buffer.AsMemory(length), CancellationToken.None);
                if (part.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                length += part.Count;
                if (part.EndOfMessage)
                {
                    return Encoding.UTF8.GetString(buffer, 0, length);
                }
            }
        }
        catch (WebSocketException)
        {
            return null;
        }
    }
});

app.Run();
