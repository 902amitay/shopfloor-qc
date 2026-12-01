namespace ShopFloorQc.Storage;

/// <summary>
/// Severity of an alert, derived from the Western Electric rule that raised it. This mapping is a product choice
/// (rule 1, a point beyond 3 sigma, is High; rules 2-4 are Medium) and can become configurable later (#10).
/// </summary>
public static class AlertSeverity
{
    /// <summary>Rule 1 (a point beyond 3 sigma).</summary>
    public const string High = "High";

    /// <summary>Rules 2, 3 and 4.</summary>
    public const string Medium = "Medium";

    /// <summary>Map a rule number in 1-4 to a severity. Other values throw.</summary>
    public static string FromRule(int rule) => rule switch
    {
        1 => High,
        2 or 3 or 4 => Medium,
        _ => throw new ArgumentOutOfRangeException(nameof(rule), rule, "Rule must be 1, 2, 3 or 4."),
    };
}

/// <summary>Acknowledgement state of an alert.</summary>
public static class AlertStates
{
    /// <summary>Not yet acknowledged.</summary>
    public const string Open = "Open";

    /// <summary>Acknowledged; <see cref="AlertRecord.AcknowledgedBy"/> and <see cref="AlertRecord.AcknowledgedAt"/> are set.</summary>
    public const string Acknowledged = "Acknowledged";

    /// <summary>True when <paramref name="value"/> is a known state (ordinal, case-sensitive).</summary>
    public static bool IsDefined(string? value) => value is Open or Acknowledged;
}

/// <summary>Length limits for alert fields (schema and API validation share these).</summary>
public static class AlertFieldLimits
{
    /// <summary>Maximum length of an acknowledgement note, in UTF-16 code units (the same measure as <c>string.Length</c>).</summary>
    public const int NoteMaxLength = 500;

    /// <summary>Maximum length of the stored acknowledger identity (token issuer + subject).</summary>
    public const int AcknowledgedByMaxLength = 512;

    /// <summary>
    /// Trim a note; empty becomes null. Throws when longer than <see cref="NoteMaxLength"/>, or when the note contains
    /// a control character other than tab/CR/LF, or a bidirectional override (U+202A–U+202E, U+2066–U+2069).
    /// </summary>
    public static string? NormalizeNote(string? note)
    {
        if (note is null)
        {
            return null;
        }

        if (ContainsDisallowedCharacters(note))
        {
            throw new ArgumentException("Must not contain control or bidirectional override characters.", nameof(note));
        }

        var trimmed = note.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.Length > NoteMaxLength)
        {
            throw new ArgumentException($"Must be at most {NoteMaxLength} characters.", nameof(note));
        }

        return trimmed;
    }

    /// <summary>
    /// True when <paramref name="value"/> contains a C0/C1 control other than tab, CR or LF, DEL, or a bidirectional
    /// override character.
    /// </summary>
    public static bool ContainsDisallowedCharacters(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        foreach (var c in value)
        {
            if (c is '\t' or '\n' or '\r')
            {
                continue;
            }

            if (c < 0x20 || c is '\u007F' || (c >= 0x80 && c <= 0x9F) ||
                (c is >= '\u202A' and <= '\u202E') || (c is >= '\u2066' and <= '\u2069'))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Truncate a timestamp to microsecond precision (PostgreSQL <c>timestamptz</c>) so the value stored and the value
    /// returned on the first acknowledgement are the same.
    /// </summary>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
    }
}

/// <summary>One rule violation lifted to an acknowledgeable alert.</summary>
/// <param name="Id">Alert id.</param>
/// <param name="ViolationId">Id of the source violation (unique).</param>
/// <param name="Device">Device name.</param>
/// <param name="Characteristic">Characteristic name.</param>
/// <param name="Rule">Western Electric rule number 1-4.</param>
/// <param name="Severity">Static mapping of <paramref name="Rule"/>: High for rule 1, Medium for rules 2-4 (#10).</param>
/// <param name="Value">Value of the reading that completed the pattern.</param>
/// <param name="RaisedAt">Time of that reading (UTC).</param>
/// <param name="State"><see cref="AlertStates.Open"/> or <see cref="AlertStates.Acknowledged"/>.</param>
/// <param name="AcknowledgedBy">Token issuer and subject (<c>issuer|subject</c>), or null while open.</param>
/// <param name="AcknowledgedAt">Acknowledgement time, or null while open.</param>
/// <param name="Note">Optional acknowledgement note, or null.</param>
public sealed record AlertRecord(
    long Id,
    long ViolationId,
    string Device,
    string Characteristic,
    int Rule,
    string Severity,
    double Value,
    DateTimeOffset RaisedAt,
    string State,
    string? AcknowledgedBy,
    DateTimeOffset? AcknowledgedAt,
    string? Note);

/// <summary>Outcome of <see cref="IQcStore.AcknowledgeAlertAsync"/>.</summary>
public enum AcknowledgeAlertStatus
{
    /// <summary>No alert with that id.</summary>
    NotFound,

    /// <summary>The alert was open and is now acknowledged.</summary>
    Acknowledged,

    /// <summary>The alert was already acknowledged; the original acknowledgement is returned unchanged.</summary>
    AlreadyAcknowledged,

    /// <summary>Another writer updated the row first (optimistic concurrency).</summary>
    ConcurrencyConflict,
}

/// <summary>Result of an acknowledgement attempt.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Alert">The alert when <paramref name="Status"/> is <see cref="AcknowledgeAlertStatus.Acknowledged"/> or <see cref="AcknowledgeAlertStatus.AlreadyAcknowledged"/>; otherwise null.</param>
public sealed record AcknowledgeAlertResult(AcknowledgeAlertStatus Status, AlertRecord? Alert);
