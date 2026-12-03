namespace XIVLauncher.Accounts.Cred.Providers;

internal class NoCred : ICredProvider
{
    public string GetName() => "无加密";

    public string GetDescription() => string.Empty;

    public Task ClearCache() =>
        Task.CompletedTask;

    public Task<string?> Decrypt(string? text) =>
        Task.FromResult(text);

    public Task<string?> Encrypt(string? text) =>
        Task.FromResult(text);

    public Task<bool> IsSupported() =>
        Task.FromResult(true);

    public Task Unregister() =>
        Task.CompletedTask;
}
