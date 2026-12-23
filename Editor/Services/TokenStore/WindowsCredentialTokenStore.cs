#nullable enable

using System;
using System.Runtime.InteropServices;
using System.Text;

namespace Cuvara.Hosting.Editor
{
    /// <summary>
    /// Stores the token in Windows Credential Manager as a generic credential of the current
    /// user, persisted on the local machine only.
    /// </summary>
    /// <remarks>
    /// The target name is <c>Cuvara.Hosting/&lt;account&gt;</c> and the credential blob is the
    /// UTF-8 encoding of the token. The class compiles in every Editor; call it only in the
    /// Windows Editor (<see cref="IsSupported"/>). Managed and unmanaged copies of the token
    /// bytes are zeroed after use; the token string itself cannot be erased.
    /// </remarks>
    public sealed class WindowsCredentialTokenStore : ITokenStore
    {
        /// <summary>
        /// The prefix of every credential target name this store writes.
        /// </summary>
        public const string TargetPrefix = "Cuvara.Hosting/";

        private const string Backend = "Windows Credential Manager";
        private const string Comment = "Cuvara Hosting API token";
        private const uint CredTypeGeneric = 1;
        private const uint CredPersistLocalMachine = 2;
        private const int ErrorNotFound = 1168;

        // CRED_MAX_CREDENTIAL_BLOB_SIZE: 5 * 512 bytes.
        private const int MaxBlobBytes = 5 * 512;

        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        /// <summary>
        /// Gets whether the current process runs on Windows, where Credential Manager exists.
        /// </summary>
        public static bool IsSupported => Environment.OSVersion.Platform == PlatformID.Win32NT;

        /// <inheritdoc />
        public string BackendName => Backend;

        /// <inheritdoc />
        public bool TryGet(string account, out string? token)
        {
            TokenStoreGuard.Account(account);
            EnsureSupported(TokenStoreGuard.Read);
            token = null;

            if (!NativeMethods.CredRead(TargetPrefix + account, CredTypeGeneric, 0, out IntPtr credentialPointer))
            {
                int error = Marshal.GetLastWin32Error();
                if (error == ErrorNotFound)
                {
                    return false;
                }

                throw new TokenStoreException(TokenStoreGuard.Read, Backend, "Win32 error " + error);
            }

            try
            {
                NativeCredential credential = Marshal.PtrToStructure<NativeCredential>(credentialPointer);
                if (credential.CredentialBlobSize == 0 || credential.CredentialBlob == IntPtr.Zero)
                {
                    return false;
                }

                if (credential.CredentialBlobSize > MaxBlobBytes)
                {
                    throw new TokenStoreException(TokenStoreGuard.Read, Backend, "the stored credential is too large");
                }

                int size = (int)credential.CredentialBlobSize;
                byte[] bytes = new byte[size];
                try
                {
                    Marshal.Copy(credential.CredentialBlob, bytes, 0, size);
                    token = StrictUtf8.GetString(bytes);
                }
                catch (DecoderFallbackException)
                {
                    throw new TokenStoreException(TokenStoreGuard.Read, Backend, "the stored credential is not UTF-8 text");
                }
                finally
                {
                    Array.Clear(bytes, 0, bytes.Length);
                }

                return true;
            }
            finally
            {
                NativeMethods.CredFree(credentialPointer);
            }
        }

        /// <inheritdoc />
        public void Set(string account, string token)
        {
            TokenStoreGuard.Account(account);
            TokenStoreGuard.Token(token);
            EnsureSupported(TokenStoreGuard.Write);

            byte[] blob;
            try
            {
                blob = StrictUtf8.GetBytes(token);
            }
            catch (EncoderFallbackException)
            {
                // The fallback message quotes the offending character: do not pass it on.
                throw new ArgumentException("The token is not valid Unicode text.", nameof(token));
            }

            IntPtr target = IntPtr.Zero;
            IntPtr userName = IntPtr.Zero;
            IntPtr comment = IntPtr.Zero;
            IntPtr blobPointer = IntPtr.Zero;
            try
            {
                if (blob.Length > MaxBlobBytes)
                {
                    throw new ArgumentException(
                        "The token is longer than the Windows Credential Manager limit of " + MaxBlobBytes + " UTF-8 bytes.",
                        nameof(token));
                }

                target = Marshal.StringToCoTaskMemUni(TargetPrefix + account);
                userName = Marshal.StringToCoTaskMemUni(account);
                comment = Marshal.StringToCoTaskMemUni(Comment);
                blobPointer = Marshal.AllocCoTaskMem(blob.Length);
                Marshal.Copy(blob, 0, blobPointer, blob.Length);

                var credential = new NativeCredential
                {
                    Type = CredTypeGeneric,
                    TargetName = target,
                    Comment = comment,
                    CredentialBlobSize = (uint)blob.Length,
                    CredentialBlob = blobPointer,
                    Persist = CredPersistLocalMachine,
                    UserName = userName,
                };

                if (!NativeMethods.CredWrite(ref credential, 0))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new TokenStoreException(TokenStoreGuard.Write, Backend, "Win32 error " + error);
                }
            }
            finally
            {
                Array.Clear(blob, 0, blob.Length);
                if (blobPointer != IntPtr.Zero)
                {
                    // blob is all zeros now: overwrite the unmanaged copy before it is freed.
                    Marshal.Copy(blob, 0, blobPointer, blob.Length);
                    Marshal.FreeCoTaskMem(blobPointer);
                }

                FreeString(target);
                FreeString(userName);
                FreeString(comment);
            }
        }

        /// <inheritdoc />
        public bool Delete(string account)
        {
            TokenStoreGuard.Account(account);
            EnsureSupported(TokenStoreGuard.Remove);

            if (NativeMethods.CredDelete(TargetPrefix + account, CredTypeGeneric, 0))
            {
                return true;
            }

            int error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound)
            {
                return false;
            }

            throw new TokenStoreException(TokenStoreGuard.Remove, Backend, "Win32 error " + error);
        }

        private static void EnsureSupported(string operation)
        {
            if (!IsSupported)
            {
                throw new TokenStoreException(operation, Backend, "the backend is available only on Windows");
            }
        }

        private static void FreeString(IntPtr pointer)
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(pointer);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileTime
        {
            public uint LowDateTime;
            public uint HighDateTime;
        }

        // CREDENTIALW. String fields are marshalled by hand so the layout stays blittable.
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeCredential
        {
            public uint Flags;
            public uint Type;
            public IntPtr TargetName;
            public IntPtr Comment;
            public NativeFileTime LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public IntPtr TargetAlias;
            public IntPtr UserName;
        }

        private static class NativeMethods
        {
            [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CredRead(string targetName, uint type, uint flags, out IntPtr credential);

            [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CredWrite(ref NativeCredential credential, uint flags);

            [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            internal static extern bool CredDelete(string targetName, uint type, uint flags);

            [DllImport("advapi32.dll", EntryPoint = "CredFree")]
            internal static extern void CredFree(IntPtr buffer);
        }
    }
}
