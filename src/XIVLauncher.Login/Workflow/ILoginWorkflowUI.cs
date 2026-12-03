using XIVLauncher.Accounts;
using XIVLauncher.Login.Models;

namespace XIVLauncher.Login.Workflow;

public interface ILoginWorkflowUI
{
    void ShowQRCode(byte[] qrBytes);

    void ShowVerificationCode(string code);

    void ShowLoginMessage(string message);

    string? PromptTextInput(string text, string caption, string initialText);

    string? PromptCaptchaInput(LoginCaptchaChallenge challenge);

    NewAccountDeviceProfileChoice PromptNewAccountDeviceProfileChoice();

    NewAccountDeviceProfileChoice PromptQRCodeDeviceProfileChoice();

    bool ConfigureTemporaryAccountDeviceProfile(XIVAccount account, IDeviceProfileService deviceProfileService);

    void ShowError(string message);

    string? GetSavedWeGamePath();

    void SaveWeGamePath(string path);

    string? PromptWeGameInstallDirectory(string? currentPath);

    Task<bool> TryElevatedCopyVersionDLLAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken);
}
