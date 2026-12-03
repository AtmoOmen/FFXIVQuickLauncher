using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using XIVLauncher.Accounts;
using XIVLauncher.Core;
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
    public void CreateDesktopShortcut()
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
            dialogService.ShowMessage
            (
                $"创建桌面快捷方式失败。\n{ex.Message}",
                "XIVLauncherCN (Soil)",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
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

    private static Bitmap BitmapSourceToBitmap
    (
        BitmapSource bitmapSource
    )
    {
        using var outputStream = new MemoryStream();

        BitmapEncoder encoder = new BmpBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmapSource));
        encoder.Save(outputStream);

        using var bitmap = new Bitmap(outputStream);
        return new Bitmap(bitmap);
    }

    private static void SaveAsIcon
    (
        Bitmap sourceBitmap,
        string filePath
    )
    {
        using var stream = new FileStream(filePath, FileMode.Create);

        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(1);
        stream.WriteByte(0);
        stream.WriteByte(1);
        stream.WriteByte(0);

        stream.WriteByte((byte)sourceBitmap.Width);
        stream.WriteByte((byte)sourceBitmap.Height);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(32);
        stream.WriteByte(0);

        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(0);

        stream.WriteByte(22);
        stream.WriteByte(0);
        stream.WriteByte(0);
        stream.WriteByte(0);

        sourceBitmap.Save(stream, ImageFormat.Png);

        var dataLength = stream.Length - 22;
        stream.Seek(14, SeekOrigin.Begin);
        stream.WriteByte((byte)dataLength);
        stream.WriteByte((byte)(dataLength >> 8));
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

        var iconFileName = $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.Account.ID)))}.ico";
        var iconPath     = Path.Combine(iconDirectory, iconFileName);
        SaveAsIcon(BitmapSourceToBitmap(bitmapSource), iconPath);
        return iconPath;
    }

    private XIVAccount FindTrackedAccount
    (
        XIVAccount account
    ) =>
        accountService.Accounts.First(existing => existing.ID == account.ID);
}
