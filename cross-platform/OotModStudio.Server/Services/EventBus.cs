using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

namespace OotModStudio.Server.Services;

public sealed record SseEvent(long Id, string Type, string DataJson);

/// Broadcasts structured sidecar events over GET /api/v1/events (SSE).
public sealed class EventBus
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    long _nextId;
    readonly ConcurrentDictionary<long, Channel<SseEvent>> _subscribers = new();
    long _nextSubId;

    public void Publish(string type, object payload)
    {
        long id = Interlocked.Increment(ref _nextId);
        string data = JsonSerializer.Serialize(payload, Json);
        var ev = new SseEvent(id, type, data);
        foreach (var (_, ch) in _subscribers)
            ch.Writer.TryWrite(ev);
    }

    public async IAsyncEnumerable<SseEvent> Subscribe([EnumeratorCancellation] CancellationToken ct)
    {
        long subId = Interlocked.Increment(ref _nextSubId);
        var ch = Channel.CreateBounded<SseEvent>(new BoundedChannelOptions(256)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
        _subscribers[subId] = ch;
        try
        {
            await foreach (var ev in ch.Reader.ReadAllAsync(ct))
                yield return ev;
        }
        finally
        {
            _subscribers.TryRemove(subId, out _);
            ch.Writer.TryComplete();
        }
    }
}
