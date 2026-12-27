using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using GamingVpnOptimizer.Core.Interfaces;

namespace GamingVpnOptimizer.Security;

/// <summary>
/// Stores secrets securely using Windows Credential Manager (for short credentials/tokens)
/// and Windows DPAPI (CurrentUser scope) encrypted vault files for full VPN configuration blobs.
/// Never stores secrets in plain text.
/// </summary>
public sealed class WindowsCredentialSecretStore : ISecretStore
{
    private const string CredentialPrefix = "GamingVpnOptimizer:";
    private const int CredManMaxBlobBytes = 2048;
    private static readonly byte[] AppEntropy = Encoding.UTF8.GetBytes("GamingVpnOptimizer.Vault.v1.Entropy");

    private readonly string _vaultDirectory;

    public WindowsCredentialSecretStore(string? vaultDirectory = null)
    {
        _vaultDirectory = vaultDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "GamingVpnOptimizer",
            "vault");
        Directory.CreateDirectory(_vaultDirectory);
    }

    public void SaveSecret(string key, string secretValue)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(secretValue);

        byte[] plainBytes = Encoding.UTF8.GetBytes(secretValue);

        // Prefer Windows Credential Manager for credentials/tokens that fit within CredMan limits
        if (plainBytes.Length <= CredManMaxBlobBytes && TryWriteCredentialManager(key, plainBytes))
        {
            // Clean up any legacy vault file for the same key
            DeleteVaultFile(key);
            return;
        }

        // For larger blobs (e.g., full OpenVPN .ovpn with inline certs), encrypt with Windows DPAPI (CurrentUser)
        byte[] protectedBytes = ProtectedData.Protect(plainBytes, AppEntropy, DataProtectionScope.CurrentUser);
        string path = GetVaultFilePath(key);
        Directory.CreateDirectory(_vaultDirectory);
        File.WriteAllBytes(path, protectedBytes);
        RestrictFileToCurrentUser(path);
    }

    /// <summary>
    /// Restricts NTFS file permissions strictly to the current Windows user SID so no other local account can read encrypted blobs.
    /// </summary>
    public static void RestrictFileToCurrentUser(string filePath)
    {
        try
        {
            var currentSid = WindowsIdentity.GetCurrent().User;
            if (currentSid is null || !File.Exists(filePath)) return;

            var fi = new FileInfo(filePath);
            var security = fi.GetAccessControl();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
            {
                security.RemoveAccessRuleSpecific(rule);
            }
            security.AddAccessRule(new FileSystemAccessRule(currentSid, FileSystemRights.FullControl, AccessControlType.Allow));
            fi.SetAccessControl(security);
        }
        catch
        {
            // Non-NTFS or restricted environment fallback — DPAPI CurrentUser encryption still protects content
        }
    }

    public string? GetSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;

        if (TryReadCredentialManager(key, out byte[]? credBytes) && credBytes is not null)
        {
            return Encoding.UTF8.GetString(credBytes);
        }

        string path = GetVaultFilePath(key);
        if (!File.Exists(path))
            return null;

        try
        {
            byte[] protectedBytes = File.ReadAllBytes(path);
            byte[] plainBytes = ProtectedData.Unprotect(protectedBytes, AppEntropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plainBytes);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public void DeleteSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        TryDeleteCredentialManager(key);
        DeleteVaultFile(key);
    }

    public bool ContainsSecret(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;

        if (TryReadCredentialManager(key, out _))
            return true;

        return File.Exists(GetVaultFilePath(key));
    }

    private string GetVaultFilePath(string key)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        string fileName = Convert.ToHexString(hash) + ".dpapi";
        return Path.Combine(_vaultDirectory, fileName);
    }

    private void DeleteVaultFile(string key)
    {
        string path = GetVaultFilePath(key);
        if (!File.Exists(path))
            return;

        try
        {
            // Overwrite before deleting
            long len = new FileInfo(path).Length;
            if (len > 0 && len < 10_000_000)
            {
                File.WriteAllBytes(path, new byte[len]);
            }
            File.Delete(path);
        }
        catch
        {
            // Best-effort secure delete
        }
    }

    private static bool TryWriteCredentialManager(string key, byte[] secretBytes)
    {
        IntPtr blobPtr = IntPtr.Zero;
        try
        {
            blobPtr = Marshal.AllocHGlobal(secretBytes.Length);
            Marshal.Copy(secretBytes, 0, blobPtr, secretBytes.Length);

            var cred = new NativeCredential
            {
                Type = 1, // CRED_TYPE_GENERIC
                TargetName = CredentialPrefix + key,
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = blobPtr,
                Persist = 2, // CRED_PERSIST_LOCAL_MACHINE
                UserName = Environment.UserName
            };

            return CredWriteW(ref cred, 0);
        }
        catch
        {
            return false;
        }
        finally
        {
            if (blobPtr != IntPtr.Zero)
            {
                // Zero native buffer
                Marshal.Copy(new byte[secretBytes.Length], 0, blobPtr, secretBytes.Length);
                Marshal.FreeHGlobal(blobPtr);
            }
        }
    }

    private static bool TryReadCredentialManager(string key, out byte[]? data)
    {
        data = null;
        IntPtr credPtr = IntPtr.Zero;
        try
        {
            if (!CredReadW(CredentialPrefix + key, 1, 0, out credPtr) || credPtr == IntPtr.Zero)
                return false;

            var cred = Marshal.PtrToStructure<NativeCredential>(credPtr);
            if (cred.CredentialBlob == IntPtr.Zero || cred.CredentialBlobSize == 0)
            {
                data = Array.Empty<byte>();
                return true;
            }

            data = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, data, 0, (int)cred.CredentialBlobSize);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (credPtr != IntPtr.Zero)
                CredFree(credPtr);
        }
    }

    private static void TryDeleteCredentialManager(string key)
    {
        try
        {
            CredDeleteW(CredentialPrefix + key, 1, 0);
        }
        catch
        {
            // Ignore if absent
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW([In] ref NativeCredential userCredential, [In] uint flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree([In] IntPtr cred);
}

