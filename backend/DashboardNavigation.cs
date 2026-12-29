internal sealed record DashboardPage(string Id, string Label);

internal sealed record NavigationSnapshot(string ActivePageId, IReadOnlyList<DashboardPage> Pages);

internal sealed class DashboardNavigation
{
    private static readonly IReadOnlyList<DashboardPage> Pages = Array.AsReadOnly<DashboardPage>(
    [
        new("home", "Home"),
        new("spotify", "Spotify"),
        new("calendar", "Calendar"),
        new("weather", "Weather"),
        new("productivity", "Productivity"),
        new("fitness", "Fitness"),
        new("investments", "Investments"),
        new("device-settings", "Device Settings")
    ]);

    private readonly Lock gate = new();
    private int activeIndex;

    public NavigationSnapshot GetSnapshot()
    {
        lock (gate)
        {
            return Snapshot();
        }
    }

    public NavigationSnapshot? SelectPage(string? pageId)
    {
        lock (gate)
        {
            for (var index = 0; index < Pages.Count; index++)
            {
                if (Pages[index].Id == pageId)
                {
                    return SelectIndex(index);
                }
            }

            return null;
        }
    }

    public NavigationSnapshot GoHome()
    {
        lock (gate)
        {
            return SelectIndex(0);
        }
    }

    public NavigationSnapshot GoPrevious() => Move(-1);

    public NavigationSnapshot GoNext() => Move(1);

    private NavigationSnapshot Move(int offset)
    {
        lock (gate)
        {
            return SelectIndex((activeIndex + offset + Pages.Count) % Pages.Count);
        }
    }

    private NavigationSnapshot SelectIndex(int index)
    {
        activeIndex = index;
        return Snapshot();
    }

    private NavigationSnapshot Snapshot() => new(Pages[activeIndex].Id, Pages);
}
