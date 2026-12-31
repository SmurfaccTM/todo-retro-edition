using System.IO;
using System.Security.Cryptography;
using System.Text;
using Google.Apis.Json;
using Google.Apis.Util.Store;

namespace RetroTodo.App.Sync;

/// <summary>Keeps the Google sign-in token in a file only this Windows user can decrypt.</summary>
public sealed class EncryptedTokenStore(string path) : IDataStore
{
    public Task StoreAsync<T>(string key, T value)
    {
        var plain = Encoding.UTF8.GetBytes(NewtonsoftJsonSerializer.Instance.Serialize(value));
        File.WriteAllBytes(path, ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser));
        return Task.CompletedTask;
    }

    public Task<T> GetAsync<T>(string key)
    {
        try
        {
            if (File.Exists(path))
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                return Task.FromResult(NewtonsoftJsonSerializer.Instance.Deserialize<T>(Encoding.UTF8.GetString(plain)));
            }
        }
        catch (CryptographicException)
        {
            // Written by another Windows user or damaged: ask to sign in again.
        }
        return Task.FromResult<T>(default!);
    }

    public Task DeleteAsync<T>(string key) => ClearAsync();

    public Task ClearAsync()
    {
        File.Delete(path);
        return Task.CompletedTask;
    }
}
