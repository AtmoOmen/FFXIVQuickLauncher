namespace XIVLauncher.Accounts.Cred.Providers;

internal class NoCred : ICredProvider
{
    public Task ClearCache() =>
        Task.CompletedTask;

    public Task<string?> Decrypt(string? text) =>
        Task.FromResult(text);

    public Task<string?> Encrypt(string? text) =>
        Task.FromResult(text);

    public Task<bool> IsSupported() =>
        Task.FromResult(true);
}
