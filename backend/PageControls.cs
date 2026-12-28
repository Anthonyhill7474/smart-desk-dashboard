using SmartDeskDashboard.Api.Hardware;

namespace SmartDeskDashboard.Api;

internal sealed class PageControls(
    DashboardNavigation navigation, GlobalNavigationControls globalControls, MockPlayback playback, FocusTimer timer)
{
    private sealed record Mapping(HardwareEvent Input, string Action, Action Apply);

    private readonly IReadOnlyDictionary<string, Mapping[]> mappings = new Dictionary<string, Mapping[]>
    {
        ["spotify"] =
        [
            new(new ButtonEvent(ButtonId.Button4, InputEdge.Pressed), "Previous track", () => playback.Previous()),
            new(new ButtonEvent(ButtonId.Button5, InputEdge.Pressed), "Next track", () => playback.Next()),
            new(new EncoderRotationEvent(EncoderDirection.Clockwise), "Raise volume", () => playback.AdjustVolume(5)),
            new(new EncoderRotationEvent(EncoderDirection.CounterClockwise), "Lower volume", () => playback.AdjustVolume(-5)),
            new(new EncoderButtonEvent(InputEdge.Pressed), "Play / pause", () => playback.Toggle())
        ],
        ["productivity"] =
        [
            new(new EncoderRotationEvent(EncoderDirection.Clockwise), "Add one minute", () => timer.AdjustDuration(60)),
            new(new EncoderRotationEvent(EncoderDirection.CounterClockwise), "Subtract one minute", () => timer.AdjustDuration(-60)),
            new(new EncoderButtonEvent(InputEdge.Pressed), "Start / pause / resume", () => timer.Apply(FocusTimerAction.Toggle))
        ]
    };

    public bool Handle(HardwareEvent input)
    {
        var mapping = ActiveMappings().FirstOrDefault(mapping => mapping.Input == input);
        if (mapping is null)
            return false;

        mapping.Apply();
        return true;
    }

    public object[] GetEffectiveMappings() =>
        globalControls.Mappings.Cast<object>().Concat(ActiveMappings().Select(Describe)).ToArray();

    private Mapping[] ActiveMappings() => mappings.GetValueOrDefault(navigation.GetSnapshot().ActivePageId) ?? [];

    private static object Describe(Mapping mapping) => mapping.Input switch
    {
        ButtonEvent button => new { button.Button, mapping.Action },
        EncoderRotationEvent rotation => new { encoder = rotation.Direction.ToString(), mapping.Action },
        EncoderButtonEvent => new { encoder = "Press", mapping.Action },
        _ => throw new InvalidOperationException("Unsupported page control.")
    };
}
