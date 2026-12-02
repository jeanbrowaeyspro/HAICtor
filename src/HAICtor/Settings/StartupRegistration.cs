using Microsoft.Win32;

namespace HAICtor.Settings;

/// <summary>
/// Démarrage de HAICtor avec Windows : valeur "HAICtor" sous HKCU\Software\Microsoft\Windows\CurrentVersion\Run,
/// chemin de l'exe entre guillemets. Le registre fait foi (la désinstallation retire la valeur).
/// La clé est injectable pour que les tests n'écrivent jamais dans la vraie clé Run.
/// </summary>
public sealed class StartupRegistration
{
    public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "HAICtor";

    private readonly string _keyPath;
    private readonly string _valueName;

    public StartupRegistration(string keyPath = RunKeyPath, string valueName = DefaultValueName)
    {
        _keyPath = keyPath;
        _valueName = valueName;
    }

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
            return key?.GetValue(_valueName) is string { Length: > 0 };
        }
    }

    /// <summary>Active ou retire le démarrage avec Windows pour l'exe donné (l'exe courant par défaut).</summary>
    public void Set(bool enabled, string? exePath = null)
    {
        if (enabled)
        {
            var path = exePath ?? Environment.ProcessPath
                ?? throw new InvalidOperationException("Chemin de l'exécutable inconnu.");
            using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
            key.SetValue(_valueName, $"\"{path}\"", RegistryValueKind.String);
        }
        else
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
            key?.DeleteValue(_valueName, throwOnMissingValue: false);
        }
    }
}
