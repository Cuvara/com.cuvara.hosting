#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Rules that <see cref="ProfileSecretScan"/> checks in a serialized connection profile.
    /// </summary>
    public enum ProfileSecretRule
    {
        /// <summary>The token stored for the hosting account appears in the text.</summary>
        StoredToken = 1,

        /// <summary>A JSON Web Token: three base64url segments that start with <c>eyJ</c>.</summary>
        Jwt = 2,

        /// <summary>A value that follows an HTTP <c>Bearer</c> scheme name.</summary>
        BearerValue = 3,

        /// <summary>A hosting API token (<c>hpt_tok_...</c>) or a similar prefixed token.</summary>
        HostingApiToken = 4,

        /// <summary>A PEM private key block.</summary>
        PrivateKey = 5,

        /// <summary>A run of at least 32 base64-like characters with both letter cases, a digit or symbol, and high entropy, outside the pinned certificate.</summary>
        HighEntropy = 6,

        /// <summary>A YAML key whose name suggests a secret (token, secret, password, API key, server key).</summary>
        SecretNamedKey = 7,

        /// <summary>The asset is not text-serialized YAML, so it cannot be scanned.</summary>
        NotTextYaml = 8,
    }

    /// <summary>
    /// Scans the YAML text of a serialized <c>ConnectionProfile</c> asset for secrets.
    /// </summary>
    /// <remarks>
    /// Findings name a rule, a 1-based line number and the YAML field. They never carry the matched
    /// value, so a finding is safe to put in a log or an exception message.
    /// The public PEM certificate in <c>gatewayTlsPinnedCertificatePem</c> is excluded from the
    /// pattern and entropy rules, but it is still checked for the stored token.
    /// </remarks>
    public static class ProfileSecretScan
    {
        /// <summary>Name of the only YAML key that may contain a "server key" word: it holds a reference name.</summary>
        public const string ServerKeyReferenceField = "nakamaServerKeyRef";

        /// <summary>Name of the YAML key that holds the public pinned certificate.</summary>
        public const string PinnedCertificateField = "gatewayTlsPinnedCertificatePem";

        /// <summary>Minimum length of a character run that the entropy rule checks.</summary>
        public const int HighEntropyMinLength = 32;

        private const double HighEntropyMinBitsPerChar = 3.5;
        private const int ProjectedTokenMinLength = 12;

        private static readonly Regex KeyLine = new Regex(
            @"^(?<indent>[ ]*)(?:-[ ]+)?(?<key>[A-Za-z_][A-Za-z0-9_]*)[ ]*:(?:[ ]|$)",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex JwtPattern = new Regex(
            @"eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}\.[A-Za-z0-9_-]*",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex BearerPattern = new Regex(
            @"(?<![A-Za-z0-9])bearer[ \t]+[A-Za-z0-9._~+/=-]{8,}",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex HostingTokenPattern = new Regex(
            @"(?<![A-Za-z0-9])hpt_[a-z]+_[a-z0-9]{8,}\.[A-Za-z0-9_-]{16,}",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex PrivateKeyPattern = new Regex(
            @"-----BEGIN(?:\s+[A-Z0-9]+)*\s+PRIVATE\s+KEY-----",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly Regex CertificateBlock = new Regex(
            @"-----BEGIN\s+CERTIFICATE-----.*?-----END\s+CERTIFICATE-----",
            RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.Compiled);

        private static readonly Regex TokenRun = new Regex(
            @"[A-Za-z0-9_+/=-]{" + HighEntropyMinLength + ",}",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private static readonly string[] SecretKeyWords =
        {
            "token", "secret", "password", "passwd", "apikey", "serverkey", "privatekey", "credential",
        };

        /// <summary>
        /// Scans <paramref name="yamlText"/> for secrets.
        /// </summary>
        /// <param name="yamlText">The full text of the serialized asset.</param>
        /// <param name="storedToken">The stored hosting token, or <see langword="null"/> when none is stored.</param>
        /// <returns>The scan result. It holds rule names and line numbers only, never a matched value.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="yamlText"/> is null.</exception>
        public static Result Scan(string yamlText, string? storedToken)
        {
            if (yamlText == null) throw new ArgumentNullException(nameof(yamlText));

            var lineStarts = ComputeLineStarts(yamlText);
            var lineKeys = ComputeLineKeys(yamlText, lineStarts);
            var findings = new List<Finding>();
            var seen = new HashSet<long>();

            void Add(ProfileSecretRule rule, int offset)
            {
                int line = LineOf(lineStarts, offset);
                long id = ((long)rule << 32) | (uint)line;
                if (seen.Add(id))
                {
                    findings.Add(new Finding(rule, line + 1, lineKeys[line]));
                }
            }

            if (!LooksLikeUnityYaml(yamlText))
            {
                findings.Add(new Finding(ProfileSecretRule.NotTextYaml, 1, null));
            }

            if (!string.IsNullOrEmpty(storedToken))
            {
                FindStoredToken(yamlText, storedToken!, Add);
            }

            // Private keys are never public, so check the raw text, the certificate field included.
            foreach (Match match in PrivateKeyPattern.Matches(yamlText))
            {
                Add(ProfileSecretRule.PrivateKey, match.Index);
            }

            string masked = MaskPinnedCertificate(yamlText, lineStarts, lineKeys);

            foreach (Match match in JwtPattern.Matches(masked))
            {
                Add(ProfileSecretRule.Jwt, match.Index);
            }

            foreach (Match match in BearerPattern.Matches(masked))
            {
                Add(ProfileSecretRule.BearerValue, match.Index);
            }

            foreach (Match match in HostingTokenPattern.Matches(masked))
            {
                Add(ProfileSecretRule.HostingApiToken, match.Index);
            }

            foreach (Match match in TokenRun.Matches(masked))
            {
                if (IsHighEntropy(match.Value))
                {
                    Add(ProfileSecretRule.HighEntropy, match.Index);
                }
            }

            for (int line = 0; line < lineStarts.Count; line++)
            {
                Match keyMatch = KeyLine.Match(GetLine(yamlText, lineStarts, line));
                if (keyMatch.Success && IsSecretNamedKey(keyMatch.Groups["key"].Value))
                {
                    Add(ProfileSecretRule.SecretNamedKey, lineStarts[line]);
                }
            }

            findings.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Rule.CompareTo(b.Rule));
            return new Result(findings);
        }

        /// <summary>
        /// Returns whether a YAML key name suggests a secret. <see cref="ServerKeyReferenceField"/> is allowed.
        /// </summary>
        /// <param name="key">The YAML key name.</param>
        /// <returns><see langword="true"/> when the key name contains a secret word.</returns>
        public static bool IsSecretNamedKey(string key)
        {
            if (string.IsNullOrEmpty(key) || string.Equals(key, ServerKeyReferenceField, StringComparison.Ordinal))
            {
                return false;
            }

            var normalized = new StringBuilder(key.Length);
            foreach (char c in key)
            {
                if (c != '_' && c != '-')
                {
                    normalized.Append(char.ToLowerInvariant(c));
                }
            }

            string name = normalized.ToString();
            foreach (string word in SecretKeyWords)
            {
                if (name.IndexOf(word, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool LooksLikeUnityYaml(string text)
        {
            int start = text.Length > 0 && text[0] == '\uFEFF' ? 1 : 0;
            return string.CompareOrdinal(text, start, "%YAML", 0, 5) == 0;
        }

        private static void FindStoredToken(string text, string token, Action<ProfileSecretRule, int> add)
        {
            bool found = false;
            int index = text.IndexOf(token, StringComparison.Ordinal);
            while (index >= 0)
            {
                found = true;
                add(ProfileSecretRule.StoredToken, index);
                index = text.IndexOf(token, index + 1, StringComparison.Ordinal);
            }

            if (found)
            {
                return;
            }

            // YAML quoting, escaping or line folding can split the token. Compare the letters and
            // digits only, so a token stays detectable in any scalar style.
            string projectedToken = ProjectAlphanumeric(token, null);
            if (projectedToken.Length < ProjectedTokenMinLength)
            {
                return;
            }

            var offsets = new List<int>(text.Length);
            string projectedText = ProjectAlphanumeric(text, offsets);
            index = projectedText.IndexOf(projectedToken, StringComparison.Ordinal);
            while (index >= 0)
            {
                add(ProfileSecretRule.StoredToken, offsets[index]);
                index = projectedText.IndexOf(projectedToken, index + 1, StringComparison.Ordinal);
            }
        }

        private static string ProjectAlphanumeric(string value, List<int>? offsets)
        {
            var builder = new StringBuilder(value.Length);
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    builder.Append(c);
                    offsets?.Add(i);
                }
            }
            return builder.ToString();
        }

        private static string MaskPinnedCertificate(string text, List<int> lineStarts, string?[] lineKeys)
        {
            char[]? buffer = null;
            for (int line = 0; line < lineStarts.Count; line++)
            {
                Match keyMatch = KeyLine.Match(GetLine(text, lineStarts, line));
                if (!keyMatch.Success
                    || !string.Equals(keyMatch.Groups["key"].Value, PinnedCertificateField, StringComparison.Ordinal))
                {
                    continue;
                }

                int indent = keyMatch.Groups["indent"].Length;
                int end = line + 1;
                while (end < lineStarts.Count)
                {
                    string next = GetLine(text, lineStarts, end);
                    Match nextKey = KeyLine.Match(next);
                    if (nextKey.Success && nextKey.Groups["indent"].Length <= indent)
                    {
                        break;
                    }
                    end++;
                }

                int spanStart = lineStarts[line] + keyMatch.Length;
                int spanEnd = end < lineStarts.Count ? lineStarts[end] : text.Length;
                string span = text.Substring(spanStart, spanEnd - spanStart);
                foreach (Match block in CertificateBlock.Matches(span))
                {
                    buffer ??= text.ToCharArray();
                    for (int i = 0; i < block.Length; i++)
                    {
                        int at = spanStart + block.Index + i;
                        if (buffer[at] != '\n' && buffer[at] != '\r')
                        {
                            buffer[at] = ' ';
                        }
                    }
                }
                line = end - 1;
            }
            return buffer == null ? text : new string(buffer);
        }

        private static bool IsHighEntropy(string run)
        {
            bool upper = false, lower = false, digit = false, symbol = false;
            var counts = new Dictionary<char, int>();
            foreach (char c in run)
            {
                if (c >= 'A' && c <= 'Z') upper = true;
                else if (c >= 'a' && c <= 'z') lower = true;
                else if (c >= '0' && c <= '9') digit = true;
                else symbol = true;
                counts.TryGetValue(c, out int count);
                counts[c] = count + 1;
            }

            // Mixed classes: both letter cases plus a digit or a symbol. Ids (lowercase, digits, '_'),
            // hex digests and uppercase ULIDs never qualify; random base64 almost always does.
            if (!upper || !lower || !(digit || symbol))
            {
                return false;
            }

            double bits = 0;
            foreach (int count in counts.Values)
            {
                double p = (double)count / run.Length;
                bits -= p * Math.Log(p, 2);
            }
            return bits >= HighEntropyMinBitsPerChar;
        }

        private static List<int> ComputeLineStarts(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n' && i + 1 < text.Length)
                {
                    starts.Add(i + 1);
                }
            }
            return starts;
        }

        private static string?[] ComputeLineKeys(string text, List<int> lineStarts)
        {
            var keys = new string?[lineStarts.Count];
            string? current = null;
            for (int line = 0; line < lineStarts.Count; line++)
            {
                Match keyMatch = KeyLine.Match(GetLine(text, lineStarts, line));
                if (keyMatch.Success)
                {
                    current = keyMatch.Groups["key"].Value;
                }
                keys[line] = current;
            }
            return keys;
        }

        private static string GetLine(string text, List<int> lineStarts, int line)
        {
            int start = lineStarts[line];
            int end = line + 1 < lineStarts.Count ? lineStarts[line + 1] : text.Length;
            int length = end - start;
            while (length > 0 && (text[start + length - 1] == '\n' || text[start + length - 1] == '\r'))
            {
                length--;
            }
            return text.Substring(start, length);
        }

        private static int LineOf(List<int> lineStarts, int offset)
        {
            int index = lineStarts.BinarySearch(offset);
            return index >= 0 ? index : ~index - 1;
        }

        /// <summary>
        /// One rule that tripped on one line. It never holds the matched value.
        /// </summary>
        public readonly struct Finding
        {
            internal Finding(ProfileSecretRule rule, int line, string? field)
            {
                Rule = rule;
                Line = line;
                Field = field;
            }

            /// <summary>Gets the rule that tripped.</summary>
            public ProfileSecretRule Rule { get; }

            /// <summary>Gets the 1-based line number in the scanned text.</summary>
            public int Line { get; }

            /// <summary>Gets the YAML key of the line or of the scalar the line continues, or <see langword="null"/>.</summary>
            public string? Field { get; }

            /// <summary>Returns the rule, the line and the field, never the matched value.</summary>
            /// <returns>A description that is safe to log.</returns>
            public override string ToString()
            {
                return Field == null
                    ? Rule + " at line " + Line
                    : Rule + " at line " + Line + " (field " + Field + ")";
            }
        }

        /// <summary>
        /// The result of a scan. It holds rule names and line numbers only.
        /// </summary>
        public sealed class Result
        {
            internal Result(IReadOnlyList<Finding> findings)
            {
                Findings = findings;
            }

            /// <summary>Gets whether no rule tripped.</summary>
            public bool IsClean => Findings.Count == 0;

            /// <summary>Gets the findings, ordered by line and rule.</summary>
            public IReadOnlyList<Finding> Findings { get; }

            /// <summary>Returns whether <paramref name="rule"/> tripped on any line.</summary>
            /// <param name="rule">The rule to look for.</param>
            /// <returns><see langword="true"/> when at least one finding has the rule.</returns>
            public bool Has(ProfileSecretRule rule)
            {
                foreach (Finding finding in Findings)
                {
                    if (finding.Rule == rule)
                    {
                        return true;
                    }
                }
                return false;
            }

            /// <summary>Returns the findings joined by "; ", never a matched value.</summary>
            /// <returns>A description that is safe to log.</returns>
            public override string ToString()
            {
                if (IsClean)
                {
                    return "no secret found";
                }
                var parts = new string[Findings.Count];
                for (int i = 0; i < Findings.Count; i++)
                {
                    parts[i] = Findings[i].ToString();
                }
                return string.Join("; ", parts);
            }
        }
    }
}
