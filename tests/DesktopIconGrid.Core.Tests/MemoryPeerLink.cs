using DesktopIconGrid.Core.Sync.Direct;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// Two ends of a connection in memory (0.19.0 plan 44): what one sends the other receives at once, in order, on the
/// sender's thread. <see cref="Open"/> opens both; a close at either end closes both. No engine, no network.
/// </summary>
internal sealed class MemoryPeerLink : IPeerLink
{
    private readonly object _lock = new();
    private MemoryPeerLink? _other;
    private bool _open;
    private bool _closed;

    public static (MemoryPeerLink A, MemoryPeerLink B) Pair()
    {
        var a = new MemoryPeerLink();
        var b = new MemoryPeerLink();
        a._other = b;
        b._other = a;
        return (a, b);
    }

    /// <summary>Everything this end sent, in order.</summary>
    public List<PeerMessage> Sent { get; } = [];

    /// <summary>A copy of <see cref="Sent"/> taken under the lock, for a test that reads while another thread sends.</summary>
    public List<PeerMessage> SentNow()
    {
        lock (_lock)
        {
            return [.. Sent];
        }
    }

    /// <summary>What <see cref="BufferedAmount"/> says; a test sets it to make a sender hold back.</summary>
    public long Buffered { get; set; }

    public bool IsOpen
    {
        get
        {
            lock (_lock)
            {
                return _open && !_closed;
            }
        }
    }

    public long BufferedAmount => Buffered;

    public event EventHandler? Opened;

    public event EventHandler? Closed;

    public event EventHandler<PeerMessage>? MessageReceived;

    public event EventHandler<PeerLinkStep>? StepTaken;

    /// <summary>A step as the engine would report it (plan 47 L4).</summary>
    public void Take(PeerLinkStep step) => StepTaken?.Invoke(this, step);

    /// <summary>Both ends open.</summary>
    public void Open()
    {
        var first = MarkOpen();
        var second = _other!.MarkOpen();
        if (first)
        {
            Opened?.Invoke(this, EventArgs.Empty);
        }

        if (second)
        {
            _other.Opened?.Invoke(_other, EventArgs.Empty);
        }
    }

    public Task<string> OfferAsync(CancellationToken cancellationToken) => Task.FromResult("offer");

    public Task<string> AnswerAsync(string offerSdp, CancellationToken cancellationToken) => Task.FromResult("answer");

    public void TakeAnswer(string answerSdp)
    {
    }

    public void Send(string text) => Deliver(PeerMessage.OfText(text));

    public void Send(byte[] data, int offset, int count) => Deliver(PeerMessage.OfBytes(data.AsSpan(offset, count).ToArray()));

    /// <summary>A message arrives at this end as if the other had sent it.</summary>
    public void Receive(PeerMessage message)
    {
        if (IsOpen)
        {
            MessageReceived?.Invoke(this, message);
        }
    }

    public void Close()
    {
        if (CloseThis())
        {
            _other?.ClosedByTheOther();
        }
    }

    /// <summary>The network path is lost: each end says it failed, then closes (plan 47 L5).</summary>
    public void Fail()
    {
        foreach (var end in new[] { this, _other })
        {
            if (end is not null && !end.IsClosedNow)
            {
                end.StepTaken?.Invoke(end, new PeerLinkStep(PeerLinkStepKind.Failed));
                end.CloseThis();
            }
        }
    }

    private bool IsClosedNow
    {
        get
        {
            lock (_lock)
            {
                return _closed;
            }
        }
    }

    /// <summary>The other end closed: this one says so, then closes.</summary>
    private void ClosedByTheOther()
    {
        if (!IsClosedNow)
        {
            StepTaken?.Invoke(this, new PeerLinkStep(PeerLinkStepKind.ClosedThere));
            CloseThis();
        }
    }

    public void Dispose() => Close();

    private void Deliver(PeerMessage message)
    {
        if (!IsOpen)
        {
            return;
        }

        lock (_lock)
        {
            Sent.Add(message);
        }

        _other!.Receive(message);
    }

    /// <summary>Both ends are open before either says so, as a channel is open at both ends when its open is told.</summary>
    private bool MarkOpen()
    {
        lock (_lock)
        {
            if (_open || _closed)
            {
                return false;
            }

            _open = true;
            return true;
        }
    }

    private bool CloseThis()
    {
        lock (_lock)
        {
            if (_closed)
            {
                return false;
            }

            _closed = true;
        }

        Closed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
