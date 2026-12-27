using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.Channels;

namespace MdmServer.Services;

/// <summary>
/// Pushes change notifications to open dashboards over Server-Sent Events, so pages update without polling.
/// Events carry ids only; the page re-reads what it shows through the normal (permission-checked) API.
/// </summary>
public class LiveHub
{
    private record Client(Channel<string> Channel, string[]? Groups, bool Alerts);
    private readonly ConcurrentDictionary<Guid, Client> _clients = new();

    public void Publish(string type, object data, string? deviceGroup = null)
    {
        var json = JsonSerializer.Serialize(data, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var msg = $"event: {type}\ndata: {json}\n\n";
        foreach (var c in _clients.Values)
        {
            if (c.Groups != null && (deviceGroup == null || !c.Groups.Contains(deviceGroup)) && type != "policy") continue;
            if (type == "alert" && !c.Alerts) continue;
            c.Channel.Writer.TryWrite(msg);
        }
    }

    /// <summary>
    /// Someone's access changed. Tells every page to re-read its permissions, then ends the streams: browsers
    /// reconnect by themselves, and the new connection is checked again (or refused).
    /// </summary>
    public void AccessChanged()
    {
        foreach (var c in _clients.Values)
        {
            c.Channel.Writer.TryWrite("event: access\ndata: {}\n\n");
            c.Channel.Writer.TryComplete();
        }
    }

    public async Task Stream(HttpContext ctx, ClaimsPrincipal user)
    {
        ctx.Response.Headers.ContentType = "text/event-stream";
        ctx.Response.Headers.CacheControl = "no-cache";
        ctx.Response.Headers["X-Accel-Buffering"] = "no";
        ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<string>(new BoundedChannelOptions(200) { FullMode = BoundedChannelFullMode.DropOldest });
        _clients[id] = new Client(channel, Scope.Groups(user), user.Can(Permissions.Alerts));
        try
        {
            await ctx.Response.WriteAsync("retry: 5000\n\n", ctx.RequestAborted);
            await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            while (!ctx.RequestAborted.IsCancellationRequested)
            {
                using var heartbeat = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted);
                heartbeat.CancelAfter(TimeSpan.FromSeconds(25));
                string msg;
                try { msg = await channel.Reader.ReadAsync(heartbeat.Token); }
                catch (OperationCanceledException) when (!ctx.RequestAborted.IsCancellationRequested) { msg = ": ping\n\n"; }
                await ctx.Response.WriteAsync(msg, ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
        }
        catch (OperationCanceledException) { }
        catch (ChannelClosedException) { }
        finally { _clients.TryRemove(id, out _); }
    }
}
