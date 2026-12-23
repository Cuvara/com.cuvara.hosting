#nullable enable
using System;
using System.Collections.Generic;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Thrown when <see cref="ConnectionProfileWriter"/> refuses a write and rolls it back.
    /// </summary>
    /// <remarks>
    /// The message names the rule that tripped, the line number and the YAML field. It never
    /// contains the matched value.
    /// The scan reads text YAML only, so a profile saved as binary (Asset Serialization Mode Force Binary,
    /// or Mixed with a binary asset) is always refused with <see cref="ProfileSecretRule.NotTextYaml"/>;
    /// the message then tells the user to switch the project to Force Text.
    /// </remarks>
    public sealed class ConnectionProfileWriteException : Exception
    {
        private static readonly IReadOnlyList<ProfileSecretScan.Finding> NoFindings = new ProfileSecretScan.Finding[0];

        /// <summary>
        /// Initializes a new instance of the <see cref="ConnectionProfileWriteException"/> class.
        /// </summary>
        /// <param name="message">A message without any secret value.</param>
        /// <param name="assetPath">The project-relative path of the refused asset.</param>
        /// <param name="findings">The scan findings, or <see langword="null"/> when the refusal has no scan result.</param>
        /// <param name="innerException">The exception that caused the refusal, or <see langword="null"/>.</param>
        public ConnectionProfileWriteException(
            string message,
            string assetPath,
            IReadOnlyList<ProfileSecretScan.Finding>? findings = null,
            Exception? innerException = null)
            : base(message, innerException)
        {
            AssetPath = assetPath ?? string.Empty;
            Findings = findings ?? NoFindings;
        }

        /// <summary>Gets the project-relative path of the refused asset.</summary>
        public string AssetPath { get; }

        /// <summary>Gets the rules that tripped, with line numbers and fields; never a matched value.</summary>
        public IReadOnlyList<ProfileSecretScan.Finding> Findings { get; }
    }
}
