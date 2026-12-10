using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace OpenSMB.Core.Security;

/// <summary>
/// Protects sensitive credential strings at rest using Windows DPAPI (LocalMachine scope).
/// </summary>
[SupportedOSPlatform("windows")]
public static class DpapiProtector
{
    private const string Prefix = "dpapi:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OpenSMB.CredentialStore.v1");

    private const int CryptProtectUiForbidden = 0x1;
    private const int CryptProtectLocalMachine = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static bool IsProtected(string? value) =>
        !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

    public static string Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return string.Empty;
        }

        if (IsProtected(plaintext))
        {
            return plaintext;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var inBlob = AllocBlob(plainBytes);
        var entropyBlob = AllocBlob(Entropy);
        var outBlob = new DataBlob();

        try
        {
            bool ok = CryptProtectData(
                ref inBlob,
                "OpenSMB",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectLocalMachine | CryptProtectUiForbidden,
                out outBlob);

            if (!ok)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI CryptProtectData failed.");
            }

            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return Prefix + Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            FreeBlob(inBlob);
            FreeBlob(entropyBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    public static string Unprotect(string? protectedValue)
    {
        if (string.IsNullOrWhiteSpace(protectedValue))
        {
            return string.Empty;
        }

        if (!IsProtected(protectedValue))
        {
            // Legacy plaintext fallback for seamless migration
            return protectedValue;
        }

        var raw = Convert.FromBase64String(protectedValue[Prefix.Length..]);
        var inBlob = AllocBlob(raw);
        var entropyBlob = AllocBlob(Entropy);
        var outBlob = new DataBlob();

        try
        {
            bool ok = CryptUnprotectData(
                ref inBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok)
            {
                throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI CryptUnprotectData failed.");
            }

            var plainBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            FreeBlob(inBlob);
            FreeBlob(entropyBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    private static DataBlob AllocBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeBlob(DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.pbData);
        }
    }
}
