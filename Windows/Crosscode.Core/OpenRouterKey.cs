using System.Runtime.InteropServices;
using System.Text;

namespace Crosscode.Core;

/// <summary>
/// Keeps the user's OpenRouter key in the Windows Credential Manager, where Windows stores passwords.
/// On other systems it is only kept in memory, which is enough for the tests.
/// </summary>
public sealed class OpenRouterKey
{
    public static readonly OpenRouterKey Shared = new("app.crosscode.Crosscode.openrouter");

    private const uint GenericCredential = 1;
    /// <summary>Stays after the user signs out of Windows, but does not follow them to other computers.</summary>
    private const uint KeepOnThisComputer = 2;
    private const int NotFound = 1168;
    private const string AccountName = "api-key";

    /// <summary>Stands in for the Credential Manager on other systems.</summary>
    private static readonly Dictionary<string, string> KeysInMemory = [];

    /// <summary>The Credential Manager finds an entry by this name.</summary>
    private readonly string service;
    private readonly Lock changeLock = new();
    private bool hasReadEntry;
    private string? knownKey;

    internal OpenRouterKey(string service)
    {
        this.service = service;
    }

    /// <summary>Null when the user has not added a key.</summary>
    public string? Read()
    {
        lock (changeLock)
        {
            if (!hasReadEntry)
            {
                knownKey = ReadEntry();
                hasReadEntry = true;
            }
            return knownKey;
        }
    }

    /// <summary>Replaces the key that was there before.</summary>
    public void Save(string key)
    {
        lock (changeLock)
        {
            WriteEntry(key);
            knownKey = key;
            hasReadEntry = true;
        }
    }

    public void Remove()
    {
        lock (changeLock)
        {
            DeleteEntry();
            knownKey = null;
            hasReadEntry = true;
        }
    }

    private string? ReadEntry()
    {
        if (!OperatingSystem.IsWindows())
        {
            lock (KeysInMemory)
            {
                return KeysInMemory.GetValueOrDefault(service);
            }
        }
        if (!CredRead(service, GenericCredential, 0, out IntPtr entry))
        {
            CheckError("read");
            return null;
        }
        try
        {
            Credential credential = Marshal.PtrToStructure<Credential>(entry);
            byte[] data = new byte[credential.DataLength];
            if (data.Length > 0)
            {
                Marshal.Copy(credential.Data, data, 0, data.Length);
            }
            return Encoding.UTF8.GetString(data);
        }
        finally
        {
            CredFree(entry);
        }
    }

    private void WriteEntry(string key)
    {
        if (!OperatingSystem.IsWindows())
        {
            lock (KeysInMemory)
            {
                KeysInMemory[service] = key;
            }
            return;
        }
        byte[] data = Encoding.UTF8.GetBytes(key);
        IntPtr dataCopy = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, dataCopy, data.Length);
            var credential = new Credential
            {
                Kind = GenericCredential,
                Name = service,
                Data = dataCopy,
                DataLength = (uint)data.Length,
                Storage = KeepOnThisComputer,
                AccountName = AccountName
            };
            if (!CredWrite(ref credential, 0))
            {
                CheckError("save");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(dataCopy);
        }
    }

    private void DeleteEntry()
    {
        if (!OperatingSystem.IsWindows())
        {
            lock (KeysInMemory)
            {
                KeysInMemory.Remove(service);
            }
            return;
        }
        if (!CredDelete(service, GenericCredential, 0))
        {
            CheckError("remove");
        }
    }

    /// <summary>Explains why the last call failed. A missing entry is not an error.</summary>
    private static void CheckError(string action)
    {
        int code = Marshal.GetLastPInvokeError();
        if (code == NotFound)
        {
            return;
        }
        string reason = Marshal.GetPInvokeErrorMessage(code);
        throw new CrosscodeError(
            $"Crosscode could not {action} your OpenRouter key in the Windows Credential Manager. {reason}");
    }

    /// <summary>The form of an entry, in the order that Windows expects (CREDENTIALW).</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags;
        public uint Kind;
        public string Name;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint DataLength;
        public IntPtr Data;
        public uint Storage;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? OtherName;
        public string AccountName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string name, uint kind, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string name, uint kind, uint flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr credential);
}
