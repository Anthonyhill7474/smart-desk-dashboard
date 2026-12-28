using SmartDeskDashboard.Api.Hardware;

internal sealed record HardwareEventHistory(long Revision, IReadOnlyList<HardwareEvent> Events);

internal sealed class HardwareEventDispatcher(int historyCapacity, GlobalNavigationControls navigationControls)
{
    private readonly Lock historyLock = new();
    private readonly Queue<HardwareEvent> history = new();
    private long historyRevision;

    public event Action<HardwareEvent>? EventDispatched;

    public void Dispatch(HardwareEvent hardwareEvent)
    {
        navigationControls.Handle(hardwareEvent);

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
