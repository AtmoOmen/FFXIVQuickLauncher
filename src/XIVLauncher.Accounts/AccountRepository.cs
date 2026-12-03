using Serilog;
using SQLite;
using XIVLauncher.Core;

namespace XIVLauncher.Accounts;

/// <summary>
///     账号数据库的持久化访问, 负责连接建立、表结构迁移与损坏文件隔离.
/// </summary>
public sealed class AccountRepository
{
    private readonly string databaseJournalPath;
    private readonly string databasePath;

    private SQLiteConnection? database;

    public AccountRepository
    (
        AppPaths paths
    )
    {
        databasePath        = paths.AccountsDatabasePath;
        databaseJournalPath = $"{databasePath}-journal";
    }

    private SQLiteConnection Database =>
        database ?? throw new InvalidOperationException("数据库尚未初始化");

    /// <summary>
    ///     打开数据库并按排序读取全部账号, 仅在数据库文件确实损坏时隔离备份后重建.
    /// </summary>
    public IReadOnlyList<XIVAccount> LoadAll()
    {
        try
        {
            SetupDB();
        }
        catch (Exception ex) when (IsDatabaseFileDamaged(ex))
        {
            Log.Error(ex, "账号数据库文件已损坏，隔离备份后重建");

            QuarantineDamagedDatabaseFile();
            SetupDB();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "账号数据库无法打开，现有文件保持不变");

            throw new InvalidOperationException(BuildDatabaseUnavailableMessage(ex), ex);
        }

        return [.. Database.Table<XIVAccount>().OrderBy(account => account.SortOrder).ThenBy(account => account.Index)];
    }

    /// <summary>
    ///     将单个账号写入数据库.
    /// </summary>
    public void Upsert
    (
        XIVAccount account
    ) =>
        Database.RunInTransaction
        (() =>
            {
                var record = Database.Table<XIVAccount>().FirstOrDefault(a => a.ID == account.ID);

                if (record == null)
                    Database.Insert(account);
                else
                    Database.Update(account);
            }
        );

    /// <summary>
    ///     在同一事务中写入多个账号.
    /// </summary>
    public void UpsertRange
    (
        IEnumerable<XIVAccount> accounts
    ) =>
        Database.RunInTransaction
        (() =>
            {
                foreach (var account in accounts)
                {
                    var record = Database.Table<XIVAccount>().FirstOrDefault(a => a.ID == account.ID);

                    if (record == null)
                        Database.Insert(account);
                    else
                        Database.Update(account);
                }
            }
        );

    /// <summary>
    ///     按账号 ID 删除数据库记录.
    /// </summary>
    public void Delete
    (
        string accountID
    ) =>
        Database.RunInTransaction
        (() =>
            {
                var record = Database.Table<XIVAccount>().FirstOrDefault(a => a.ID == accountID);

                if (record != null)
                    Database.Delete(record);
            }
        );

    /// <summary>
    ///     初始化数据库连接并执行表结构迁移.
    /// </summary>
    private void SetupDB()
    {
        database = new SQLiteConnection
        (
            databasePath,
            SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex
        );
        Database.CreateTable<XIVAccount>();
        MigrateAccountsTable();
    }

    /// <summary>
    ///     依次枚举异常及其内部异常.
    /// </summary>
    private static IEnumerable<Exception> EnumerateExceptionChain
    (
        Exception exception
    )
    {
        for (var current = exception; current != null; current = current.InnerException)
            yield return current;
    }

    /// <summary>
    ///     判断异常是否表明数据库文件本身已损坏.
    /// </summary>
    private static bool IsDatabaseFileDamaged
    (
        Exception exception
    ) =>
        EnumerateExceptionChain(exception)
            .Any(current => current is SQLiteException { Result: SQLite3.Result.NonDBFile or SQLite3.Result.Corrupt });

    /// <summary>
    ///     判断异常是否由 SQLite 运行库无法加载引起.
    /// </summary>
    private static bool IsSqliteRuntimeUnavailable
    (
        Exception exception
    ) =>
        EnumerateExceptionChain(exception)
            .Any(current => current is DllNotFoundException or BadImageFormatException or TypeInitializationException or FileLoadException);

    /// <summary>
    ///     构造数据库不可用时的用户提示, 明确说明数据库文件未被改动.
    /// </summary>
    private string BuildDatabaseUnavailableMessage
    (
        Exception exception
    )
    {
        if (IsSqliteRuntimeUnavailable(exception))
            return $"SQLite 运行库加载失败，账号数据库 {databasePath} 保持不变。{Environment.NewLine}"               +
                   "请检查安装目录中的 SQLite-net.dll、SQLitePCLRaw.batteries_v2.dll、SQLitePCLRaw.core.dll、" +
                   "SQLitePCLRaw.provider.e_sqlite3.dll 与 e_sqlite3.dll 是否完整，"                     +
                   "并确认安全软件或云同步软件未损坏或占用这些文件，之后修复或重新安装启动器。";

        return $"账号数据库 {databasePath} 无法打开，该文件保持不变。{Environment.NewLine}" + $"请关闭可能占用它的程序（例如云同步、备份工具或另一个启动器实例）后重试。{Environment.NewLine}" + $"{exception.Message}";
    }

    /// <summary>
    ///     关闭并释放当前数据库连接.
    /// </summary>
    private void CloseDatabase()
    {
        var connection = database;

        if (connection == null)
            return;

        database = null;

        try
        {
            connection.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "释放账号数据库连接失败");
        }
    }

    /// <summary>
    ///     将损坏的数据库文件改名留存, 不删除用户数据.
    /// </summary>
    private void QuarantineDamagedDatabaseFile()
    {
        CloseDatabase();

        if (!File.Exists(databasePath))
            return;

        var quarantinePath = $"{databasePath}.corrupt-{DateTime.Now:yyyyMMddHHmmssfff}";

        try
        {
            File.Move(databasePath, quarantinePath);

            if (File.Exists(databaseJournalPath))
                File.Move(databaseJournalPath, $"{quarantinePath}-journal");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException
            (
                $"账号数据库已损坏，但无法将其改名备份。请关闭可能占用 {databasePath} 的程序后重试。",
                ex
            );
        }

        Log.Warning("账号数据库已备份至 {QuarantinePath}", quarantinePath);
    }

    /// <summary>
    ///     为旧版数据库补齐缺失的列并将历史数据迁移到新列.
    /// </summary>
    private void MigrateAccountsTable()
    {
        var columns = Database.Query<SQLiteTableColumn>("PRAGMA table_info(\"XIVAccount\")")
                              .Select(column => column.name)
                              .ToHashSet(StringComparer.OrdinalIgnoreCase);

        EnsureColumn(columns, "DeviceProfileDeviceId",       "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(columns, "DeviceProfileMacAddress",     "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(columns, "DeviceProfileHostName",       "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(columns, "DeviceProfilePresetId",       "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(columns, "DeviceProfileDynamicEnabled", "INTEGER NOT NULL DEFAULT 0");
        var addedRotationColumn = EnsureColumn(columns, "IsDeviceProfileRotation", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumn(columns, "DeviceProfileRotationDays",          $"INTEGER NOT NULL DEFAULT {AccountService.DEFAULT_DEVICE_PROFILE_ROTATION_DAYS}");
        EnsureColumn(columns, "DeviceProfileLastGeneratedUtcTicks", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumn(columns, "WeGameTokenSecret",                  "TEXT");
        EnsureColumn(columns, "LoginSessionSecret",                 "TEXT");
        var addedWeGameLoginAccount = EnsureColumn(columns, "WeGameLoginAccount", "TEXT NOT NULL DEFAULT ''");
        var addedSortOrder          = EnsureColumn(columns, "SortOrder",          "INTEGER NOT NULL DEFAULT 0");

        if (addedRotationColumn && columns.Contains("DeviceProfileRotationMode"))
            Database.Execute("UPDATE \"XIVAccount\" SET \"IsDeviceProfileRotation\" = CASE WHEN \"DeviceProfileRotationMode\" = 0 THEN 1 ELSE 0 END");

        if (addedWeGameLoginAccount)
            Database.Execute("UPDATE \"XIVAccount\" SET \"WeGameLoginAccount\" = COALESCE(\"LoginAccount\", '') WHERE \"AccountType\" = 1");

        Database.Execute
        (
            "UPDATE \"XIVAccount\" SET \"WeGameLoginAccount\" = COALESCE(\"LoginAccount\", '') WHERE \"AccountType\" = 1 AND (\"WeGameLoginAccount\" IS NULL OR \"WeGameLoginAccount\" = '')"
        );

        if (addedSortOrder)
            Database.Execute("UPDATE \"XIVAccount\" SET \"SortOrder\" = COALESCE(\"index\", 0)");
    }

    private bool EnsureColumn
    (
        HashSet<string> columns,
        string          columnName,
        string          definition
    )
    {
        if (columns.Contains(columnName))
            return false;

        Database.Execute($"ALTER TABLE \"XIVAccount\" ADD COLUMN \"{columnName}\" {definition}");
        columns.Add(columnName);
        return true;
    }

    private sealed class SQLiteTableColumn
    {
        public string name { get; set; } = string.Empty;
    }
}
