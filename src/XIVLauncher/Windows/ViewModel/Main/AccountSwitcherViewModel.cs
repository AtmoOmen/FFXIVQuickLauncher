using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Accounts;
using XIVLauncher.Core;
using XIVLauncher.Windows.Dialogs;
using XIVLauncher.Windows.Services;
using XIVLauncher.Windows.ViewModel.Main.Models;

namespace XIVLauncher.Windows.ViewModel.Main;

internal sealed partial class AccountSwitcherViewModel : ObservableObject
{
    public ObservableCollection<AccountSwitcherEntry> Entries { get; } = [];

    public event Action<string>? AccountRemoved;

    [ObservableProperty]
    public partial bool IsSearchMode { get; set; }

    partial void OnIsSearchModeChanged
    (
        bool value
    )
    {
        if (!value)
            SearchText = string.Empty;
    }

    [ObservableProperty]
    public partial string SearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAccounts))]
    public partial int AccountCount { get; private set; }

    public bool HasAccounts => AccountCount > 0;

    [ObservableProperty]
    public partial bool IsEmpty { get; private set; }

    [ObservableProperty]
    public partial string EmptyStateText { get; private set; } = "暂无已保存账号";

    partial void OnSearchTextChanged
    (
        string value
    ) =>
        ApplySearchFilter(value);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedAccountPasswordNotSaved))]
    [NotifyCanExecuteChangedFor(nameof(CreateDesktopShortcutCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveAccountCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetProfilePictureCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfigureDeviceProfileCommand))]
    public partial AccountSwitcherEntry? SelectedEntry { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedAccountPasswordNotSaved))]
    [NotifyCanExecuteChangedFor(nameof(CreateDesktopShortcutCommand))]
    [NotifyCanExecuteChangedFor(nameof(RemoveAccountCommand))]
    [NotifyCanExecuteChangedFor(nameof(SetProfilePictureCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfigureDeviceProfileCommand))]
    public partial AccountSwitcherEntry? ContextEntry { get; set; }

    public bool IsSelectedAccountPasswordNotSaved
    {
        get => ActiveEntry != null && !HasSavedSecret(ActiveEntry.Account);
        set
        {
            var activeEntry = ActiveEntry;
            if (activeEntry == null)
                return;

            var selectedAccountID = SelectedEntry?.Account.ID;
            var account           = FindTrackedAccount(activeEntry.Account);
            account.QuickLoginEnabled = !value;

            if (value)
            {
                account.SdoPassword            = string.Empty;
                account.WeGameQuickLoginSecret = null;
            }

            accountService.Save();
            RefreshEntries(selectedAccountID);
        }
    }

    private AccountSwitcherEntry? ActiveEntry => ContextEntry ?? SelectedEntry;

    private readonly IAccountService  accountService;
    private readonly AppPaths         appPaths;
    private readonly IDialogService   dialogService;
    private readonly IShortcutService shortcutService;
    private readonly Action?          requestClose;

    public AccountSwitcherViewModel
    (
        IAccountService  accountService,
        IDialogService   dialogService,
        IShortcutService shortcutService,
        AppPaths         appPaths,
        Action?          requestClose = null
    )
    {
        this.accountService  = accountService;
        this.dialogService   = dialogService;
        this.shortcutService = shortcutService;
        this.appPaths        = appPaths;
        this.requestClose    = requestClose;

        RefreshEntries();
    }

    [RelayCommand(CanExecute = nameof(CanOperateActiveEntry))]
    public async Task CreateDesktopShortcutAsync()
    {
        var activeEntry = ActiveEntry;
        if (activeEntry == null)
            return;

        try
        {
            var iconPath     = ResolveShortcutIconPath(activeEntry);
            var launcherPath = AppPaths.ResolveExecutablePath();
            var desktop      = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            shortcutService.CreateShortcut
            (
                desktop,
                $"XIVLauncherCN - {activeEntry.Account.UserName}",
                launcherPath,
                $"使用“{activeEntry.Account.UserName}”账号启动 XIVLauncher。",
                iconPath,
                $"--account={activeEntry.Account.ID}"
            );
        }
        catch (Exception ex)
        {
            await dialogService.ShowErrorAsync($"{DialogMessages.CREATE_SHORTCUT_FAILED}\n{ex.Message}").ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(CanOperateActiveEntry))]
    public void RemoveAccount()
    {
        var activeEntry = ActiveEntry;
        if (activeEntry == null)
            return;

        var removedUserName   = activeEntry.Account.UserName;
        var selectedAccountID = SelectedEntry?.Account.ID;
        AccountSwitcherEntry.RemoveCustomProfileImage(activeEntry.Account);
        accountService.RemoveAccount(activeEntry.Account);
        RefreshEntries
        (
            selectedAccountID == activeEntry.Account.ID ?
                null :
                selectedAccountID
        );
        AccountRemoved?.Invoke(removedUserName);
    }

    [RelayCommand(CanExecute = nameof(CanOperateActiveEntry))]
    public void SetProfilePicture()
    {
        var selectedEntry = ActiveEntry;
        if (selectedEntry == null)
            return;

        requestClose?.Invoke();

        if (!dialogService.ShowProfilePictureInput(selectedEntry.Account, out var profileImagePath))
            return;

        var account = FindTrackedAccount(selectedEntry.Account);

        if (string.IsNullOrWhiteSpace(profileImagePath))
            AccountSwitcherEntry.RemoveCustomProfileImage(account);
        else
            AccountSwitcherEntry.SaveCustomProfileImage(account, profileImagePath);

        accountService.Save();

        RefreshEntries(SelectedEntry?.Account.ID);
    }

    [RelayCommand(CanExecute = nameof(CanOperateActiveEntry))]
    public void ConfigureDeviceProfile()
    {
        var selectedEntry = ActiveEntry;
        if (selectedEntry == null)
            return;

        var account = FindTrackedAccount(selectedEntry.Account);
        requestClose?.Invoke();
        var changed = dialogService.ShowAccountDeviceProfileSettings(account);
        if (changed)
            RefreshEntries(SelectedEntry?.Account.ID);
    }

    private bool CanOperateActiveEntry() => ActiveEntry != null;

    public void RefreshEntries
    (
        string? selectedAccountID          = null,
        bool    useCurrentAccountSelection = true
    )
    {
        ContextEntry = null;
        if (useCurrentAccountSelection)
            selectedAccountID ??= SelectedEntry?.Account.ID;
        if (string.IsNullOrWhiteSpace(selectedAccountID) && useCurrentAccountSelection && accountService.HasCurrentAccountSelection)
            selectedAccountID = accountService.CurrentAccountID;

        Entries.Clear();

        foreach (var account in accountService.Accounts)
        {
            var entry = new AccountSwitcherEntry { Account = account };

            try
            {
                entry.UpdateProfileImage();
            }
            catch
            {
                // ignored
            }

            Entries.Add(entry);
        }

        SelectedEntry = string.IsNullOrWhiteSpace(selectedAccountID) ?
                            null :
                            Entries.FirstOrDefault(entry => entry.Account.ID == selectedAccountID);

        ApplySearchFilter(SearchText);
    }

    /// <summary>根据 SearchText 过滤 Entries 的默认视图</summary>
    private void ApplySearchFilter
    (
        string? searchText
    )
    {
        var view = CollectionViewSource.GetDefaultView(Entries);

        if (string.IsNullOrWhiteSpace(searchText))
        {
            view.Filter = null;
            UpdateEmptyState(view);
            return;
        }

        var keyword = searchText.Trim();
        view.Filter = obj =>
            obj is AccountSwitcherEntry entry &&
            ((!string.IsNullOrEmpty(entry.Account.UserName) &&
              entry.Account.UserName.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
             (!string.IsNullOrEmpty(entry.Account.UserDefinedName) &&
              entry.Account.UserDefinedName.Contains(keyword, StringComparison.OrdinalIgnoreCase)));

        UpdateEmptyState(view);
    }

    private void UpdateEmptyState
    (
        ICollectionView view
    )
    {
        AccountCount = Entries.Count;
        IsEmpty      = view.IsEmpty;
        EmptyStateText = Entries.Count == 0 ?
                             "暂无已保存账号" :
                             "未找到匹配账号";
    }

    public XIVAccount? SelectCurrentAccount() =>
        SelectedEntry?.Account;

    public void MoveEntry
    (
        int fromIndex,
        int toIndex
    )
    {
        if (fromIndex == toIndex || fromIndex < 0 || toIndex < 0 || fromIndex >= Entries.Count || toIndex >= Entries.Count)
            return;

        accountService.MoveAccount(fromIndex, toIndex);
        Entries.Move(fromIndex, toIndex);
        SelectedEntry = Entries[toIndex];
    }

    private static bool HasSavedSecret
    (
        XIVAccount account
    ) =>
        account.QuickLoginEnabled                                  ||
        !string.IsNullOrWhiteSpace(account.SdoPassword)            ||
        !string.IsNullOrWhiteSpace(account.WeGameQuickLoginSecret) ||
        !string.IsNullOrWhiteSpace(account.SdoQuickLoginSecret);

    private const int MAX_ICON_SIZE   = 256;
    private const int ICO_HEADER_SIZE = 22;

    private static BitmapSource NormalizeIconBitmap
    (
        BitmapSource bitmapSource
    )
    {
        var width  = bitmapSource.PixelWidth;
        var height = bitmapSource.PixelHeight;
        var side   = Math.Min(width, height);
        BitmapSource square = bitmapSource;

        if (width != height)
        {
            var cropRect = new Int32Rect((width - side) / 2, (height - side) / 2, side, side);
            square = new CroppedBitmap(bitmapSource, cropRect);
            square.Freeze();
        }

        if (side <= MAX_ICON_SIZE)
            return square;

        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);

        using (var context = visual.RenderOpen())
            context.DrawImage(square, new Rect(0, 0, MAX_ICON_SIZE, MAX_ICON_SIZE));

        var resized = new RenderTargetBitmap(MAX_ICON_SIZE, MAX_ICON_SIZE, 96, 96, PixelFormats.Pbgra32);
        resized.Render(visual);
        resized.Freeze();
        return resized;
    }

    private static string SaveAsIcon
    (
        BitmapSource bitmapSource,
        string       iconDirectory,
        string       accountKey
    )
    {
        var normalized = NormalizeIconBitmap(bitmapSource);
        var dimension  = normalized.PixelWidth;

        byte[] pngBytes;

        using (var pngStream = new MemoryStream())
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(normalized));
            encoder.Save(pngStream);
            pngBytes = pngStream.ToArray();
        }

        var contentHash = Convert.ToHexString(SHA256.HashData(pngBytes))[..8];
        var iconPath    = Path.Combine(iconDirectory, $"{accountKey}-{contentHash}.ico");

        foreach (var existingFile in Directory.GetFiles(iconDirectory, $"{accountKey}*.ico"))
        {
            if (string.Equals(existingFile, iconPath, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                File.Delete(existingFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // ignored
            }
        }

        var sizeByte = dimension >= MAX_ICON_SIZE ? (byte)0 : (byte)dimension;
        var header   = new byte[ICO_HEADER_SIZE];
        header[2]  = 1;
        header[4]  = 1;
        header[6]  = sizeByte;
        header[7]  = sizeByte;
        header[10] = 1;
        header[12] = 32;
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(14, 4), checked((uint)pngBytes.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(18, 4), ICO_HEADER_SIZE);

        using (var stream = File.Create(iconPath))
        {
            stream.Write(header);
            stream.Write(pngBytes);
        }

        return iconPath;
    }

    private string ResolveShortcutIconPath
    (
        AccountSwitcherEntry entry
    )
    {
        var launcherPath = AppPaths.ResolveExecutablePath();

        if (!AccountSwitcherEntry.TryGetCustomProfileImagePath(entry.Account, out var customProfileImagePath))
            return launcherPath;

        if (string.Equals(Path.GetExtension(customProfileImagePath), ".ico", StringComparison.OrdinalIgnoreCase))
            return customProfileImagePath;

        if (entry.ProfileImage is not BitmapSource bitmapSource)
            return launcherPath;

        var iconDirectory = Path.Combine(appPaths.RoamingPath, "profileIcons");
        Directory.CreateDirectory(iconDirectory);

        var accountKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Account.ID)));
        return SaveAsIcon(bitmapSource, iconDirectory, accountKey);
    }

    private XIVAccount FindTrackedAccount
    (
        XIVAccount account
    ) =>
        accountService.Accounts.First(existing => existing.ID == account.ID);
}
