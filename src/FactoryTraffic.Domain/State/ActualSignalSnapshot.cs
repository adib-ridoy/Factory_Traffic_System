namespace FactoryTraffic.Domain.State;

public sealed class ActualSignalSnapshot
{
    private ActualSignalSnapshot(bool isKnown, SignalPlan? signals)
    {
        IsKnown = isKnown;
        Signals = signals;
    }

    public bool IsKnown { get; }
    public SignalPlan? Signals { get; }

    public static ActualSignalSnapshot Unknown { get; } = new(false, null);

    public static ActualSignalSnapshot Known(SignalPlan signals)
    {
        ArgumentNullException.ThrowIfNull(signals);
        return new ActualSignalSnapshot(true, signals);
    }
}
