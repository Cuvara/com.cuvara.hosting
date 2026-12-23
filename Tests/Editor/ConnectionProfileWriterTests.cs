#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Cuvara.Hosting.Editor;
using Cuvara.Hosting.Models;
using Cuvara.Netcode.Client;
using NUnit.Framework;
using UnityEditor;

namespace Cuvara.Hosting.Tests.Editor
{
    /// <summary>
    /// EditMode tests of <see cref="ConnectionProfileWriter"/> and <see cref="ProfileSecretScan"/>.
    /// Assertion messages never contain the sentinel token, so a failing test does not copy it
    /// into test results.
    /// </summary>
    public sealed class ConnectionProfileWriterTests
    {
        private const string Account = "api.example.invalid:443";
        private const string GatewayHost = "games.acme.example.invalid";
        private const string NakamaHost = "nakama.acme.example.invalid";
        private const string KeyRef = "nakama.serverKey";

        // Built at run time so that a secret scanner of the repository does not match the source.
        private static readonly string Sentinel =
            "hpt_" + "tok_" + "k3j9x2m8q7w4e6r1t5y0u2i8o4" + "." + "Zq8Xv2Bn5Mm9Ll3Kk7Jj1Hh4Gg6Ff0Dd2Ss8Aa5Pp7O";

        private static readonly string JwtValue =
            "eyJ" + "hbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9" + "." + "eyJzdWIiOiJhY21lIiwic2NwIjoiZGVwbG95In0" + "."
            + "Q3V2YXJhVGVzdFNpZ25hdHVyZVZhbHVlMDEyMzQ1";

        // A public, self-signed test certificate (CN=gateway.example.invalid). It is not a secret.
        private const string CertificatePem =
            "-----BEGIN CERTIFICATE-----\n"
            + "MIIBmTCCAT+gAwIBAgIUCWeVt6voKLiBdVZBxt59EBpPzVUwCgYIKoZIzj0EAwIw\n"
            + "IjEgMB4GA1UEAwwXZ2F0ZXdheS5leGFtcGxlLmludmFsaWQwHhcNMjYxMjIyMTEx\n"
            + "MzE4WhcNMzYxMjE5MTExMzE4WjAiMSAwHgYDVQQDDBdnYXRld2F5LmV4YW1wbGUu\n"
            + "aW52YWxpZDBZMBMGByqGSM49AgEGCCqGSM49AwEHA0IABI41iyQ8NU86yPZAqf2L\n"
            + "AWQ9Fur7t0YoZd4OmkUAu81cyat6f4aRruE/rRtJbP/vkqcLWr4BNmW1JhoEL9v3\n"
            + "3VSjUzBRMB0GA1UdDgQWBBTrjlscRmLlIys8JNw7+ZRP8GuKZDAfBgNVHSMEGDAW\n"
            + "gBTrjlscRmLlIys8JNw7+ZRP8GuKZDAPBgNVHRMBAf8EBTADAQH/MAoGCCqGSM49\n"
            + "BAMCA0gAMEUCIBPhAEYrAa50Uey+e2F6NqxTHuzc1JWQt5D5Dd9APGyiAiEA6qQ+\n"
            + "y71Kxlv/20NMkmK/3NEmH0ZoLehS0hZF3Ur/tjo=\n"
            + "-----END CERTIFICATE-----\n";

        private string _folder = string.Empty;
        private FakeTokenStore _store = new FakeTokenStore();

        [SetUp]
        public void SetUp()
        {
            string name = "CuvaraHostingWriterTests_" + Guid.NewGuid().ToString("N");
            string guid = AssetDatabase.CreateFolder("Assets", name);
            Assert.IsFalse(string.IsNullOrEmpty(guid), "The temp folder was not created.");
            _folder = "Assets/" + name;
            _store = new FakeTokenStore();
            _store.Set(Account, Sentinel);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_folder) && AssetDatabase.IsValidFolder(_folder))
            {
                AssetDatabase.DeleteAsset(_folder);
            }
            _folder = string.Empty;
        }

        [Test]
        public void WriteOrUpdate_NewAsset_WritesEndpointsAndNoToken()
        {
            string path = _folder + "/Profile.asset";
            var writer = new ConnectionProfileWriter(_store, Account);

            ConnectionProfile profile = writer.WriteOrUpdate(path, MakeStack(), KeyRef);

            string text = ReadAssetText(path);
            Assert.IsFalse(text.Contains(Sentinel), "The written profile contains the stored token.");
            Assert.IsFalse(text.Contains("k3j9x2m8q7w4e6r1t5y0u2i8o4"), "The written profile contains part of the stored token.");
            StringAssert.Contains("gatewayHost: " + GatewayHost, text);
            StringAssert.Contains("gatewayPort: 20000", text);
            StringAssert.Contains("nakamaScheme: https", text);
            StringAssert.Contains("nakamaHost: " + NakamaHost, text);
            StringAssert.Contains("nakamaPort: 20008", text);
            StringAssert.Contains("tenantId: acme", text);
            StringAssert.Contains("stackId: stk_01", text);
            StringAssert.Contains("nakamaServerKeyRef: " + KeyRef, text);
            StringAssert.Contains("schemaVersion: " + ConnectionProfileData.CurrentSchemaVersion, text);

            ProfileSecretScan.Result scan = ProfileSecretScan.Scan(text, Sentinel);
            Assert.IsTrue(scan.IsClean, "The scan flagged the real Unity YAML: " + scan);

            ConnectionProfileData data = profile.Data;
            Assert.AreEqual(GatewayHost, data.gatewayHost);
            Assert.AreEqual(20000, data.gatewayPort);
            Assert.IsFalse(data.gatewayUseTls, "Protocol tcp must not enable TLS on a new profile.");
            Assert.AreEqual("https", data.nakamaScheme);
            Assert.AreEqual(NakamaHost, data.nakamaHost);
            Assert.AreEqual(20008, data.nakamaPort);
            Assert.AreEqual(KeyRef, data.nakamaServerKeyRef);
            Assert.AreEqual("acme", data.tenantId);
            Assert.AreEqual("stk_01", data.stackId);
        }

        [Test]
        public void WriteOrUpdate_NewAssetWithStoredTokenInHost_DeletesAssetAndHidesValue()
        {
            string path = _folder + "/Leaky.asset";
            var writer = new ConnectionProfileWriter(_store, Account);
            Stack stack = MakeStack(gatewayHost: "gw-" + Sentinel);

            var exception = Assert.Throws<ConnectionProfileWriteException>(() => writer.WriteOrUpdate(path, stack));

            Assert.IsNotNull(exception);
            AssertAssetGone(path);
            AssertNoValue(exception!, Sentinel);
            StringAssert.Contains(ProfileSecretRule.StoredToken.ToString(), exception!.Message);
            StringAssert.Contains("gatewayHost", exception.Message);
            Assert.IsTrue(HasFinding(exception.Findings, ProfileSecretRule.StoredToken, "gatewayHost"),
                "The findings do not name the stored-token rule on gatewayHost.");
        }

        [Test]
        public void WriteOrUpdate_NewAssetWithJwtInHost_DeletesAssetAndHidesValue()
        {
            string path = _folder + "/Jwt.asset";
            var writer = new ConnectionProfileWriter(new FakeTokenStore(), Account);
            Stack stack = MakeStack(nakamaHost: JwtValue);

            var exception = Assert.Throws<ConnectionProfileWriteException>(() => writer.WriteOrUpdate(path, stack));

            Assert.IsNotNull(exception);
            AssertAssetGone(path);
            AssertNoValue(exception!, JwtValue);
            Assert.IsTrue(HasFinding(exception!.Findings, ProfileSecretRule.Jwt, "nakamaHost"),
                "The findings do not name the JWT rule on nakamaHost.");
        }

        [Test]
        public void WriteOrUpdate_ExistingAsset_KeepsTlsPinAndRestoresFileOnRefusal()
        {
            string path = _folder + "/Existing.asset";
            var writer = new ConnectionProfileWriter(_store, Account);
            ConnectionProfile profile = writer.WriteOrUpdate(path, MakeStack(), KeyRef);

            using (var serialized = new SerializedObject(profile))
            {
                serialized.FindProperty("data.gatewayUseTls")!.boolValue = true;
                serialized.FindProperty("data.gatewayTlsPinnedCertificatePem")!.stringValue = CertificatePem;
                serialized.FindProperty("data.gatewayTlsTargetHost")!.stringValue = "gateway.example.invalid";
                serialized.FindProperty("data.requireSealedSession")!.boolValue = true;
                serialized.FindProperty("data.requireServerIdentity")!.boolValue = true;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            EditorUtility.SetDirty(profile);
            AssetDatabase.SaveAssetIfDirty(profile);

            // Update: new port, protocol tcp, no reference argument. The stack does not give the pin,
            // the target host or the session flags, so they stay.
            ConnectionProfile updated = writer.WriteOrUpdate(path, MakeStack(gatewayPort: 20018));
            Assert.AreSame(profile, updated, "The update did not reuse the existing asset.");
            ConnectionProfileData data = updated.Data;
            Assert.AreEqual(20018, data.gatewayPort);
            Assert.IsTrue(data.gatewayUseTls, "Protocol tcp turned TLS off on update.");
            Assert.AreEqual(CertificatePem, data.gatewayTlsPinnedCertificatePem, "The TLS pin was not kept.");
            Assert.AreEqual("gateway.example.invalid", data.gatewayTlsTargetHost);
            Assert.IsTrue(data.requireSealedSession, "requireSealedSession was not kept.");
            Assert.IsTrue(data.requireServerIdentity, "requireServerIdentity was not kept.");
            Assert.AreEqual(KeyRef, data.nakamaServerKeyRef, "A null reference argument cleared the reference.");

            string cleanText = ReadAssetText(path);
            ProfileSecretScan.Result cleanScan = ProfileSecretScan.Scan(cleanText, Sentinel);
            Assert.IsTrue(cleanScan.IsClean, "The public certificate pin tripped the scan: " + cleanScan);

            byte[] before = File.ReadAllBytes(Path.GetFullPath(path));
            Stack leaky = MakeStack(gatewayHost: "gw-" + Sentinel, gatewayPort: 20036);

            var exception = Assert.Throws<ConnectionProfileWriteException>(() => writer.WriteOrUpdate(path, leaky));

            Assert.IsNotNull(exception);
            AssertNoValue(exception!, Sentinel);
            byte[] after = File.ReadAllBytes(Path.GetFullPath(path));
            Assert.IsTrue(BytesEqual(before, after), "The previous file was not restored byte for byte.");
            Assert.IsFalse(Encoding.UTF8.GetString(after).Contains(Sentinel), "The restored file contains the token.");

            var reloaded = AssetDatabase.LoadAssetAtPath<ConnectionProfile>(path);
            Assert.IsNotNull(reloaded, "The existing asset was deleted instead of restored.");
            Assert.AreEqual(GatewayHost, reloaded.Data.gatewayHost, "The in-memory asset keeps the refused host.");
            Assert.AreEqual(20018, reloaded.Data.gatewayPort);
            Assert.AreEqual(CertificatePem, reloaded.Data.gatewayTlsPinnedCertificatePem);
        }

        [Test]
        public void WriteOrUpdate_ProtocolTls_EnablesTls()
        {
            string path = _folder + "/Tls.asset";
            var writer = new ConnectionProfileWriter(_store, Account);

            ConnectionProfile profile = writer.WriteOrUpdate(path, MakeStack(protocol: "tls"));

            Assert.IsTrue(profile.Data.gatewayUseTls);
        }

        [Test]
        public void WriteOrUpdate_InvalidArguments_WriteNothing()
        {
            var writer = new ConnectionProfileWriter(_store, Account);
            string path = _folder + "/Invalid.asset";

            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate("Packages/x/Profile.asset", MakeStack()));
            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(_folder + "/Profile.txt", MakeStack()));
            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(_folder + "/../Profile.asset", MakeStack()));
            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(_folder + "/Missing/Profile.asset", MakeStack()));

            var noEndpoints = MakeStack();
            noEndpoints.Endpoints = null;
            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(path, noEndpoints));
            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(path, MakeStack(gatewayPort: 0)));
            Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(path, MakeStack(protocol: "quic")));

            const string KeyValue = "Zx9+Qw7/Lm3=Vb5Nc8Rt2Yu6Io4Pa1Sd";
            var keyValue = Assert.Throws<ArgumentException>(() => writer.WriteOrUpdate(path, MakeStack(), KeyValue));
            Assert.IsNotNull(keyValue);
            Assert.IsFalse(keyValue!.Message.Contains(KeyValue), "The reference-name error echoes the value.");

            AssertAssetGone(path);
        }

        [Test]
        public void Scan_CleanProfile_IsClean()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(), Sentinel);

            Assert.IsTrue(result.IsClean, "A clean profile was flagged: " + result);
        }

        [Test]
        public void Scan_Jwt_IsFlagged()
        {
            string yaml = Yaml(gatewayHost: JwtValue);

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(yaml, null);

            Assert.IsTrue(HasFinding(result.Findings, ProfileSecretRule.Jwt, "gatewayHost"), "JWT not flagged: " + result);
            Assert.AreEqual(LineOf(yaml, "gatewayHost:"), FirstLine(result, ProfileSecretRule.Jwt));
            Assert.IsFalse(result.ToString().Contains(JwtValue), "The result text echoes the value.");
        }

        [Test]
        public void Scan_BearerValue_IsFlagged()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(tenantId: "Bearer abc123def456ghi7"), null);

            Assert.IsTrue(HasFinding(result.Findings, ProfileSecretRule.BearerValue, "tenantId"), "Bearer not flagged: " + result);
        }

        [Test]
        public void Scan_StoredToken_IsFlagged()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(stackId: "stk_" + Sentinel), Sentinel);

            Assert.IsTrue(HasFinding(result.Findings, ProfileSecretRule.StoredToken, "stackId"), "Stored token not flagged.");
            Assert.IsFalse(result.ToString().Contains(Sentinel), "The result text echoes the token.");
        }

        [Test]
        public void Scan_StoredTokenSplitByYamlFolding_IsFlagged()
        {
            string half = Sentinel.Substring(0, 20);
            string rest = Sentinel.Substring(20);
            string yaml = Yaml().Replace(
                "    tenantId: acme\n",
                "    tenantId: '" + half + "\n\n      " + rest + "'\n");

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(yaml, Sentinel);

            Assert.IsTrue(result.Has(ProfileSecretRule.StoredToken), "A folded stored token was not flagged.");
        }

        [Test]
        public void Scan_StoredTokenInsideCertificate_IsFlagged()
        {
            string pem = CertificatePem.Replace("y71Kxlv", "y71Kxlv" + Sentinel);

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(pemSingleQuoted: pem), Sentinel);

            Assert.IsTrue(HasFinding(result.Findings, ProfileSecretRule.StoredToken, "gatewayTlsPinnedCertificatePem"),
                "The stored token inside the certificate field was not flagged.");
        }

        [TestCase("    apiToken: x\n")]
        [TestCase("    clientSecret: x\n")]
        [TestCase("    password: \n")]
        [TestCase("    api_key: x\n")]
        [TestCase("    nakamaServerKey: x\n")]
        [TestCase("    nakama_server_key: x\n")]
        public void Scan_SecretNamedKey_IsFlagged(string line)
        {
            string yaml = Yaml() + line;

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(yaml, null);

            Assert.IsTrue(result.Has(ProfileSecretRule.SecretNamedKey), "Secret-named key not flagged: " + line.Trim());
        }

        [Test]
        public void Scan_ServerKeyReferenceName_IsNotFlagged()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(keyRef: "nakama.serverKey_prod-01"), null);

            Assert.IsTrue(result.IsClean, "A valid nakamaServerKeyRef name was flagged: " + result);
        }

        [Test]
        public void Scan_PublicCertificateSingleQuoted_IsNotFlagged()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(pemSingleQuoted: CertificatePem), Sentinel);

            Assert.IsTrue(result.IsClean, "The public certificate (folded style) was flagged: " + result);
        }

        [Test]
        public void Scan_PublicCertificateDoubleQuoted_IsNotFlagged()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(pemDoubleQuoted: CertificatePem), Sentinel);

            Assert.IsTrue(result.IsClean, "The public certificate (escaped style) was flagged: " + result);
        }

        [Test]
        public void Scan_CertificateOutsidePinField_IsFlagged()
        {
            string body = CertificatePem.Split('\n')[1];

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(gatewayHost: body), null);

            Assert.IsTrue(HasFinding(result.Findings, ProfileSecretRule.HighEntropy, "gatewayHost"),
                "A high-entropy run outside the pin field was not flagged: " + result);
        }

        [Test]
        public void Scan_PrivateKey_IsFlagged()
        {
            string pem = "-----BEGIN " + "PRIVATE KEY-----\nMIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQg\n-----END " + "PRIVATE KEY-----\n";

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(pemSingleQuoted: pem), null);

            Assert.IsTrue(result.Has(ProfileSecretRule.PrivateKey), "A private key was not flagged: " + result);
        }

        [Test]
        public void Scan_HostingApiToken_IsFlaggedWithoutStoredToken()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(tenantId: Sentinel), null);

            Assert.IsTrue(HasFinding(result.Findings, ProfileSecretRule.HostingApiToken, "tenantId"),
                "A hosting API token was not flagged: " + result);
        }

        [Test]
        public void Scan_LowercaseHexDigest_IsNotFlagged()
        {
            string digest = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

            ProfileSecretScan.Result result = ProfileSecretScan.Scan(Yaml(stackId: "stk_" + digest), null);

            Assert.IsTrue(result.IsClean, "A lowercase hex digest was flagged: " + result);
        }

        [Test]
        public void Scan_NotYaml_IsFlagged()
        {
            ProfileSecretScan.Result result = ProfileSecretScan.Scan("\u0000\u0001binary", null);

            Assert.IsTrue(result.Has(ProfileSecretRule.NotTextYaml));
        }

        private static Stack MakeStack(
            string gatewayHost = GatewayHost,
            long gatewayPort = 20000,
            string protocol = "tcp",
            string nakamaHost = NakamaHost)
        {
            return new Stack
            {
                Id = "stk_01",
                TenantId = "acme",
                DisplayName = "Acme",
                Endpoints = new StackEndpoints
                {
                    Gateway = new StackEndpointsGateway { Host = gatewayHost, Port = gatewayPort, Protocol = protocol },
                    NakamaHttp = new StackEndpointsNakamaHttp
                    {
                        Host = nakamaHost,
                        Port = 20008,
                        Scheme = StackEndpointsNakamaHttpScheme.Https,
                    },
                    GameUdp = new StackEndpointsGameUdp { Host = gatewayHost, PortStart = 20002, PortEnd = 20002 },
                },
            };
        }

        private static string Yaml(
            string gatewayHost = GatewayHost,
            string tenantId = "acme",
            string stackId = "stk_01",
            string keyRef = KeyRef,
            string? pemSingleQuoted = null,
            string? pemDoubleQuoted = null)
        {
            string pemLine;
            if (pemSingleQuoted != null)
            {
                // YAML single-quoted folding: each line break of the value is an empty line.
                string folded = pemSingleQuoted.TrimEnd('\n').Replace("\n", "\n\n      ");
                pemLine = "    gatewayTlsPinnedCertificatePem: '" + folded + "\n\n'\n";
            }
            else if (pemDoubleQuoted != null)
            {
                pemLine = "    gatewayTlsPinnedCertificatePem: \"" + pemDoubleQuoted.Replace("\n", "\\n") + "\"\n";
            }
            else
            {
                pemLine = "    gatewayTlsPinnedCertificatePem: \n";
            }

            return "%YAML 1.1\n"
                + "%TAG !u! tag:unity3d.com,2011:\n"
                + "--- !u!114 &11400000\n"
                + "MonoBehaviour:\n"
                + "  m_ObjectHideFlags: 0\n"
                + "  m_CorrespondingSourceObject: {fileID: 0}\n"
                + "  m_PrefabInstance: {fileID: 0}\n"
                + "  m_PrefabAsset: {fileID: 0}\n"
                + "  m_GameObject: {fileID: 0}\n"
                + "  m_Enabled: 1\n"
                + "  m_EditorHideFlags: 0\n"
                + "  m_Script: {fileID: 11500000, guid: 5c5d2bbaf3f248d2a222ea8cebd4f567, type: 3}\n"
                + "  m_Name: Profile\n"
                + "  m_EditorClassIdentifier: Cuvara.Netcode.Runtime::Cuvara.Netcode.Client.ConnectionProfile\n"
                + "  data:\n"
                + "    schemaVersion: 1\n"
                + "    gatewayHost: " + gatewayHost + "\n"
                + "    gatewayPort: 20000\n"
                + "    gatewayUseTls: 1\n"
                + pemLine
                + "    gatewayTlsTargetHost: gateway.example.invalid\n"
                + "    requireSealedSession: 1\n"
                + "    requireServerIdentity: 0\n"
                + "    nakamaScheme: https\n"
                + "    nakamaHost: " + NakamaHost + "\n"
                + "    nakamaPort: 20008\n"
                + "    nakamaServerKeyRef: " + keyRef + "\n"
                + "    tenantId: " + tenantId + "\n"
                + "    stackId: " + stackId + "\n";
        }

        private static string ReadAssetText(string path)
        {
            return Encoding.UTF8.GetString(File.ReadAllBytes(Path.GetFullPath(path)));
        }

        private static void AssertAssetGone(string path)
        {
            Assert.IsFalse(File.Exists(Path.GetFullPath(path)), "The refused asset file still exists.");
            Assert.IsFalse(File.Exists(Path.GetFullPath(path + ".meta")), "The refused asset .meta still exists.");
            Assert.IsNull(AssetDatabase.LoadMainAssetAtPath(path), "The refused asset is still in the AssetDatabase.");
        }

        private static void AssertNoValue(Exception exception, string value)
        {
            Assert.IsFalse(exception.Message.Contains(value), "The exception message echoes the value.");
            Assert.IsFalse(exception.ToString().Contains(value), "The exception text echoes the value.");
        }

        private static bool HasFinding(IReadOnlyList<ProfileSecretScan.Finding> findings, ProfileSecretRule rule, string field)
        {
            foreach (ProfileSecretScan.Finding finding in findings)
            {
                if (finding.Rule == rule && finding.Field == field)
                {
                    return true;
                }
            }
            return false;
        }

        private static int FirstLine(ProfileSecretScan.Result result, ProfileSecretRule rule)
        {
            foreach (ProfileSecretScan.Finding finding in result.Findings)
            {
                if (finding.Rule == rule)
                {
                    return finding.Line;
                }
            }
            return -1;
        }

        private static int LineOf(string text, string marker)
        {
            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains(marker))
                {
                    return i + 1;
                }
            }
            return -1;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }
            return true;
        }

        private sealed class FakeTokenStore : ITokenStore
        {
            private readonly Dictionary<string, string> _tokens = new Dictionary<string, string>(StringComparer.Ordinal);

            public string BackendName => "in-memory test store";

            public bool TryGet(string account, out string? token)
            {
                if (string.IsNullOrEmpty(account)) throw new ArgumentException("Empty account.", nameof(account));
                bool found = _tokens.TryGetValue(account, out string? value);
                token = found ? value : null;
                return found;
            }

            public void Set(string account, string token)
            {
                if (string.IsNullOrEmpty(account)) throw new ArgumentException("Empty account.", nameof(account));
                if (string.IsNullOrEmpty(token)) throw new ArgumentException("Empty token.", nameof(token));
                _tokens[account] = token;
            }

            public bool Delete(string account)
            {
                if (string.IsNullOrEmpty(account)) throw new ArgumentException("Empty account.", nameof(account));
                return _tokens.Remove(account);
            }
        }
    }
}
