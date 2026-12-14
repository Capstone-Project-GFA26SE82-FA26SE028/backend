using System;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BackendVerification;

public sealed class CashierRealtimeProbe : IDisposable
{
    private readonly ClientWebSocket socket = new();
    private readonly CancellationTokenSource cancellation = new();
    private Task reader;
    private Task heartbeat;
    public ConcurrentQueue<string> Messages { get; } = new();

    public async Task Connect(string url, string token)
    {
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await socket.ConnectAsync(new Uri(url), timeout.Token);
        await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\u001e")),
            WebSocketMessageType.Text, true, timeout.Token);
        reader = Read();
        heartbeat = Heartbeat();
    }

    private async Task Heartbeat()
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), cancellation.Token);
                await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes("{\"type\":6}\u001e")),
                    WebSocketMessageType.Text, true, cancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
    }

    private async Task Read()
    {
        var buffer = new byte[16384];
        var pending = new StringBuilder();
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellation.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                pending.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                if (!result.EndOfMessage)
                {
                    continue;
                }

                var text = pending.ToString();
                var boundary = text.LastIndexOf('\u001e');
                if (boundary >= 0)
                {
                    foreach (var message in text.Substring(0, boundary).Split('\u001e'))
                    {
                        Messages.Enqueue(message);
                    }

                    pending.Clear();
                    pending.Append(text.Substring(boundary + 1));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (WebSocketException)
        {
        }
    }

    public void Dispose()
    {
        cancellation.Cancel();
        socket.Abort();
        reader?.GetAwaiter().GetResult();
        heartbeat?.GetAwaiter().GetResult();
        socket.Dispose();
        cancellation.Dispose();
    }
}
