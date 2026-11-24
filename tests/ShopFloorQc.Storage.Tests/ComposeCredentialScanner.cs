using System.Text.RegularExpressions;

namespace ShopFloorQc.Storage.Tests;

/// <summary>
/// Line-based check that compose files take every credential from a required variable. It does not parse full YAML:
/// it reads <c>key: value</c> and <c>- key=value</c> lines, skips comments and compose <c>secrets:</c> blocks (top level
/// and per service), and treats a key as a credential when one of its words (split on <c>_ - .</c> and camelCase) is a
/// credential word. A credential value must be exactly one required reference <c>${VAR:?message}</c>; <c>*_FILE</c> keys may
/// instead point to a Docker secret under <c>/run/secrets/</c>. Connection-string credentials inside any value
/// (<c>Password=</c>, <c>Pwd=</c>, ...) must also be exactly a required reference.
/// </summary>
public static partial class ComposeCredentialScanner
{
    // Long words also match as a suffix of a word (PGPASSWORD, APITOKEN); short ones only as whole words, so
    // HTTP_PASSTHROUGH or KEYBOARD do not count.
    private static readonly string[] LongWords = ["PASSWORD", "PASSWD", "SECRET", "SECRETS", "TOKEN", "APIKEY"];
    private static readonly string[] ShortWords = ["PASS", "PWD", "PSW", "PW"];
    private static readonly string[] KeyQualifiers = ["API", "SIGNING", "ACCESS", "PRIVATE", "SECRET", "AUTH", "ENCRYPTION", "CLIENT", "MASTER"];

    [GeneratedRegex(@"^(?<indent>\s*)(?:-\s+)?[""']?(?<key>[A-Za-z0-9_.\-]+)[""']?\s*(?:(?<sep>:)\s+|(?<sep>:)$|(?<sep>=))(?<value>.*)$")]
    private static partial Regex KeyValueLine();

    [GeneratedRegex(@"^\$\{[A-Za-z_][A-Za-z0-9_]*:\?[^}]*\}$")]
    private static partial Regex RequiredReference();

    [GeneratedRegex(@"(?i)\b(?:password|passwd|pwd|psw)\s*=\s*(?<v>[^;""']*)")]
    private static partial Regex ConnectionStringCredential();

    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|[_\-.]+")]
    private static partial Regex WordBoundary();

    /// <summary>Problems found (empty when every credential comes from a required variable).</summary>
    public static IReadOnlyList<string> FindProblems(string compose)
    {
        ArgumentNullException.ThrowIfNull(compose);
        var problems = new List<string>();
        int? secretsIndent = null;
        foreach (var raw in compose.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                continue;
            }

            var indent = line.Length - line.TrimStart().Length;
            if (secretsIndent is int s && indent > s)
            {
                continue; // inside a secrets: block (names and file references, no values)
            }

            secretsIndent = null;
            var m = KeyValueLine().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var key = m.Groups["key"].Value;
            var value = Unquote(m.Groups["value"].Value);
            if (key == "secrets" && m.Groups["sep"].Value == ":")
            {
                if (value.Length == 0)
                {
                    secretsIndent = indent;
                }

                continue; // "secrets: [db_password]" or a block
            }

            foreach (Match c in ConnectionStringCredential().Matches(value))
            {
                if (!RequiredReference().IsMatch(c.Groups["v"].Value.Trim()))
                {
                    problems.Add($"'{key}': connection-string credential must be exactly ${{VAR:?...}}");
                }
            }

            if (value.Length == 0 || !IsCredentialKey(key, out var isFileKey))
            {
                continue;
            }

            if (isFileKey && value.StartsWith("/run/secrets/", StringComparison.Ordinal))
            {
                continue;
            }

            if (!RequiredReference().IsMatch(value))
            {
                problems.Add($"compose key '{key}' must be exactly a required variable (${{VAR:?...}}), not a literal value");
            }
        }

        return problems;
    }

    /// <summary>True when one of the key's words names a credential.</summary>
    public static bool IsCredentialKey(string key, out bool isFileKey)
    {
        ArgumentNullException.ThrowIfNull(key);
        var words = WordBoundary().Split(key).Where(w => w.Length > 0).Select(w => w.ToUpperInvariant()).ToList();
        isFileKey = words.Count > 0 && words[^1] == "FILE";
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (ShortWords.Contains(w) || LongWords.Any(l => w.EndsWith(l, StringComparison.Ordinal)))
            {
                return true;
            }

            // KEY/KEYS counts when qualified (API_KEY, SigningKeys__0__Value) and is the last word apart from an
            // index or "Value" (so SigningKeys__0__Issuer is not a credential).
            if (w is "KEY" or "KEYS" && i > 0 && KeyQualifiers.Contains(words[i - 1])
                && words.Skip(i + 1).All(r => r == "VALUE" || r.All(char.IsAsciiDigit)))
            {
                return true;
            }
        }

        return false;
    }

    private static string Unquote(string value)
    {
        var v = value.Trim();
        if (v.Length >= 2 && (v[0] == '"' || v[0] == '\'') && v[^1] == v[0])
        {
            return v[1..^1];
        }

        var comment = v.IndexOf(" #", StringComparison.Ordinal);
        return comment >= 0 ? v[..comment].TrimEnd() : v;
    }
}
