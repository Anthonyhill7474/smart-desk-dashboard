using SmartDeskDashboard.Api.Hardware;

internal sealed class HardwareEventDispatcher(int historyCapacity)
{
    private readonly Lock historyLock = new();
    private readonly Queue<HardwareEvent> history = new();

    public event Action<HardwareEvent>? EventDispatched;

    public void Dispatch(HardwareEvent hardwareEvent)
    {
        if (historyCapacity > 0)
        {
            lock (historyLock)
            {
                if (history.Count == historyCapacity)
                    history.Dequeue();

                history.Enqueue(hardwareEvent);
            }
        }

        EventDispatched?.Invoke(hardwareEvent);
    }

    public IReadOnlyList<HardwareEvent> GetRecentEvents()
    {
        lock (historyLock)
        {
            return history.ToArray();
        }
    }
}
