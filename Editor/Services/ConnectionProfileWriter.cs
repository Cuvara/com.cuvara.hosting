#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Cuvara.Hosting.Models;
using Cuvara.Netcode.Client;
using UnityEditor;
using UnityEngine;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Creates or updates a Netcode <see cref="ConnectionProfile"/> asset from the public endpoints
    /// of a hosting <see cref="Stack"/>.
    /// </summary>
    /// <remarks>
    /// The writer sets only non-secret fields: gateway host, port and TLS flag, Nakama scheme, host
    /// and port, tenant id, stack id, the Nakama server key reference name and the schema version.
    /// On update it keeps the fields the stack does not provide (TLS pin, TLS target host,
    /// sealed-session and server-identity flags).
    /// After the write it scans the asset file with <see cref="ProfileSecretScan"/>. When a rule
    /// trips, it deletes a new asset or restores the previous file of an existing asset, then throws
    /// <see cref="ConnectionProfileWriteException"/>. The writer never logs and never puts the token
    /// or a matched value in an exception message.
    /// </remarks>
    public sealed class ConnectionProfileWriter
    {
        private const string AssetsRoot = "Assets/";
        private const string AssetExtension = ".asset";
        private const int MaxHostLength = 253;

        private readonly ITokenStore _tokenStore;
        private readonly string _tokenAccount;

        /// <summary>
        /// Initializes a new instance of the <see cref="ConnectionProfileWriter"/> class.
        /// </summary>
        /// <param name="tokenStore">The store that holds the hosting token. The writer reads it only to scan for it.</param>
        /// <param name="tokenAccount">The non-secret account key of the token, for example <c>api.example.com:443</c>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="tokenStore"/> is null.</exception>
        /// <exception cref="ArgumentException"><paramref name="tokenAccount"/> is null or empty.</exception>
        public ConnectionProfileWriter(ITokenStore tokenStore, string tokenAccount)
        {
            _tokenStore = tokenStore ?? throw new ArgumentNullException(nameof(tokenStore));
            if (string.IsNullOrEmpty(tokenAccount))
            {
                throw new ArgumentException("The token account must not be empty.", nameof(tokenAccount));
            }
            _tokenAccount = tokenAccount;
        }

        /// <summary>
        /// Scans the YAML text of a serialized profile. Same as <see cref="ProfileSecretScan.Scan"/>.
        /// </summary>
        /// <param name="yamlText">The full text of the serialized asset.</param>
        /// <param name="storedToken">The stored hosting token, or <see langword="null"/>.</param>
        /// <returns>The scan result, without any matched value.</returns>
        public static ProfileSecretScan.Result Scan(string yamlText, string? storedToken)
        {
            return ProfileSecretScan.Scan(yamlText, storedToken);
        }

        /// <summary>
        /// Creates or updates the <see cref="ConnectionProfile"/> asset at <paramref name="assetPath"/>
        /// from the endpoints of <paramref name="stack"/>.
        /// </summary>
        /// <param name="assetPath">Project-relative path under <c>Assets/</c> that ends with <c>.asset</c>. The folder must exist.</param>
        /// <param name="stack">The stack. Only its id, tenant id and endpoints are read.</param>
        /// <param name="nakamaServerKeyRef">
        /// The name of the Nakama server key that an <c>IServerKeySource</c> resolves at runtime,
        /// never a key value. <see langword="null"/> keeps the current reference (empty for a new asset);
        /// an empty string clears it.
        /// </param>
        /// <returns>The written profile asset.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="assetPath"/> or <paramref name="stack"/> is null.</exception>
        /// <exception cref="ArgumentException">
        /// The path, the stack endpoints or the reference name is not valid, or a different asset type
        /// exists at the path. Nothing is written.
        /// </exception>
        /// <exception cref="ConnectionProfileWriteException">
        /// The written asset failed the secret scan or the write failed. The write is rolled back.
        /// A project whose Asset Serialization Mode is Force Binary (or Mixed, with the profile saved as
        /// binary) is always refused: the scan needs text YAML. Set the mode to Force Text.
        /// </exception>
        /// <exception cref="TokenStoreException">
        /// The token store could not read the stored token for the scan. Nothing is written.
        /// </exception>
        public ConnectionProfile WriteOrUpdate(string assetPath, Stack stack, string? nakamaServerKeyRef = null)
        {
            if (assetPath == null) throw new ArgumentNullException(nameof(assetPath));
            if (stack == null) throw new ArgumentNullException(nameof(stack));

            ValidateAssetPath(assetPath);
            ProfileValues values = ProfileValues.From(stack, nakamaServerKeyRef);
            string fullPath = Path.GetFullPath(assetPath);

            ConnectionProfile? existing = AssetDatabase.LoadAssetAtPath<ConnectionProfile>(assetPath);
            if (existing == null && (File.Exists(fullPath) || AssetDatabase.LoadMainAssetAtPath(assetPath) != null))
            {
                throw new ArgumentException(
                    "An asset that is not a ConnectionProfile already exists at the path.", nameof(assetPath));
            }

            string? storedToken = ReadStoredToken();
            if (existing == null)
            {
                return Create(assetPath, fullPath, values, storedToken);
            }
            return Update(existing, assetPath, fullPath, values, storedToken);
        }

        private ConnectionProfile Create(string assetPath, string fullPath, ProfileValues values, string? storedToken)
        {
            ConnectionProfile profile = ScriptableObject.CreateInstance<ConnectionProfile>();
            ProfileSecretScan.Result scan;
            try
            {
                AssetDatabase.CreateAsset(profile, assetPath);
                if (!AssetDatabase.Contains(profile))
                {
                    throw new InvalidOperationException("AssetDatabase.CreateAsset did not create the asset.");
                }
                scan = ApplySaveAndScan(profile, fullPath, values, storedToken);
            }
            catch (Exception exception)
            {
                bool rolledBack = TryDeleteCreated(profile, assetPath, fullPath);
                throw WriteFailed(assetPath, exception, rolledBack, "deleted");
            }

            if (!scan.IsClean)
            {
                bool rolledBack = TryDeleteCreated(profile, assetPath, fullPath);
                throw Refused(assetPath, scan, rolledBack, "the new asset was deleted");
            }
            return profile;
        }

        private ConnectionProfile Update(
            ConnectionProfile profile, string assetPath, string fullPath, ProfileValues values, string? storedToken)
        {
            byte[] previousBytes;
            string previousState;
            try
            {
                previousBytes = File.ReadAllBytes(fullPath);
                previousState = EditorJsonUtility.ToJson(profile);
            }
            catch (Exception exception)
            {
                throw new ConnectionProfileWriteException(
                    "Could not read the existing connection profile at '" + assetPath + "' before the update ("
                    + exception.GetType().Name + "). Nothing was written.",
                    assetPath,
                    null,
                    exception);
            }

            ProfileSecretScan.Result scan;
            try
            {
                scan = ApplySaveAndScan(profile, fullPath, values, storedToken);
            }
            catch (Exception exception)
            {
                bool rolledBack = TryRestoreExisting(profile, assetPath, fullPath, previousBytes, previousState);
                throw WriteFailed(assetPath, exception, rolledBack, "restored");
            }

            if (!scan.IsClean)
            {
                bool rolledBack = TryRestoreExisting(profile, assetPath, fullPath, previousBytes, previousState);
                throw Refused(assetPath, scan, rolledBack, "the previous file was restored");
            }
            return profile;
        }

        private static ProfileSecretScan.Result ApplySaveAndScan(
            ConnectionProfile profile, string fullPath, ProfileValues values, string? storedToken)
        {
            using (var serialized = new SerializedObject(profile))
            {
                serialized.Update();
                SerializedProperty schemaVersion = Find(serialized, "schemaVersion");
                SerializedProperty gatewayHost = Find(serialized, "gatewayHost");
                SerializedProperty gatewayPort = Find(serialized, "gatewayPort");
                SerializedProperty gatewayUseTls = Find(serialized, "gatewayUseTls");
                SerializedProperty nakamaScheme = Find(serialized, "nakamaScheme");
                SerializedProperty nakamaHost = Find(serialized, "nakamaHost");
                SerializedProperty nakamaPort = Find(serialized, "nakamaPort");
                SerializedProperty nakamaServerKeyRef = Find(serialized, "nakamaServerKeyRef");
                SerializedProperty tenantId = Find(serialized, "tenantId");
                SerializedProperty stackId = Find(serialized, "stackId");

                schemaVersion.intValue = ConnectionProfileData.CurrentSchemaVersion;
                gatewayHost.stringValue = values.GatewayHost;
                gatewayPort.intValue = values.GatewayPort;
                if (values.GatewayUseTls.HasValue)
                {
                    gatewayUseTls.boolValue = values.GatewayUseTls.Value;
                }
                nakamaScheme.stringValue = values.NakamaScheme;
                nakamaHost.stringValue = values.NakamaHost;
                nakamaPort.intValue = values.NakamaPort;
                if (values.NakamaServerKeyRef != null)
                {
                    nakamaServerKeyRef.stringValue = values.NakamaServerKeyRef;
                }
                tenantId.stringValue = values.TenantId;
                stackId.stringValue = values.StackId;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);

            if (!File.Exists(fullPath))
            {
                throw new InvalidOperationException("The saved connection profile file was not found on disk.");
            }
            string text = Encoding.UTF8.GetString(File.ReadAllBytes(fullPath));
            return ProfileSecretScan.Scan(text, storedToken);
        }

        private static SerializedProperty Find(SerializedObject serialized, string field)
        {
            SerializedProperty? property = serialized.FindProperty("data." + field);
            if (property == null)
            {
                throw new InvalidOperationException(
                    "ConnectionProfile has no serialized field 'data." + field + "'; the Netcode version is not supported.");
            }
            return property;
        }

        private string? ReadStoredToken()
        {
            return _tokenStore.TryGet(_tokenAccount, out string? token) && !string.IsNullOrEmpty(token) ? token : null;
        }

        private static bool TryDeleteCreated(ConnectionProfile profile, string assetPath, string fullPath)
        {
            try
            {
                if (AssetDatabase.LoadMainAssetAtPath(assetPath) != null || File.Exists(fullPath))
                {
                    AssetDatabase.DeleteAsset(assetPath);
                }
                if (profile != null && !EditorUtility.IsPersistent(profile))
                {
                    UnityEngine.Object.DestroyImmediate(profile);
                }
                return !File.Exists(fullPath);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryRestoreExisting(
            ConnectionProfile profile, string assetPath, string fullPath, byte[] previousBytes, string previousState)
        {
            try
            {
                if (profile != null)
                {
                    EditorJsonUtility.FromJsonOverwrite(previousState, profile);
                }
                File.WriteAllBytes(fullPath, previousBytes);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate);
                if (profile != null)
                {
                    EditorUtility.ClearDirty(profile);
                }
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static ConnectionProfileWriteException Refused(
            string assetPath, ProfileSecretScan.Result scan, bool rolledBack, string rollbackText)
        {
            string rollback = rolledBack
                ? rollbackText + "."
                : "the rollback FAILED; delete or fix the asset by hand and rotate the hosting token.";
            string hint = HasRule(scan, ProfileSecretRule.NotTextYaml)
                ? " The asset is not text YAML, so it cannot be scanned: binary serialization is always refused."
                    + " Set Project Settings > Editor > Asset Serialization > Mode to Force Text."
                : string.Empty;
            return new ConnectionProfileWriteException(
                "Refused to write the connection profile '" + assetPath + "': the secret scan found "
                + scan + "; " + rollback + hint,
                assetPath,
                scan.Findings);
        }

        private static bool HasRule(ProfileSecretScan.Result scan, ProfileSecretRule rule)
        {
            IReadOnlyList<ProfileSecretScan.Finding> findings = scan.Findings;
            for (int i = 0; i < findings.Count; i++)
            {
                if (findings[i].Rule == rule) return true;
            }
            return false;
        }

        private static ConnectionProfileWriteException WriteFailed(
            string assetPath, Exception exception, bool rolledBack, string rollbackText)
        {
            string rollback = rolledBack
                ? "The write was rolled back (asset " + rollbackText + ")."
                : "The rollback FAILED; check the asset by hand.";
            return new ConnectionProfileWriteException(
                "Could not write the connection profile '" + assetPath + "' (" + exception.GetType().Name + "). "
                + rollback,
                assetPath,
                null,
                exception);
        }

        private static void ValidateAssetPath(string assetPath)
        {
            if (!assetPath.StartsWith(AssetsRoot, StringComparison.Ordinal)
                || !assetPath.EndsWith(AssetExtension, StringComparison.Ordinal)
                || assetPath.Length <= AssetsRoot.Length + AssetExtension.Length)
            {
                throw new ArgumentException(
                    "The asset path must be project-relative, under 'Assets/', and end with '.asset'.", nameof(assetPath));
            }
            if (assetPath.IndexOf('\\') >= 0
                || assetPath.IndexOf("//", StringComparison.Ordinal) >= 0
                || assetPath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                throw new ArgumentException("The asset path must use '/' separators and valid characters.", nameof(assetPath));
            }
            foreach (string segment in assetPath.Split('/'))
            {
                if (segment == "." || segment == "..")
                {
                    throw new ArgumentException("The asset path must not contain '.' or '..' segments.", nameof(assetPath));
                }
            }

            string folder = assetPath.Substring(0, assetPath.LastIndexOf('/'));
            if (!AssetDatabase.IsValidFolder(folder))
            {
                throw new ArgumentException("The folder of the asset path does not exist.", nameof(assetPath));
            }
        }

        /// <summary>The non-secret values the writer sets, validated before anything is written.</summary>
        private sealed class ProfileValues
        {
            private ProfileValues(
                string gatewayHost,
                int gatewayPort,
                bool? gatewayUseTls,
                string nakamaScheme,
                string nakamaHost,
                int nakamaPort,
                string? nakamaServerKeyRef,
                string tenantId,
                string stackId)
            {
                GatewayHost = gatewayHost;
                GatewayPort = gatewayPort;
                GatewayUseTls = gatewayUseTls;
                NakamaScheme = nakamaScheme;
                NakamaHost = nakamaHost;
                NakamaPort = nakamaPort;
                NakamaServerKeyRef = nakamaServerKeyRef;
                TenantId = tenantId;
                StackId = stackId;
            }

            public string GatewayHost { get; }
            public int GatewayPort { get; }

            /// <summary>Gets the TLS flag, or <see langword="null"/> when the stack gives no TLS signal.</summary>
            public bool? GatewayUseTls { get; }

            public string NakamaScheme { get; }
            public string NakamaHost { get; }
            public int NakamaPort { get; }

            /// <summary>Gets the reference name, or <see langword="null"/> to keep the current one.</summary>
            public string? NakamaServerKeyRef { get; }

            public string TenantId { get; }
            public string StackId { get; }

            // Validation messages never echo a value: a misplaced secret could be in any field.
            public static ProfileValues From(Stack stack, string? nakamaServerKeyRef)
            {
                StackEndpoints? endpoints = stack.Endpoints;
                if (endpoints == null)
                {
                    throw new ArgumentException("The stack has no endpoints yet; wait until it is allocated.", nameof(stack));
                }
                if (endpoints.Gateway == null || endpoints.NakamaHttp == null)
                {
                    throw new ArgumentException("The stack endpoints have no gateway or Nakama address.", nameof(stack));
                }
                if (string.IsNullOrEmpty(stack.Id) || string.IsNullOrEmpty(stack.TenantId))
                {
                    throw new ArgumentException("The stack has no id or tenant id.", nameof(stack));
                }
                if (nakamaServerKeyRef != null && !ConnectionProfileData.IsValidKeyReferenceName(nakamaServerKeyRef))
                {
                    throw new ArgumentException(
                        "The Nakama server key reference must be a reference name (letters, digits, '_', '.', '-'; "
                        + "at most 128 characters), never a key value.",
                        nameof(nakamaServerKeyRef));
                }

                return new ProfileValues(
                    ParseHost(endpoints.Gateway.Host, "gateway"),
                    ParsePort(endpoints.Gateway.Port, "gateway"),
                    ParseGatewayTls(endpoints.Gateway.Protocol),
                    ParseNakamaScheme(endpoints.NakamaHttp.Scheme),
                    ParseHost(endpoints.NakamaHttp.Host, "Nakama"),
                    ParsePort(endpoints.NakamaHttp.Port, "Nakama"),
                    nakamaServerKeyRef,
                    stack.TenantId,
                    stack.Id);
            }

            private static string ParseHost(string? host, string name)
            {
                if (string.IsNullOrEmpty(host) || host!.Length > MaxHostLength)
                {
                    throw new ArgumentException(
                        "The stack " + name + " host is empty or longer than " + MaxHostLength + " characters.", "stack");
                }
                return host!;
            }

            private static int ParsePort(long port, string name)
            {
                if (port < 1 || port > 65535)
                {
                    throw new ArgumentException("The stack " + name + " port is not in 1..65535.", "stack");
                }
                return (int)port;
            }

            // The contract (0.19.0) advertises the gateway transport as the constant "tcp", which says
            // nothing about TLS on top of it. "tcp" therefore keeps the current flag (false on a new
            // asset), so an update never turns a TLS profile into a plaintext one. "tls" turns TLS on.
            private static bool? ParseGatewayTls(string? protocol)
            {
                string value = (protocol ?? string.Empty).Trim();
                if (string.Equals(value, "tls", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(value, "tcp+tls", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                if (string.Equals(value, "tcp", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                throw new ArgumentException("The stack gateway protocol is not supported by this SDK version.", "stack");
            }

            private static string ParseNakamaScheme(StackEndpointsNakamaHttpScheme scheme)
            {
                switch (scheme.Kind)
                {
                    case StackEndpointsNakamaHttpSchemeKind.Http:
                        return "http";
                    case StackEndpointsNakamaHttpSchemeKind.Https:
                        return "https";
                    default:
                        throw new ArgumentException("The stack Nakama scheme is not supported by this SDK version.", "stack");
                }
            }
        }
    }
}
