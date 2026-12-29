using SmartDeskDashboard.Api.Hardware;

namespace SmartDeskDashboard.Api;

internal sealed record WeatherSectionRequest(string Section, long Revision);

internal sealed class PageControls(
    DashboardNavigation navigation, GlobalNavigationControls globalControls, Playback playback, FocusTimer timer)
{
    private readonly Playback playbackService = playback;
    private long calendarScrollSteps;

    public long CalendarScrollSteps => Interlocked.Read(ref calendarScrollSteps);
    public WeatherSectionRequest? WeatherSectionRequest { get; private set; }

    private void RequestWeatherSection(string section) =>
        WeatherSectionRequest = new(section, (WeatherSectionRequest?.Revision ?? 0) + 1);

    private sealed record Mapping(
        HardwareEvent Input, string Action, Func<PageControls, CancellationToken, ValueTask> Apply)
    {
        public Mapping(HardwareEvent input, string action, PlaybackCommand command)
            : this(input, action, async (controls, token) => { await controls.playbackService.ExecuteAsync(command, token); })
        {
        }

        public Mapping(HardwareEvent input, string action, Action apply)
            : this(input, action, _ => apply())
        {
        }

        public Mapping(HardwareEvent input, string action, Action<PageControls> apply)
            : this(input, action, (controls, _) =>
            {
                apply(controls);
                return ValueTask.CompletedTask;
            })
        {
        }
    }

    private readonly IReadOnlyDictionary<string, Mapping[]> mappings = new Dictionary<string, Mapping[]>
    {
        ["spotify"] =
        [
            new(new ButtonEvent(ButtonId.Button4, InputEdge.Pressed), "Previous track", new PlaybackCommand(PlaybackAction.Previous)),
            new(new ButtonEvent(ButtonId.Button5, InputEdge.Pressed), "Next track", new PlaybackCommand(PlaybackAction.Next)),
            new(new EncoderRotationEvent(EncoderDirection.Clockwise), "Raise volume", new PlaybackCommand(PlaybackAction.AdjustVolume, 5)),
            new(new EncoderRotationEvent(EncoderDirection.CounterClockwise), "Lower volume", new PlaybackCommand(PlaybackAction.AdjustVolume, -5)),
            new(new EncoderButtonEvent(InputEdge.Pressed), "Play / pause", new PlaybackCommand(PlaybackAction.Toggle))
        ],
        ["calendar"] =
        [
            new(new EncoderRotationEvent(EncoderDirection.Clockwise), "Scroll calendar down",
                controls => Interlocked.Increment(ref controls.calendarScrollSteps)),
            new(new EncoderRotationEvent(EncoderDirection.CounterClockwise), "Scroll calendar up",
                controls => Interlocked.Decrement(ref controls.calendarScrollSteps))
        ],
        ["weather"] =
        [
            new(new EncoderRotationEvent(EncoderDirection.Clockwise), "Show week forecast",
                controls => controls.RequestWeatherSection("week")),
            new(new EncoderRotationEvent(EncoderDirection.CounterClockwise), "Show today's forecast",
                controls => controls.RequestWeatherSection("today"))
        ],
        ["productivity"] =
        [
            new(new EncoderRotationEvent(EncoderDirection.Clockwise), "Add one minute", () => timer.AdjustDuration(60)),
            new(new EncoderRotationEvent(EncoderDirection.CounterClockwise), "Subtract one minute", () => timer.AdjustDuration(-60)),
            new(new EncoderButtonEvent(InputEdge.Pressed), "Start / pause / resume", () => timer.Apply(FocusTimerAction.Toggle))
        ]
    };

    public async ValueTask<bool> HandleAsync(HardwareEvent input, CancellationToken token)
    {
        var mapping = ActiveMappings().FirstOrDefault(mapping => mapping.Input == input);
        if (mapping is null)
            return false;

        await mapping.Apply(this, token);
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
