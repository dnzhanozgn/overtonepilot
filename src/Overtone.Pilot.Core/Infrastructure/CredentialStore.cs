using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Overtone.Pilot.Core.Infrastructure;

public interface ICredentialStore
{
    string? Read();
    void Save(string secret);
    void Delete();
}

/// <summary>Anahtar yalnız Windows Kimlik Bilgileri Yöneticisi'nde durur.</summary>
public sealed class WindowsCredentialStore(string target = "BeyondIQ Labs/Overtone Pilot/Claude API") : ICredentialStore
{
    public const string Gemini = "BeyondIQ Labs/Overtone Pilot/Gemini API";
    public const string Suno = "BeyondIQ Labs/Overtone Pilot/Suno";
    private const int Generic = 1, PersistLocalMachine = 2, NotFound = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);
    [DllImport("advapi32", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);
    [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32")]
    private static extern void CredFree(IntPtr buffer);

    public string? Read()
    {
        if (!CredRead(target, Generic, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<Credential>(p);
            return c.BlobSize == 0 ? null : Marshal.PtrToStringUni(c.Blob, c.BlobSize / 2);
        }
        finally { CredFree(p); }
    }

    public void Save(string secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential { Type = Generic, TargetName = target, BlobSize = bytes.Length, Blob = blob, Persist = PersistLocalMachine, UserName = "api-key" };
            if (!CredWrite(ref c, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length);
            Marshal.FreeHGlobal(blob);
            Array.Clear(bytes);
        }
    }

    public void Delete()
    {
        if (!CredDelete(target, Generic, 0) && Marshal.GetLastWin32Error() is var e and not NotFound) throw new Win32Exception(e);
    }
}
