using System;
using System.Collections.Generic;

namespace SharpPortico.Proxy;

/// <summary>
/// Validates client keys presented by gRPC callers. Keys are ULID-shaped (26 chars, Crockford
/// base32) so a key's issuance time is derivable. Backed by a configurable allowed-keys list.
/// </summary>
public interface IClientKeyValidator
{
    /// <summary>Returns true when the presented key is valid.</summary>
    bool IsValid(string? key);

    /// <summary>Optional display name/issuer hint for the key (for audit logging).</summary>
    string? Describe(string key);
}

/// <summary>
/// Validates ULID-shaped client keys against an allowed list. The list is supplied by the
/// host (config, Key Vault, DB) — never hardcoded. Accepts a custom <c>ulidFactory</c> hook so
/// the host can integrate Posseth.UlidFactory or any other ULID implementation.
/// </summary>
public sealed class UlidClientKeyValidator : IClientKeyValidator
{
    private readonly HashSet<string> _allowedKeys;
    private readonly Func<string?, bool>? _customValidate;

    public UlidClientKeyValidator(IEnumerable<string> allowedKeys, Func<string?, bool>? customValidate = null)
    {
        _allowedKeys = allowedKeys is null ? new HashSet<string>(StringComparer.Ordinal) : new HashSet<string>(allowedKeys, StringComparer.Ordinal);
        _customValidate = customValidate;
    }

    public bool IsValid(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        if (_customValidate is not null) return _customValidate(key);
        if (!IsUlidShape(key)) return false;
        return _allowedKeys.Contains(key);
    }

    public string? Describe(string key)
    {
        // Try to derive the issuance timestamp from the ULID prefix (first 10 chars).
        if (key is { Length: >= 10 } && TryReadTimestamp(key.AsSpan(0, 10), out var ts))
        {
            return $"ulid:{ts:yyyy-MM-ddTHH:mm:ssZ}";
        }
        return null;
    }

    /// <summary>The alphabet a ULID is written in: base32 without I, L, O and U.</summary>
    private const string CrockfordAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    internal static bool IsUlidShape(string value)
    {
        // ULID = 26 characters from Crockford's base32 alphabet + a 48-bit millisecond
        // timestamp prefix. Structural check only; the allowed-list enforces authority.
        if (value.Length != 26) return false;

        // A span, so the loop is the compiler's index-based pattern over characters rather than a LINQ query over
        // IEnumerable<char> - which would allocate the string's enumerator on a path that runs once per call.
        foreach (var c in value.AsSpan())
        {
            if (DecodeBase32(c) < 0) return false;
        }
        return true;
    }

    private static bool TryReadTimestamp(ReadOnlySpan<char> prefix, out DateTime timestamp)
    {
        // Decode the first 10 base32 chars into the 48-bit millisecond timestamp a ULID starts with.
        // Two of the 50 bits are padding: 10 chars carry 48 bits of time, so the decoded value *is* the
        // millisecond count - shifting it would divide the instant by 256 and land in 1970.
        timestamp = default;
        ulong value = 0;
        foreach (var c in prefix)
        {
            var digit = DecodeBase32(c);
            if (digit < 0) return false;
            value = (value << 5) | (uint)digit;
        }
        var millis = (long)value;
        if (millis < 0) return false;
        timestamp = DateTime.UnixEpoch.AddMilliseconds(millis);
        return true;
    }

    private static int DecodeBase32(char c)
    {
        if (c is >= 'a' and <= 'z') c = (char)(c - ('a' - 'A'));

        // The alphabet is Crockford's, which omits I, L, O and U - so a letter's value is its position in
        // that alphabet, not its distance from 'A'. Subtracting 'A' compresses the gaps and shifts every
        // letter after I by one, which decoded a 2016 timestamp as September of the same year.
        // IndexOf(char) is the ordinal overload: a scan with no comparer to call per character. The alphabet
        // stays in one place so the shape check and the timestamp reader cannot disagree about it - they used
        // to normalize and look up separately, and only one of the two got the Crockford gaps right.
        return CrockfordAlphabet.IndexOf(c);
    }
}