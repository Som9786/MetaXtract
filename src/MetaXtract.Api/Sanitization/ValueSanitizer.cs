using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MetaXtract.Api.Configuration;

namespace MetaXtract.Api.Sanitization;

/// <summary>
/// Turns raw database values into JSON-safe, sanitized values: keyed-hash masking for sensitive
/// columns and pattern-based redaction of PII/secrets found inside free text.
/// </summary>
public sealed partial class ValueSanitizer
{
    private readonly byte[] _key;
    private readonly bool _scrub;

    public ValueSanitizer(IOptions<SanitizationOptions> options, ILogger<ValueSanitizer> logger)
    {
        _scrub = options.Value.ScrubFreeText;
        if (string.IsNullOrWhiteSpace(options.Value.MaskingKey))
        {
            _key = RandomNumberGenerator.GetBytes(32);
            StableTokens = false;
            logger.LogWarning("Sanitization:MaskingKey is not configured; mask tokens use a random per-process key and will differ between runs");
        }
        else
        {
            _key = Encoding.UTF8.GetBytes(options.Value.MaskingKey);
            StableTokens = true;
        }
    }

    public bool StableTokens { get; }
    public bool ScrubEnabled => _scrub;

    public const string MaskFormat = "[MASKED:<Category>:<hmac>]";

    /// <summary>
    /// Deterministic token: equal inputs give equal tokens (so cardinality and joins stay analysable),
    /// but the original value cannot be recovered without the secret key.
    /// </summary>
    public string Mask(SensitivityCategory category, object value)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().ToUpperInvariant() ?? "";
        var hash = HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(text));
        return $"[MASKED:{category}:{Convert.ToHexString(hash, 0, 5).ToLowerInvariant()}]";
    }

    /// <summary>Redacts embedded PII and secrets. Returns the number of redactions made.</summary>
    public string Scrub(string text, out int redactions)
    {
        redactions = 0;
        if (!_scrub || text.Length < 6)
            return text;

        var count = 0;
        string Replace(Regex regex, string input, string label, Func<Match, bool>? predicate = null) =>
            regex.Replace(input, m =>
            {
                if (predicate is not null && !predicate(m)) return m.Value;
                count++;
                return label;
            });

        var result = Replace(JwtRegex(), text, "[REDACTED:Token]");
        result = SecretAssignmentRegex().Replace(result, m => { count++; return $"{m.Groups[1].Value}=[REDACTED:Secret]"; });
        result = Replace(EmailRegex(), result, "[REDACTED:Email]");
        result = Replace(CardRegex(), result, "[REDACTED:CardNumber]", m => PassesLuhn(m.Value));
        result = Replace(SsnRegex(), result, "[REDACTED:NationalId]");
        result = Replace(PhoneRegex(), result, "[REDACTED:Phone]", m => IsLikelyPhone(m.Value));
        result = Replace(IpRegex(), result, "[REDACTED:IpAddress]");

        redactions = count;
        return result;
    }

    /// <summary>Converts provider values to JSON-serializable primitives.</summary>
    public static object? Normalize(object? value) => value switch
    {
        null or DBNull => null,
        string or bool or Guid => value,
        byte or sbyte or short or ushort or int or uint or long or ulong or decimal => value,
        double d => double.IsFinite(d) ? d : d.ToString(CultureInfo.InvariantCulture),
        float f => float.IsFinite(f) ? f : f.ToString(CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString(dt.Kind == DateTimeKind.Utc ? "yyyy-MM-ddTHH:mm:ss.FFFFFFFZ" : "yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("o", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        TimeSpan ts => ts.ToString("c", CultureInfo.InvariantCulture),
        byte[] bytes => $"[BINARY:{bytes.Length} bytes]",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)
    };

    private static bool PassesLuhn(string candidate)
    {
        var digits = candidate.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19) return false;
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1) { d *= 2; if (d > 9) d -= 9; }
            sum += d;
        }
        return sum % 10 == 0;
    }

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}")]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"(?i)\b(password|pwd|passwd|secret|api[_-]?key|access[_-]?token|token)\s*[=:]\s*[^\s;,""']+")]
    private static partial Regex SecretAssignmentRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?<!\d)(?:\d[ -]?){12,18}\d(?!\d)")]
    private static partial Regex CardRegex();

    [GeneratedRegex(@"(?<!\d)\d{3}-\d{2}-\d{4}(?!\d)")]
    private static partial Regex SsnRegex();

    // Candidate phone numbers; IsLikelyPhone filters out plain numeric codes and dates.
    [GeneratedRegex(@"(?<![\w+])\+?\(?\d[\d\s().\-]{7,20}\d(?![\w])")]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}|\d{1,2}[./-]\d{1,2}[./-]\d{2,4}")]
    private static partial Regex DateLikeRegex();

    /// <summary>10–15 digits, written with a leading '+' or with separators, and not a date.</summary>
    private static bool IsLikelyPhone(string candidate)
    {
        var digits = candidate.Count(char.IsDigit);
        if (digits is < 10 or > 15 || DateLikeRegex().IsMatch(candidate))
            return false;
        return candidate.StartsWith('+') || candidate.Any(ch => ch is ' ' or '-' or '.' or '(' or ')');
    }

    [GeneratedRegex(@"(?<![\d.])(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)(?![\d.])")]
    private static partial Regex IpRegex();
}
