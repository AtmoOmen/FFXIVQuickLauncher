namespace XIVLauncher.Accounts.Cred;

public interface ICredProvider
{
    Task<bool> IsSupported();

    Task ClearCache();

    Task<string?> Encrypt(string? text);

    Task<string?> Decrypt(string? text);
}
