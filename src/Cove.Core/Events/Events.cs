namespace Cove.Core.Events;

public enum EventType
{
    // Entity lifecycle
    VideoCreated, VideoUpdated, VideoDeleted,
    PerformerCreated, PerformerUpdated, PerformerDeleted,
    TagCreated, TagUpdated, TagDeleted, TagMerged,
    StudioCreated, StudioUpdated, StudioDeleted,
    GalleryCreated, GalleryUpdated, GalleryDeleted,
    ImageCreated, ImageUpdated, ImageDeleted,
    AudioCreated, AudioUpdated, AudioDeleted,
    TextCreated, TextUpdated, TextDeleted,
    GroupCreated, GroupUpdated, GroupDeleted,

    // User set or cleared a rating on an entity. The published EntityEvent carries a
    // Dictionary<string,object?> { userId, aspect, value } as its Entity payload (value null = cleared).
    RatingCreated, RatingUpdated, RatingDeleted,

    // Jobs
    ScanStarted, ScanProgress, ScanCompleted,
    GenerateStarted, GenerateProgress, GenerateCompleted,
    CleanStarted, CleanProgress, CleanCompleted,

    // System
    ServerStarted, ServerStopping,

    // A user linked one or more faces to a performer. Published as an EntityEvent for the performer, with a
    // Dictionary<string,object?> { faceIds } payload of the faces now linked to it, so a face provider can
    // fold them into the performer's existing faces. Appended last because the numeric values are public.
    PerformerFacesLinked
}

public record CoveEvent(EventType Type, object? Data = null);

public record EntityEvent(EventType Type, string EntityType, int EntityId, object? Entity = null) : CoveEvent(Type, Entity);

public record JobEvent(EventType Type, string JobId, string Description, double Progress, string? SubTask = null) : CoveEvent(Type);

public interface IEventBus
{
    void Publish(CoveEvent evt);
    IDisposable Subscribe(Action<CoveEvent> handler);
    IDisposable Subscribe(EventType type, Action<CoveEvent> handler);
    IDisposable Subscribe<T>(Action<T> handler) where T : CoveEvent;
}

public class EventBus : IEventBus
{
    private readonly List<Subscription> _subscriptions = [];
    private readonly Lock _lock = new();

    public void Publish(CoveEvent evt)
    {
        List<Subscription> subs;
        lock (_lock) { subs = [.. _subscriptions]; }

        foreach (var sub in subs)
        {
            if (sub.Type == null || sub.Type == evt.Type)
            {
                try { sub.Handler(evt); }
                catch { /* Don't let subscriber errors crash publisher */ }
            }
        }
    }

    public IDisposable Subscribe(Action<CoveEvent> handler)
    {
        var sub = new Subscription(null, handler);
        lock (_lock) { _subscriptions.Add(sub); }
        return new Unsubscriber(() => { lock (_lock) { _subscriptions.Remove(sub); } });
    }

    public IDisposable Subscribe(EventType type, Action<CoveEvent> handler)
    {
        var sub = new Subscription(type, handler);
        lock (_lock) { _subscriptions.Add(sub); }
        return new Unsubscriber(() => { lock (_lock) { _subscriptions.Remove(sub); } });
    }

    public IDisposable Subscribe<T>(Action<T> handler) where T : CoveEvent
    {
        var sub = new Subscription(null, evt => { if (evt is T typed) handler(typed); });
        lock (_lock) { _subscriptions.Add(sub); }
        return new Unsubscriber(() => { lock (_lock) { _subscriptions.Remove(sub); } });
    }

    private record Subscription(EventType? Type, Action<CoveEvent> Handler);

    private class Unsubscriber(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}

