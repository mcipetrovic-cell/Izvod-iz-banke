using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Izvod.Core;
using Microsoft.Win32;

namespace Izvod.Windows;

public static class AppPaths
{
    public static string Root { get; private set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Izvod");

    public static string Database => Path.Combine(Root, "izvod.db");
    public static string Archive => Path.Combine(Root, "Arhiva");
    public static string Logs => Path.Combine(Root, "Logs");
    public static string Secrets => Path.Combine(Root, "Kljucevi");

    /// <summary>За тестове.</summary>
    public static void OverrideRoot(string root) => Root = root;

    /// <summary>
    /// Прави фасциклу са ограниченим правима: само тренутни корисник, SYSTEM и администратори.
    /// </summary>
    public static void EnsureCreated()
    {
        var existed = Directory.Exists(Root);
        var di = Directory.CreateDirectory(Root);
        if (!existed)
        {
            try
            {
                var sec = new DirectorySecurity();
                sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                const InheritanceFlags inh = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                foreach (var sid in new[]
                         {
                             WindowsIdentity.GetCurrent().User!,
                             new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                             new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                         })
                    sec.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inh, PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(sec);
            }
            catch
            {
                // ако права не могу да се поставе, подаци су и даље шифровани (DPAPI)
            }
        }
        Directory.CreateDirectory(Archive);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Secrets);
    }
}

/// <summary>Шифровање везано за Windows налог корисника (DPAPI). Без лозинке у апликацији.</summary>
public static class Dpapi
{
    public static byte[] Protect(byte[] data, string purpose) =>
        ProtectedData.Protect(data, Encoding.UTF8.GetBytes("Izvod/" + purpose), DataProtectionScope.CurrentUser);

    public static byte[] Unprotect(byte[] data, string purpose) =>
        ProtectedData.Unprotect(data, Encoding.UTF8.GetBytes("Izvod/" + purpose), DataProtectionScope.CurrentUser);
}

/// <summary>Шифрована локална архива извода: Arhiva\гггг\мм\&lt;sha256&gt;.izv</summary>
public sealed class DpapiArchive : IArchive
{
    private readonly string _root;
    public DpapiArchive(string root) => _root = root;

    public string Save(StatementRecord r, byte[] data)
    {
        var dir = Path.Combine(_root, r.ReceivedAt.ToString("yyyy"), r.ReceivedAt.ToString("MM"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, r.Sha256 + ".izv");
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, Dpapi.Protect(data, "archive"));
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    public byte[]? Load(string? path)
    {
        if (path is null || !File.Exists(path)) return null;
        try { return Dpapi.Unprotect(File.ReadAllBytes(path), "archive"); }
        catch { return null; }
    }

    public void Delete(string? path)
    {
        if (path is not null && File.Exists(path)) File.Delete(path);
    }
}

/// <summary>Шифровано чување тајних података (Google клијент, токен за освежавање).</summary>
public static class SecretStore
{
    private static string PathOf(string name) => Path.Combine(AppPaths.Secrets, name + ".bin");

    public static void Write(string name, string? value)
    {
        var p = PathOf(name);
        if (value is null)
        {
            if (File.Exists(p)) File.Delete(p);
            return;
        }
        File.WriteAllBytes(p, Dpapi.Protect(Encoding.UTF8.GetBytes(value), "secret/" + name));
    }

    public static string? Read(string name)
    {
        var p = PathOf(name);
        if (!File.Exists(p)) return null;
        try { return Encoding.UTF8.GetString(Dpapi.Unprotect(File.ReadAllBytes(p), "secret/" + name)); }
        catch { return null; }
    }
}

/// <summary>Аутоматско покретање при пријави корисника у Windows (HKCU\...\Run).</summary>
public static class AutoStart
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "Izvod";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue(Name) is string s && s.Contains(Environment.ProcessPath ?? "Izvod.exe", StringComparison.OrdinalIgnoreCase);
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --tray");
        else k.DeleteValue(Name, throwOnMissingValue: false);
    }
}

public static class FileLog
{
    private static readonly object Lock = new();

    public static void Write(string text)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(AppPaths.Logs);
                File.AppendAllText(Path.Combine(AppPaths.Logs, $"izvod-{DateTime.Now:yyyyMMdd}.log"),
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch
        {
            // дневник никада не сме да заустави рад
        }
    }
}
