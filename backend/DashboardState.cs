using SmartDeskDashboard.Api;
using SmartDeskDashboard.Api.Hardware;

internal sealed record DashboardSnapshot(
    string ActivePageId, bool IsHardwareAvailable, long Revision, long ControlRevision = 0, long PlaybackRevision = 0,
    long CalendarScrollSteps = 0, WeatherSectionRequest? WeatherSectionRequest = null);

internal sealed class DashboardState(DashboardNavigation navigation, HardwareEventDispatcher dispatcher)
{
    private readonly Lock gate = new();
    private bool isHardwareAvailable;
    private long revision;
    private long controlRevision;
    private long playbackRevision;

    public HardwareEventHistory GetHardwareHistory() => dispatcher.GetHistory();

    public void MarkPlaybackChanged()
    {
        lock (gate)
        {
            playbackRevision++;
            revision++;
        }
    }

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

    public ValueTask<(DashboardSnapshot Snapshot, bool Changed)> DispatchAsync(
        HardwareEvent input, CancellationToken token = default)
    {
        ValueTask<bool> dispatch;
        lock (gate)
        {
            var previous = Snapshot(navigation.GetSnapshot().ActivePageId);
            dispatch = dispatcher.DispatchAsync(input, token);
            if (dispatch.IsCompletedSuccessfully)
                return ValueTask.FromResult(CompleteDispatch(input, previous, dispatch.Result));
        }

        return CompletePendingDispatchAsync(input, dispatch);
    }

    private async ValueTask<(DashboardSnapshot Snapshot, bool Changed)> CompletePendingDispatchAsync(
        HardwareEvent input, ValueTask<bool> dispatch)
    {
        var handledByPage = await dispatch;
        lock (gate)
        {
            // Touch navigation can change the active page while a playback command is in flight.
            return CompleteDispatch(input, Snapshot(navigation.GetSnapshot().ActivePageId), handledByPage);
        }
    }

    private (DashboardSnapshot Snapshot, bool Changed) CompleteDispatch(
        HardwareEvent input, DashboardSnapshot previous, bool handledByPage)
    {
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

    private DashboardSnapshot Snapshot(string activePageId) =>
        new(activePageId, isHardwareAvailable, revision, controlRevision, playbackRevision,
            dispatcher.CalendarScrollSteps, dispatcher.WeatherSectionRequest);
}
