using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using STS2Mobile.GamePatcher;
using STS2Mobile.Launcher;
using STS2Mobile.Platform;

namespace STS2Mobile.FullGame;

public partial class Launcher
{
    private bool _modPicking;
    private bool _modInstalling;
    private bool _modsPrepared;
    private string? _modRefusal;
    private Action<bool>? _modAnswer;
    private TaskCompletionSource<bool>? _modQuestion;
    // Mods added, deleted or switched since this launch: preparation picks them up when the app opens again.
    private readonly HashSet<string> _modsChanged = new(StringComparer.Ordinal);
    private bool _modsSwitchChanged;
    private static string ModInputs => ProjectSettings.GlobalizePath("user://" + ModPackageImport.FolderName);

    private const string ModChangesReopen = "Your mod changes take effect when the app opens again.\nClose the app and open it again from the Home Screen.";

    /// <summary>Changes saved for the next launch, which this launch's game would not have.</summary>
    private bool ModChangesPending => _modsChanged.Count > 0 || _modsSwitchChanged;

    private void WireMods()
    {
        _view.ModsRequested += () => ShowMods();
        _view.ModImportRequested += PickMod;
        _view.ModDeleteRequested += id => DeleteModAsync(id).FireAndForget("Delete mod");
        _view.ModSwitchRequested += id => SwitchModAsync(id).FireAndForget("Switch mod");
        _view.ModDependenciesRequested += id => EnableDependenciesAsync(id).FireAndForget("Enable mod dependencies");
        _view.ModChangesApplyRequested += () => ShowReopen(ModChangesReopen);
        _view.GameLogShareRequested += ShareGameLog;
        WireWorkshop();
    }

    /// <summary>
    /// This launch's mods choice, as the assembly hook set it. After a start with mods that stopped before the main menu, the player
    /// may play this launch without mods, as with the game's -nomods; the saved switch stays as it is.
    /// </summary>
    private async Task<string> ModsForThisStartAsync()
    {
        string choice = OS.GetEnvironment("STS2_MODS");
        if (choice != "1" || ModStartRecord.Read(LauncherFolder)?.StopSummary is not { } stopped) return choice;
        bool withoutMods = await AskModAsync(stopped + " Play this time without mods? Your mods stay installed and the Mods screen says what each one did.",
            "Play without mods", "Play with mods", canGoBack: false);
        GD.Print($"Last start with mods stopped before the main menu; this start is {(withoutMods ? "without" : "with")} mods.");
        _view.ShowWorking("Preparing the game...");
        return withoutMods ? "0" : choice;
    }

    /// <summary>
    /// This launch's game loads a mod with code. Read once, after preparation: a change to the mods takes effect only after reopening.
    /// Mods that cannot be read count as code, which keeps the sign-in out of the game.
    /// </summary>
    private static bool CodeModsInThisLaunch()
    {
        if (!ModLaunchSettings.Enabled) return false;
        try { return ModLibrary.AnyCodeOn(ModInputs, ModSelectionSettings.Read(LauncherFolder)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return true; }
    }

    /// <summary>What to say when a code mod could read the Steam sign-in without a prompt: the lock is wanted, but this device has no passcode.</summary>
    private string? SignInNote(bool anyCode) => anyCode && _login.HasStoredCredentials && _login.LockToken && !_login.TokenLocked ? ModSignIn.NoPasscodeFor(LauncherTheme.DeviceNoun()) : null;

    private void ShowMods(int? preserveScroll = null)
    {
        _view.Step = null;
        _settled = true;
        LeaveSubScreens();
        _workshopItem = null;
        bool enabled = ModLaunchSettings.Read(LauncherFolder);
        try
        {
            ModPackageImport.Recover(ModInputs);
            var selection = ModSelectionSettings.Read(LauncherFolder);
            var lastStart = ModStartRecord.Read(LauncherFolder);
            var offInGame = TryAccountId() is { } account ? GameModList.OffInGame(ProjectSettings.GlobalizePath("user://"), account) : null;
            var items = ModLibrary.Read(ModInputs, selection, ModLaunchSettings.Enabled, _modsPrepared, _modsChanged, Installed?.Version, lastStart, offInGame);
            _view.ShowMods(items, enabled, ModChangesPending, _modRefusal, canGoBack: _modRefusal == null, fromWorkshop: selection.Workshop.Count > 0,
                lastStartStopped: lastStart?.StopSummary, lastStartRefused: lastStart?.UnnamedRefusalSummary,
                canShareLog: ShareSheet.Available && GameLog.HasLastLaunch(ProjectSettings.GlobalizePath("user://")), signInNote: SignInNote(items.Any(item => item.HasCode)),
                preserveScroll: preserveScroll);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _view.SetNotice(Notice.Failure("Mods unavailable", "The imported files could not be read: " + error.Message));
            _view.ShowMods([], enabled, ModChangesPending, _modRefusal, canGoBack: _modRefusal == null);
        }
    }

    private void ShareGameLog()
    {
        _view.SetNotice(null);
        try
        {
            string? copy = GameLog.CopyForSharing(ProjectSettings.GlobalizePath("user://"), Path.Combine(Path.GetTempPath(), "shared-log"));
            bool shown = copy != null && ShareSheet.Open(copy);
            GD.Print(shown ? $"Share sheet opened for {Path.GetFileName(copy)}." : "Game log not shared: the share sheet could not be shown.");
            if (!shown) _view.SetNotice(Notice.Failure("Log not shared", "The share sheet could not be shown. Try again."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _view.SetNotice(Notice.Failure("Log not shared", "The log could not be copied: " + error.Message));
        }
    }

    private async Task SwitchModAsync(string id)
    {
        if (_modInstalling || _modPicking) return;
        int scroll = _view.ScrollPosition;
        _modInstalling = true;
        _view.SetNotice(null);
        try
        {
            var selection = ModSelectionSettings.Read(LauncherFolder);
            bool on = !selection.IsEnabled(id);
            selection.WithEnabled(id, on).Write(LauncherFolder);
            _modsChanged.Add(id);
            GD.Print($"Mod {id} saved {(on ? "on" : "off")}; applies after reopening.");
            if (on) await CheckModsAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _view.SetNotice(Notice.Failure("Mod unchanged", "The choice could not be saved: " + error.Message));
        }
        finally { _modInstalling = false; }
        ShowMods(preserveScroll: scroll);
    }

    /// <summary>Turns on every installed mod that <paramref name="id"/> needs, directly or through another.</summary>
    private async Task EnableDependenciesAsync(string id)
    {
        if (_modInstalling || _modPicking) return;
        int scroll = _view.ScrollPosition;
        _modInstalling = true;
        _view.SetNotice(null);
        try
        {
            var selection = ModSelectionSettings.Read(LauncherFolder);
            var disabled = ModDiagnostics.EnableRequiredDependencies(ModLibrary.Manifests(ModInputs), selection.DisabledIds, id);
            var turnedOn = selection.DisabledIds.Except(disabled).ToArray();
            selection.WithDisabledIds(disabled).Write(LauncherFolder);
            _modsChanged.UnionWith(turnedOn);
            GD.Print($"Mods turned on for {id}: {string.Join(", ", turnedOn)}.");
            await CheckModsAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            _view.SetNotice(Notice.Failure("Mods unchanged", "The choice could not be saved: " + error.Message));
        }
        finally { _modInstalling = false; }
        ShowMods(preserveScroll: scroll);
    }

    /// <summary>
    /// Checks the mods that will be on as the next launch's preparation does, so a mod it refuses is named now rather than after
    /// reopening. Needs the game's own files; without them preparation says so later.
    /// </summary>
    private async Task CheckModsAsync()
    {
        if (_noGameReason != null) return;
        _view.ShowWorking("Checking the mods against the game...");
        var selection = ModSelectionSettings.Read(LauncherFolder);
        string game = GamePreparation.GameFolderOnDisk;
        try
        {
            string? refusal = await Task.Run(() => GameAssemblyPreparation.ForApp(game, includeImportedMods: true, selection: selection).CheckMods());
            GD.Print("Mod check: ", refusal ?? "the mods can be prepared.");
            if (refusal != null) _view.SetNotice(Notice.Failure("Mod cannot be prepared", refusal));
        }
        catch (Exception error)
        {
            GD.PushError("Mod check failed: " + error);
        }
    }

    private void PickMod()
    {
        if (_modPicking || _modInstalling || _savePicking || _saveImporting) return;
        _view.SetNotice(null);
        if (!FilesPicker.Open())
        {
            _view.SetNotice(Notice.Failure("Import not started", "The Files picker could not be opened. Try again."));
            return;
        }
        _modPicking = true;
    }

    /// <summary>
    /// The launcher is on a screen the player can leave, with nothing under way, so a zip from Open In or the Share Sheet can be imported
    /// now. Until then it waits in <c>native/mod_import.mm</c>; once the game is running, the game's Mods screen flow takes it.
    /// </summary>
    private bool TakesIncomingMods => _settled && !_gameStarted && _attempt == null && _workshopAttempt == null && !_modInstalling && !_savePicking && !_saveImporting && FilesPicker.Available;

    public override void _Process(double delta)
    {
        PollAppearance(delta);
        if (!_modPicking && !_savePicking && !TakesIncomingMods) return;
        var result = FilesPicker.Poll(out string? path);
        if (result == FilesPickerResult.Nothing) return;
        if (_savePicking)
        {
            _savePicking = false;
            if (result == FilesPickerResult.Picked)
            {
                RunAsync(null, "", _ => Task.CompletedTask, attempt => ImportSavesAsync(path!, attempt)).FireAndForget("Import saves");
            }
            else if (result == FilesPickerResult.Failed)
            {
                _view.SetNotice(Notice.Failure("Saves not imported", "The chosen file could not be read. Try choosing it again."));
                OpenBackupsAsync(preserveNotice: true).FireAndForget("Save backups");
            }
            return;
        }
        bool picking = _modPicking;
        _modPicking = false;
        if (result == FilesPickerResult.Picked)
        {
            if (!picking) GD.Print("Mod zip received from another app.");
            ImportModAsync(path!).FireAndForget("Import mod");
        }
        else if (result == FilesPickerResult.Failed)
        {
            _view.SetNotice(Notice.Failure("Mod not imported", picking ? "The chosen file could not be read. Try choosing it again." : "The zip from the other app could not be read. Try opening it again."));
            ShowMods();
        }
        else if (picking) ShowMods();
    }

    private async Task ImportModAsync(string archive)
    {
        _modInstalling = true;
        try
        {
            string inputs = ModInputs;
            _view.ShowWorking("Checking the mod's zip...");
            if (await PickedModImport.InstallAsync(archive, inputs, ConfirmModAsync) is not { } result) { ShowMods(); return; }
            GD.Print($"Mod import {result.Status}: {result.Message}");
            if (result.Status == ModImportStatus.Installed)
            {
                var selection = ModSelectionSettings.Read(LauncherFolder).Added(result.Ids);
                selection.Write(LauncherFolder);
                _modsChanged.UnionWith(result.Ids);
                _view.SetNotice(Notice.Success(result.Ids.Count == 1 ? "Mod added" : "Mods added", result.Message));
                if (result.Ids.Any(id => selection.IsEnabled(id) && File.Exists(Path.Combine(inputs, id, id + ".dll")))) await CheckModsAsync();
            }
            else _view.SetNotice(Notice.Failure("Mod not imported", result.Message));
            ShowMods();
        }
        catch (Exception error)
        {
            GD.PushError("Mod import failed: " + error);
            _view.SetNotice(Notice.Failure("Mod not imported", "The zip could not be imported: " + error.Message));
            ShowMods();
        }
        finally
        {
            _modInstalling = false;
            if (PickedModImport.Discard(archive) is { } why) GD.PushWarning("Picked mod copy not removed: " + why);
        }
    }

    /// <summary>Asks before a mod with code is added or a mod is replaced, then says what happens next.</summary>
    private async Task<bool> ConfirmModAsync(ModImportResult question)
    {
        if (question.Status == ModImportStatus.NeedsRelayConfirmation)
        {
            bool allow = await AskModAsync(question.Message, "Allow relay", "Keep relay off");
            _view.ShowWorking("Adding the mod...");
            return allow;
        }
        bool code = question.Status == ModImportStatus.NeedsCodeConfirmation;
        bool several = question.Ids.Count > 1;
        if (!await AskModAsync(code ? question.Message + (SignInNote(true) is { } note ? " " + note : "") : question.Message + " Your saves are kept.",
            code ? (several ? "Add code mods" : "Add code mod") : (several ? "Replace mods" : "Replace mod"))) return false;
        _view.ShowWorking(code ? (several ? "Adding the mods..." : "Adding the mod...") : (several ? "Replacing the mods..." : "Replacing the mod..."));
        return true;
    }

    private async Task DeleteModAsync(string id)
    {
        if (_modInstalling || _modPicking) return;
        int scroll = _view.ScrollPosition;
        _modInstalling = true;
        _view.SetNotice(null);
        try
        {
            string displayName = ModLibrary.Manifests(ModInputs).FirstOrDefault(m => m.Id == id)?.Name ?? id;
            if (!await AskModAsync($"Delete {displayName} from this {LauncherTheme.DeviceNoun()}? Its imported files will be removed. Your game and saves are kept.", "Delete mod"))
            { ShowMods(preserveScroll: scroll); return; }
            _view.ShowWorking("Deleting the mod...");
            string inputs = ModInputs;
            await Task.Run(() => ModPackageImport.Delete(inputs, id));
            ModSelectionSettings.Read(LauncherFolder).Removed(id).Write(LauncherFolder);
            _modsChanged.Add(id);
            GD.Print("Mod deleted: ", id);
            _view.SetNotice(Notice.Success("Mod deleted", displayName + " was deleted."));
            ShowMods();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _view.SetNotice(Notice.Failure("Mod not deleted", error.Message));
            ShowMods(preserveScroll: scroll);
        }
        finally { _modInstalling = false; }
    }

    private async Task<bool> AskModAsync(string question, string confirm, string cancel = "Cancel", bool canGoBack = true)
    {
        _modQuestion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _modAnswer = answer => _modQuestion.TrySetResult(answer);
        _view.ChoiceMade += _modAnswer;
        try
        {
            _view.ShowChoice(question, confirm, cancel, canGoBack, heading: "Mods");
            return await _modQuestion.Task;
        }
        finally
        {
            _view.ChoiceMade -= _modAnswer;
            _modAnswer = null;
            _modQuestion = null;
        }
    }
}
