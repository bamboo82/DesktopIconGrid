namespace DesktopIconGrid.Core.Sync.Direct;

/// <summary>
/// One direct connection to another of the owner's PCs (0.19.0 plan 44): a WebRTC data channel and nothing else. The
/// engine stays behind this door: Core and the rest of the app know only this interface, so the rules about what is
/// accepted (the signal messages, the hello, the file protocol) are tested here on Linux without it, and one class in
/// the app speaks to the engine. Offers and answers are whole: every candidate gathered before the text is returned, so
/// one file each way through the sync place sets the connection up.
/// </summary>
/// <remarks>The events come on the engine's threads, never on the dispatcher's; a handler must not block.</remarks>
public interface IPeerLink : IDisposable
{
    /// <summary>
    /// The offerer's side: makes the data channel and returns the offer's SDP with every candidate gathered (gathering
    /// waited for at most <see cref="PeerLinkOptions.GatherTimeout"/>).
    /// </summary>
    Task<string> OfferAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The answerer's side: takes the offer's SDP and returns the answer's, gathered as an offer is. Throws
    /// <see cref="PeerLinkException"/> when the engine refuses the offer.
    /// </summary>
    Task<string> AnswerAsync(string offerSdp, CancellationToken cancellationToken);

    /// <summary>The offerer takes the answer's SDP. Throws <see cref="PeerLinkException"/> when the engine refuses it.</summary>
    void TakeAnswer(string answerSdp);

    /// <summary>The channel is open: both ends' certificates matched the fingerprints their SDP carried.</summary>
    bool IsOpen { get; }

    /// <summary>Bytes handed to <see cref="Send(byte[], int, int)"/> or <see cref="Send(string)"/> and not yet sent.</summary>
    long BufferedAmount { get; }

    /// <summary>Sends a text message (the JSON messages); nothing when the channel is not open.</summary>
    void Send(string text);

    /// <summary>Sends a binary message (a file's bytes); nothing when the channel is not open.</summary>
    void Send(byte[] data, int offset, int count);

    /// <summary>Closes the connection; <see cref="Closed"/> follows once.</summary>
    void Close();

    /// <summary>The channel opened.</summary>
    event EventHandler? Opened;

    /// <summary>The connection closed, failed, or never opened after an answer was taken; raised at most once.</summary>
    event EventHandler? Closed;

    /// <summary>A message arrived on the channel.</summary>
    event EventHandler<PeerMessage>? MessageReceived;

    /// <summary>
    /// A step of the connection, for the log (0.19.0 plan 47 L4): gathering, checking, connected, why it ended. A
    /// <see cref="PeerLinkStepKind.Failed"/> or <see cref="PeerLinkStepKind.ClosedThere"/> comes before <see cref="Closed"/>;
    /// a close asked for here has neither.
    /// </summary>
    event EventHandler<PeerLinkStep>? StepTaken;
}

/// <summary>A message on the channel: text (<see cref="Text"/>) or bytes (<see cref="Bytes"/>), never both.</summary>
public sealed record PeerMessage(string? Text, byte[]? Bytes)
{
    public static PeerMessage OfText(string text) => new(text, null);

    public static PeerMessage OfBytes(byte[] bytes) => new(null, bytes);
}

/// <summary>How a link is made: the STUN server (<c>host:port</c>, or none: then only the same network connects) and how long gathering may take.</summary>
public sealed record PeerLinkOptions(string? StunServer)
{
    /// <summary>The plan's 5 s: an offer or answer goes out with what was gathered by then.</summary>
    public TimeSpan GatherTimeout { get; init; } = TimeSpan.FromSeconds(5);
}

/// <summary>The engine refused an offer or an answer.</summary>
public sealed class PeerLinkException(string message) : Exception(message);
