namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>What a connection did, in words of our own (0.19.0 plan 47 L4): the engine's events, without its types.</summary>
public enum PeerLinkStepKind
{
    /// <summary>Gathering this PC's addresses began.</summary>
    Gathering,

    /// <summary>Gathering ended (or its 5 s ran out): <see cref="PeerLinkStep.OnThisNetwork"/>, <see cref="PeerLinkStep.FromStun"/> and <see cref="PeerLinkStep.Relayed"/> say what came.</summary>
    Gathered,

    /// <summary>A STUN server was asked and gave no address by the end of gathering.</summary>
    StunNoAnswer,

    /// <summary>The address pairs began to be tried.</summary>
    Checking,

    /// <summary>A pair answered: <see cref="PeerLinkStep.Local"/> ↔ <see cref="PeerLinkStep.Remote"/>, <see cref="PeerLinkStep.SameNetwork"/>.</summary>
    Connected,

    /// <summary>The connection failed: the network path was lost or never found.</summary>
    Failed,

    /// <summary>The other PC closed the connection.</summary>
    ClosedThere,

    /// <summary>Debug: one address gathered (<see cref="PeerLinkStep.Text"/> its kind, <see cref="PeerLinkStep.Local"/> the address).</summary>
    Address,

    /// <summary>Debug: a state of the engine as it came (<see cref="PeerLinkStep.Text"/>).</summary>
    State,
}

/// <summary>
/// One step of a connection (0.19.0 plan 47 L4), raised by <see cref="IPeerLink.StepTaken"/>. Addresses are the chosen
/// pair's or a gathered one's, as text; nothing of the SDP, no fingerprint and no key material is ever in it.
/// </summary>
public sealed record PeerLinkStep(PeerLinkStepKind Kind)
{
    /// <summary>Addresses on this PC's own networks (host candidates).</summary>
    public int OnThisNetwork { get; init; }

    /// <summary>Addresses the STUN server saw this PC at (server- and peer-reflexive candidates).</summary>
    public int FromStun { get; init; }

    /// <summary>Addresses through a relay (TURN; none is set up, so 0).</summary>
    public int Relayed { get; init; }

    /// <summary>This PC's address of the chosen pair, or the gathered address.</summary>
    public string? Local { get; init; }

    /// <summary>The other PC's address of the chosen pair.</summary>
    public string? Remote { get; init; }

    /// <summary>Both ends of the chosen pair are addresses on their own networks: the same network, not across the internet.</summary>
    public bool SameNetwork { get; init; }

    /// <summary>A state's name or an address's kind, for the Debug lines.</summary>
    public string? Text { get; init; }
}
