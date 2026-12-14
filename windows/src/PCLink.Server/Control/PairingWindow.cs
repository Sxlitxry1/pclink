using System.Security.Cryptography;
using System.Text;

namespace PCLink.Server.Control;

/// <summary>
/// A short-lived 6-digit pairing code, opened from the tray. Closes on success,
/// on expiry, or after too many wrong attempts.
/// </summary>
public sealed class PairingWindow(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    public const int MaxAttempts = 5;

    private readonly Lock _lock = new();
    private string? _code;
    private DateTimeOffset _expires;
    private int _attemptsLeft;

    public string Open()
    {
        lock (_lock)
        {
            _code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            _expires = time.GetUtcNow() + Lifetime;
            _attemptsLeft = MaxAttempts;
            return _code;
        }
    }

    public void Close()
    {
        lock (_lock) _code = null;
    }

    /// <summary>True once for the correct code. Every call, right or wrong, uses up an attempt.</summary>
    public bool TryConsume(string code)
    {
        lock (_lock)
        {
            if (_code is null) return false;
            if (time.GetUtcNow() >= _expires)
            {
                _code = null;
                return false;
            }

            _attemptsLeft--;
            var match = CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(_code), Encoding.ASCII.GetBytes(code));
            if (match || _attemptsLeft <= 0) _code = null;
            return match;
        }
    }
}
