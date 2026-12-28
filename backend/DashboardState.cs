using SmartDeskDashboard.Api.Hardware;

internal sealed record DashboardSnapshot(
    string ActivePageId, bool IsHardwareAvailable, long Revision, long ControlRevision = 0);

internal sealed class DashboardState(DashboardNavigation navigation, HardwareEventDispatcher dispatcher)
{
    private readonly Lock gate = new();
    private bool isHardwareAvailable;
    private long revision;
    private long controlRevision;

    public HardwareEventHistory GetHardwareHistory() => dispatcher.GetHistory();

    public DashboardSnapshot GetSnapshot()
    {
        lock (gate)
            return Snapshot(navigation.GetSnapshot().ActivePageId);
    }

    public (NavigationSnapshot? Navigation, DashboardSnapshot? Update) SelectPage(string? pageId)
    {
        lock (gate)
        {
            var previousPage = navigation.GetSnapshot().ActivePageId;
            var selection = navigation.SelectPage(pageId);
            if (selection is null || selection.ActivePageId == previousPage)
                return (selection, null);

            revision++;
            return (selection, Snapshot(selection.ActivePageId));
        }
    }

    public (DashboardSnapshot Snapshot, bool Changed) Dispatch(HardwareEvent input)
    {
        lock (gate)
        {
            var previous = Snapshot(navigation.GetSnapshot().ActivePageId);
            var handledByPage = dispatcher.Dispatch(input);
            if (handledByPage)
                controlRevision++;
            if (input is HardwareAvailabilityChanged availability)
                isHardwareAvailable = availability.IsAvailable;

            var activePageId = navigation.GetSnapshot().ActivePageId;
            var changed = handledByPage || activePageId != previous.ActivePageId ||
                isHardwareAvailable != previous.IsHardwareAvailable;
            if (changed)
                revision++;

            return (Snapshot(activePageId), changed);
        }
    }

    private DashboardSnapshot Snapshot(string activePageId) =>
        new(activePageId, isHardwareAvailable, revision, controlRevision);
}
