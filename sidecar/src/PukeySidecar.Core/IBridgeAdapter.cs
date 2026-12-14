namespace PukeySidecar.Core;

public sealed record BridgeDispatch(ChoiceKey Key, PlayerId Actor, int Slot);

public interface IBridgeAdapter
{
    int CallCount { get; }
    void ExecuteGlassSelection(ChoiceKey key, PlayerId actor, int slot);
}

public sealed class SimulatedBridge : IBridgeAdapter
{
    private readonly List<BridgeDispatch> _dispatches = new();

    public int CallCount => _dispatches.Count;
    public IReadOnlyList<BridgeDispatch> Dispatches => _dispatches;
    public BridgeDispatch? PendingDispatch { get; private set; }

    public void ExecuteGlassSelection(ChoiceKey key, PlayerId actor, int slot)
    {
        var dispatch = new BridgeDispatch(key, actor, slot);
        _dispatches.Add(dispatch);
        PendingDispatch = dispatch;
    }

    public BridgeDispatch ConfirmPending()
    {
        if (PendingDispatch is null)
            throw new InvalidOperationException("No pending bridge dispatch to confirm.");

        var confirmed = PendingDispatch;
        PendingDispatch = null;
        return confirmed;
    }

    public BridgeDispatch DropPendingResponse()
    {
        if (PendingDispatch is null)
            throw new InvalidOperationException("No pending bridge dispatch to drop.");

        var dropped = PendingDispatch;
        PendingDispatch = null;
        return dropped;
    }
}
