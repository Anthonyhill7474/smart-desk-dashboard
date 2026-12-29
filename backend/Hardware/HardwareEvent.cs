namespace SmartDeskDashboard.Api.Hardware;

internal abstract record HardwareEvent;

internal sealed record ButtonEvent(ButtonId Button, InputEdge Edge) : HardwareEvent;

internal sealed record EncoderButtonEvent(InputEdge Edge) : HardwareEvent;

// Each event represents one logical encoder step.
internal sealed record EncoderRotationEvent(EncoderDirection Direction) : HardwareEvent;

internal sealed record HardwareAvailabilityChanged(bool IsAvailable) : HardwareEvent;

internal enum ButtonId
{
    Button1 = 1,
    Button2 = 2,
    Button3 = 3,
    Button4 = 4,
    Button5 = 5
}

internal enum InputEdge
{
    Pressed,
    Released
}

internal enum EncoderDirection
{
    Clockwise,
    CounterClockwise
}
