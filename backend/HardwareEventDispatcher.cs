using SmartDeskDashboard.Api.Hardware;
using SmartDeskDashboard.Api;

internal sealed record HardwareEventHistory(long Revision, IReadOnlyList<HardwareEvent> Events);

internal sealed class HardwareEventDispatcher(
    int historyCapacity, GlobalNavigationControls navigationControls, PageControls? pageControls = null)
{
    private readonly Lock historyLock = new();
    private readonly Queue<HardwareEvent> history = new();
    private long historyRevision;

    public event Action<HardwareEvent>? EventDispatched;

    public bool Dispatch(HardwareEvent hardwareEvent)
    {
        navigationControls.Handle(hardwareEvent);
        var handledByPage = pageControls?.Handle(hardwareEvent) ?? false;

        if (historyCapacity > 0)
        {
            lock (historyLock)
            {
                if (history.Count == historyCapacity)
                    history.Dequeue();

                history.Enqueue(hardwareEvent);
                historyRevision++;
            }
        }

        EventDispatched?.Invoke(hardwareEvent);
        return handledByPage;
    }

    public IReadOnlyList<HardwareEvent> GetRecentEvents() => GetHistory().Events;

    public HardwareEventHistory GetHistory()
    {
        lock (historyLock)
        {
            return new(historyRevision, history.ToArray());
        }
    }
}
