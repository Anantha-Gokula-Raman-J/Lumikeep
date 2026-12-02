using Lumikeep.Core.Commands;
using Lumikeep.Core.Settings;

namespace Lumikeep.App.Services;

public sealed class PreferencesStore : IKeyValueStore
{
    public string? Get(string key) => Preferences.Default.Get<string?>(key, null);
    public void Set(string key, string? value)
    {
        if (value is null) Preferences.Default.Remove(key);
        else Preferences.Default.Set(key, value);
    }
}

/// <summary>Android Keystore / Windows DPAPI-backed secret storage via MAUI SecureStorage.</summary>
public sealed class SecureSecretStore : ISecretStore
{
    public Task<string?> GetAsync(string key) => SecureStorage.Default.GetAsync(key);

    public async Task SetAsync(string key, string? value)
    {
        if (value is null) SecureStorage.Default.Remove(key);
        else await SecureStorage.Default.SetAsync(key, value);
    }
}

/// <summary>UI services for the controller: confirmation dialogs and saving exports to the gallery / Pictures folder.</summary>
public sealed class MauiEditorHost : IEditorHost
{
    public async Task<bool> ConfirmAsync(string title, string message)
    {
        var page = Application.Current?.Windows.FirstOrDefault()?.Page;
        if (page is null) return false;
        return await MainThread.InvokeOnMainThreadAsync(() => page.DisplayAlertAsync(title, message, "Allow", "Cancel"));
    }

    public Task<string> SaveExportAsync(byte[] bytes, string fileName, string mimeType) => ExportSaver.SaveAsync(bytes, fileName, mimeType);
}

public static partial class ExportSaver
{
    public static partial Task<string> SaveAsync(byte[] bytes, string fileName, string mimeType);
}
