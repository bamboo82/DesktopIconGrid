using System.Security.Cryptography;
using System.Text;

namespace RemoteSpike;

public enum CodeAnswer
{
    Right,
    Wrong,

    /// <summary>Too many wrong ones: the program takes no phone any more until it is started again.</summary>
    Shut,
}

/// <summary>
/// The six digits the console shows, which a phone must type before anything from it is taken. Five wrong ones make a new
/// number; after <see cref="MostNumbers"/> numbers nothing is taken any more. A right one is used up: the next phone, or
/// the same one connecting again, types a new one.
/// </summary>
public sealed class PairCode(Action<string> show)
{
    public const int TriesEach = 5;
    public const int MostNumbers = 3;

    private readonly object _lock = new();
    private string _code = string.Empty;
    private int _wrong;
    private int _spoiled;

    public void Next()
    {
        string code;
        lock (_lock)
        {
            code = _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("000000", System.Globalization.CultureInfo.InvariantCulture);
            _wrong = 0;
        }

        show(code);
    }

    public CodeAnswer Try(string? typed)
    {
        lock (_lock)
        {
            if (_spoiled >= MostNumbers || _code.Length == 0)
            {
                return CodeAnswer.Shut;
            }

            if (typed is { Length: 6 } && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(typed), Encoding.UTF8.GetBytes(_code)))
            {
                _code = string.Empty;
                _spoiled = 0;
                return CodeAnswer.Right;
            }

            if (++_wrong < TriesEach)
            {
                return CodeAnswer.Wrong;
            }

            _code = string.Empty;
            if (++_spoiled >= MostNumbers)
            {
                return CodeAnswer.Shut;
            }
        }

        Next();
        return CodeAnswer.Wrong;
    }
}
