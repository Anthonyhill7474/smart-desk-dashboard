using System.Text.Json.Serialization;
using SmartDeskDashboard.Api.Hardware;

[JsonConverter(typeof(JsonStringEnumConverter<NavigationAction>))]
internal enum NavigationAction
{
    Home,
    Previous,
    Next
}

internal sealed record GlobalNavigationMapping(ButtonId Button, NavigationAction Action);

internal sealed class GlobalNavigationControls(DashboardNavigation navigation)
{
    public IReadOnlyList<GlobalNavigationMapping> Mappings { get; } = Array.AsReadOnly<GlobalNavigationMapping>(
    [
        new(ButtonId.Button1, NavigationAction.Home),
        new(ButtonId.Button2, NavigationAction.Next),
        new(ButtonId.Button3, NavigationAction.Previous)
    ]);

    public void Handle(HardwareEvent hardwareEvent)
    {
        if (hardwareEvent is not ButtonEvent { Edge: InputEdge.Pressed } button)
            return;

        var mapping = Mappings.FirstOrDefault(mapping => mapping.Button == button.Button);
        switch (mapping?.Action)
        {
            case NavigationAction.Home:
                navigation.GoHome();
                break;
            case NavigationAction.Previous:
                navigation.GoPrevious();
                break;
            case NavigationAction.Next:
                navigation.GoNext();
                break;
        }
    }
}
