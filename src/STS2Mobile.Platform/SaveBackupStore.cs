using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace STS2Mobile.Platform;

/// <summary>What triggered a local save backup under <c>save-backups/</c>.</summary>
public enum SaveBackupKind
{
    Manual,
    BeforeCloudGet,
    BeforeCloudSend,
    BeforeSwitchToStable,
    BeforeSwitchToBeta,
    BeforeUnlockAll,
    BeforeModdedSync,
    BeforeRestore,
    BeforeImport,
    Other,
}

/// <summary>One restorable save backup on this device for a Steam account.</summary>
public sealed record SaveBackupEntry(
    string Id,
    DateTime CreatedUtc,
    SaveBackupKind Kind,
    int Files,
    int Profiles,
    int FinishedRuns,
    long TotalBytes,
    bool HasModded);

/// <summary>Outcome of restoring a local backup.</summary>
public sealed record RestoreResult(string RestoredId, string? SafetyBackupId, int FilesRestored);

/// <summary>
/// Lists, inspects, restores and deletes the dated save backups kept under <c>save-backups/</c>.
/// Every restore first copies the current live saves to a <c>-before-restore</c> safety backup so
/// restoring is always reversible, and preserves device-only settings files.
/// </summary>
public sealed class SaveBackupStore
{
    private const string BackupsFolder = "save-backups";
    private const string SavesFolder = "steam";
    private const string ModdedDirectory = "modded";
    internal static readonly string[] DeviceFiles = ["settings.save", "settings.save.backup"];
    private readonly string _userRoot;

    public SaveBackupStore(string userRoot) => _userRoot = Path.GetFullPath(userRoot);

    private string BackupsRoot => Path.Combine(_userRoot, BackupsFolder);

    /// <summary>All valid backups belonging to <paramref name="account"/>, newest first.</summary>
    public IReadOnlyList<SaveBackupEntry> List(string account)
    {
        ValidateAccount(account);
        if (!Directory.Exists(BackupsRoot)) return [];
        var entries = new List<SaveBackupEntry>();
        foreach (string directory in Directory.GetDirectories(BackupsRoot))
        {
            string id = Path.GetFileName(directory);
            if (id.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)) continue;
            if (Inspect(directory, id, account) is { } entry) entries.Add(entry);
        }
        return entries
            .OrderByDescending(entry => entry.CreatedUtc)
            .ThenByDescending(entry => entry.Id, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Creates an on-demand manual snapshot of <paramref name="account"/>'s live saves under
    /// <c>save-backups/&lt;stamp&gt;-manual</c>. Returns null when the account has no save files to back up.
    /// </summary>
    public SaveBackupEntry? CreateManualBackup(string account, DateTime utc)
    {
        ValidateAccount(account);
        string savesDir = Path.Combine(_userRoot, SavesFolder, account);
        if (!Directory.Exists(savesDir) || SummarizeAccountDirectory("check", utc, SaveBackupKind.Manual, savesDir) == null)
            return null;
        string? backupId = CreateAccountBackup(account, savesDir, "-manual", utc);
        return backupId == null ? null : Inspect(Path.Combine(BackupsRoot, backupId), backupId, account);
    }

    /// <summary>
    /// Restores <paramref name="backupId"/> for <paramref name="account"/> after backing up the
    /// current live saves to <c>&lt;stamp&gt;-before-restore</c>.
    /// </summary>
    public RestoreResult Restore(string account, string backupId, DateTime utc)
    {
        ValidateAccount(account);
        string backupDir = ResolveBackupDirectory(backupId);
        var entry = Inspect(backupDir, backupId, account)
            ?? throw new FileNotFoundException($"Save backup '{backupId}' was not found for this account.");

        string savesDir = Path.Combine(_userRoot, SavesFolder, account);
        string? safetyId = CreateAccountBackup(account, savesDir, "-before-restore", utc);
        int restored;
        switch (entry.Kind)
        {
            case SaveBackupKind.BeforeCloudSend:
                restored = RestoreCloudSendBackup(backupDir, account, savesDir);
                break;
            case SaveBackupKind.BeforeModdedSync:
                restored = RestoreModdedBackup(backupDir, Path.Combine(savesDir, ModdedDirectory));
                break;
            case SaveBackupKind.Manual:
            case SaveBackupKind.BeforeSwitchToStable:
            case SaveBackupKind.BeforeSwitchToBeta:
            case SaveBackupKind.BeforeUnlockAll:
            case SaveBackupKind.BeforeRestore:
            case SaveBackupKind.BeforeImport:
                restored = RestoreFullAccountDirectory(Path.Combine(backupDir, SavesFolder, account), savesDir);
                break;
            default:
                string nested = Path.Combine(backupDir, SavesFolder, account);
                string source = Directory.Exists(nested) ? nested : backupDir;
                restored = RestoreFullAccountDirectory(source, savesDir, skipImportManifest: true);
                break;
        }
        return new RestoreResult(backupId, safetyId, restored);
    }

    /// <summary>Deletes one validated backup folder under <c>save-backups/</c>.</summary>
    public void Delete(string backupId)
    {
        string backupDir = ResolveBackupDirectory(backupId);
        if (!Directory.Exists(backupDir)) throw new FileNotFoundException($"Save backup '{backupId}' does not exist.");
        Directory.Delete(backupDir, recursive: true);
    }

    public static string DescribeKind(SaveBackupKind kind) => kind switch
    {
        SaveBackupKind.Manual => "Manual backup",
        SaveBackupKind.BeforeCloudGet => "Before Cloud Get",
        SaveBackupKind.BeforeCloudSend => "Steam Cloud copy before Send",
        SaveBackupKind.BeforeSwitchToStable => "Before switch to Stable",
        SaveBackupKind.BeforeSwitchToBeta => "Before switch to Beta",
        SaveBackupKind.BeforeUnlockAll => "Before Unlock all",
        SaveBackupKind.BeforeModdedSync => "Before modded save sync",
        SaveBackupKind.BeforeRestore => "Before Restore",
        SaveBackupKind.BeforeImport => "Before save import",
        _ => "Save backup",
    };

    private SaveBackupEntry? Inspect(string directory, string id, string account)
    {
        var (createdUtc, kind) = ParseName(id, directory);
        if (kind == SaveBackupKind.BeforeCloudSend)
        {
            string manifestPath = Path.Combine(directory, "manifest.json");
            string filesDir = Path.Combine(directory, "files");
            if (!File.Exists(manifestPath) || !Directory.Exists(filesDir)) return null;
            if (!ManifestMatchesAccount(manifestPath, account)) return null;
            return SummarizeFiles(id, createdUtc, kind, filesDir, hasModded: false);
        }
        if (kind is SaveBackupKind.Manual or SaveBackupKind.BeforeSwitchToStable or SaveBackupKind.BeforeSwitchToBeta
            or SaveBackupKind.BeforeUnlockAll or SaveBackupKind.BeforeRestore or SaveBackupKind.BeforeImport)
        {
            string accountDir = Path.Combine(directory, SavesFolder, account);
            if (!Directory.Exists(accountDir)) return null;
            return SummarizeAccountDirectory(id, createdUtc, kind, accountDir);
        }
        if (kind == SaveBackupKind.BeforeModdedSync)
        {
            return SummarizeFiles(id, createdUtc, kind, directory, hasModded: true);
        }
        // BeforeCloudGet or Other: direct copy of steam/<account>/ with optional import-manifest.json
        string importManifest = Path.Combine(directory, "import-manifest.json");
        if (File.Exists(importManifest) && !ManifestMatchesAccount(importManifest, account)) return null;
        if (Directory.Exists(Path.Combine(directory, SavesFolder, account)))
            return SummarizeAccountDirectory(id, createdUtc, kind, Path.Combine(directory, SavesFolder, account));
        return SummarizeAccountDirectory(id, createdUtc, kind, directory);
    }

    private static SaveBackupEntry? SummarizeAccountDirectory(string id, DateTime createdUtc, SaveBackupKind kind, string accountDir)
    {
        var names = new List<string>();
        long bytes = 0;
        bool hasModded = false;
        foreach (string file in Directory.EnumerateFiles(accountDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(accountDir, file).Replace(Path.DirectorySeparatorChar, '/');
            if (rel == "import-manifest.json") continue;
            if (rel.StartsWith(ModdedDirectory + "/", StringComparison.OrdinalIgnoreCase))
            {
                hasModded = true;
                continue;
            }
            if (!SaveImportStore.IsImportable(rel)) continue;
            names.Add(rel);
            bytes += new FileInfo(file).Length;
        }
        if (names.Count == 0 && !hasModded) return null;
        var (profiles, runs) = SaveImportStore.Describe(names);
        return new SaveBackupEntry(id, createdUtc, kind, names.Count, profiles, runs, bytes, hasModded);
    }

    private static SaveBackupEntry? SummarizeFiles(string id, DateTime createdUtc, SaveBackupKind kind, string rootDir, bool hasModded)
    {
        var names = new List<string>();
        long bytes = 0;
        foreach (string file in Directory.EnumerateFiles(rootDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(rootDir, file).Replace(Path.DirectorySeparatorChar, '/');
            if (!SaveImportStore.IsImportable(rel)) continue;
            names.Add(rel);
            bytes += new FileInfo(file).Length;
        }
        if (names.Count == 0) return null;
        var (profiles, runs) = SaveImportStore.Describe(names);
        return new SaveBackupEntry(id, createdUtc, kind, names.Count, profiles, runs, bytes, hasModded);
    }

    private static (DateTime CreatedUtc, SaveBackupKind Kind) ParseName(string id, string directory)
    {
        DateTime created = Directory.GetCreationTimeUtc(directory);
        string suffix = "";
        if (id.Length >= 16 && DateTime.TryParseExact(id[..16], "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime parsed))
        {
            created = parsed;
            suffix = id[16..];
        }
        // Strip collision counter suffix like -2, -3 if present after the tag.
        string tag = StripNumericSuffix(suffix);
        SaveBackupKind kind = tag switch
        {
            "" => SaveBackupKind.BeforeCloudGet,
            "-manual" => SaveBackupKind.Manual,
            "-steam-cloud" => SaveBackupKind.BeforeCloudSend,
            "-before-stable" => SaveBackupKind.BeforeSwitchToStable,
            "-before-beta" => SaveBackupKind.BeforeSwitchToBeta,
            "-before-unlock-all" => SaveBackupKind.BeforeUnlockAll,
            "-before-restore" => SaveBackupKind.BeforeRestore,
            "-before-import" => SaveBackupKind.BeforeImport,
            "-modded" => SaveBackupKind.BeforeModdedSync,
            _ => SaveBackupKind.Other,
        };
        return (created, kind);
    }

    private static string StripNumericSuffix(string suffix)
    {
        if (suffix.Length == 0) return "";
        int dash = suffix.LastIndexOf('-');
        if (dash >= 0 && dash + 1 < suffix.Length && suffix[(dash + 1)..].All(char.IsAsciiDigit))
            return suffix[..dash];
        return suffix;
    }

    private static bool ManifestMatchesAccount(string manifestPath, string account)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            return doc.RootElement.TryGetProperty("account", out JsonElement prop) && prop.GetString() == account;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal string? CreateSafetyBackup(string account, DateTime utc, string tag)
    {
        ValidateAccount(account);
        return CreateAccountBackup(account, Path.Combine(_userRoot, SavesFolder, account), tag, utc);
    }

    private string? CreateAccountBackup(string account, string savesDir, string tag, DateTime utc)
    {
        if (!Directory.Exists(savesDir) || !Directory.EnumerateFiles(savesDir, "*", SearchOption.AllDirectories).Any())
            return null;
        string name = utc.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + tag;
        string target = SaveImportStore.UniqueDirectory(Path.Combine(BackupsRoot, name));
        string partial = target + ".partial";
        if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
        Directory.CreateDirectory(BackupsRoot);
        try
        {
            CopyTree(savesDir, Path.Combine(partial, SavesFolder, account));
            Directory.Move(partial, target);
            return Path.GetFileName(target);
        }
        catch
        {
            if (Directory.Exists(partial)) Directory.Delete(partial, recursive: true);
            throw;
        }
    }

    private static int RestoreFullAccountDirectory(string sourceDir, string targetSavesDir, bool skipImportManifest = false)
    {
        if (!Directory.Exists(sourceDir)) throw new DirectoryNotFoundException("Backup folder is missing.");
        // Preserve current device settings before replacing the account directory.
        var keptSettings = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string deviceFile in DeviceFiles)
        {
            string existing = Path.Combine(targetSavesDir, deviceFile);
            if (File.Exists(existing)) keptSettings[deviceFile] = File.ReadAllBytes(existing);
        }

        return RestoreStagedDirectory(targetSavesDir, staging =>
        {
            int count = 0;
            foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(sourceDir, file).Replace(Path.DirectorySeparatorChar, '/');
                if (skipImportManifest && rel == "import-manifest.json") continue;
                string dest = Path.Combine(staging, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest);
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
                if (SaveImportStore.IsImportable(rel)) count++;
            }
            foreach (var (deviceFile, bytes) in keptSettings)
                File.WriteAllBytes(Path.Combine(staging, deviceFile), bytes);
            return count;
        });
    }

    private static int RestoreModdedBackup(string sourceDir, string targetModdedDir) =>
        RestoreStagedDirectory(targetModdedDir, staging =>
        {
            int count = 0;
            foreach (string file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(sourceDir, file).Replace(Path.DirectorySeparatorChar, '/');
                string dest = Path.Combine(staging, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest);
                File.SetLastWriteTimeUtc(dest, File.GetLastWriteTimeUtc(file));
                count++;
            }
            return count;
        });

    private static int RestoreCloudSendBackup(string backupDir, string account, string targetSavesDir)
    {
        string manifestPath = Path.Combine(backupDir, "manifest.json");
        string filesDir = Path.Combine(backupDir, "files");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
        JsonElement root = doc.RootElement;
        if (root.GetProperty("account").GetString() != account)
            throw new InvalidDataException("This backup belongs to a different Steam account.");

        // Verify all backed-up cloud files before writing any of them.
        var verified = new List<(string Name, byte[] Content, long UnixTime)>();
        foreach (JsonElement entry in root.GetProperty("files").EnumerateArray())
        {
            string name = entry.GetProperty("name").GetString() ?? "";
            if (!SaveImportStore.IsImportable(name))
                throw new InvalidDataException("Backup manifest contains an invalid save path: " + name);
            string source = Path.Combine(filesDir, name);
            if (!File.Exists(source))
                throw new InvalidDataException("Backup file is missing: " + name);
            byte[] content = File.ReadAllBytes(source);
            if (content.LongLength != entry.GetProperty("size").GetInt64() ||
                !Convert.ToHexStringLower(SHA1.HashData(content)).Equals(entry.GetProperty("sha1").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Backup file does not match its manifest: " + name);
            long time = entry.TryGetProperty("time", out JsonElement t) ? t.GetInt64() : 0;
            verified.Add((name, content, time));
        }

        bool syncModded = Directory.Exists(Path.Combine(targetSavesDir, ModdedDirectory));
        return RestoreStagedDirectory(targetSavesDir, staging =>
        {
            if (Directory.Exists(targetSavesDir)) CopyTree(targetSavesDir, staging);
            if (syncModded) Directory.CreateDirectory(Path.Combine(staging, ModdedDirectory));
            foreach (var (name, content, unixTime) in verified)
            {
                string dest = Path.Combine(staging, name);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.WriteAllBytes(dest, content);
                if (unixTime > 0) File.SetLastWriteTimeUtc(dest, DateTimeOffset.FromUnixTimeSeconds(unixTime).UtcDateTime);
                if (syncModded && IsProfilePath(name))
                {
                    string moddedDest = Path.Combine(staging, ModdedDirectory, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(moddedDest)!);
                    File.WriteAllBytes(moddedDest, content);
                    if (unixTime > 0) File.SetLastWriteTimeUtc(moddedDest, DateTimeOffset.FromUnixTimeSeconds(unixTime).UtcDateTime);
                }
            }
            return verified.Count;
        });
    }

    internal static int RestoreStagedDirectory(string targetDir, Func<string, int> populateStaging, Action? beforeSwap = null)
    {
        string parent = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parent);
        string staging = targetDir + ".restore-staging";
        string previous = targetDir + ".restore-previous";
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        if (Directory.Exists(previous)) Directory.Delete(previous, recursive: true);

        try
        {
            Directory.CreateDirectory(staging);
            int count = populateStaging(staging);
            bool hadLive = Directory.Exists(targetDir);
            if (hadLive) Directory.Move(targetDir, previous);
            try
            {
                beforeSwap?.Invoke();
                Directory.Move(staging, targetDir);
            }
            catch
            {
                if (hadLive && Directory.Exists(previous) && !Directory.Exists(targetDir))
                    Directory.Move(previous, targetDir);
                throw;
            }
            if (Directory.Exists(previous)) Directory.Delete(previous, recursive: true);
            return count;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static bool IsProfilePath(string name) =>
        name.Split('/')[0] is var first &&
        (first == "profile.save" || first.Length > 7 && first.StartsWith("profile", StringComparison.Ordinal) && first[7..].All(char.IsAsciiDigit));

    private static void CopyTree(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
        }
    }

    private string ResolveBackupDirectory(string backupId)
    {
        if (string.IsNullOrWhiteSpace(backupId) || backupId.Contains('/') || backupId.Contains('\\') || backupId is "." or ".." || backupId.Contains(".."))
            throw new ArgumentException("Invalid backup identifier.", nameof(backupId));
        string full = Path.GetFullPath(Path.Combine(BackupsRoot, backupId));
        string rootWithSep = Path.GetFullPath(BackupsRoot) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSep, StringComparison.Ordinal))
            throw new ArgumentException("Backup path escapes the backups directory.", nameof(backupId));
        return full;
    }

    private static void ValidateAccount(string account)
    {
        if (account.Length == 0 || !account.All(char.IsAsciiDigit))
            throw new ArgumentException("A Steam account id is a number.", nameof(account));
    }
}
