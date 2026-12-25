using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using DLSS_Swapper.Data;
using DLSS_Swapper.Data.DLSS;
using DLSS_Swapper.Data.NVIDIA;
using DLSS_Swapper.Messages;
using DLSS_Swapper.UserControls;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using NvAPIWrapper;
using NvAPIWrapper.DRS;
using NvAPIWrapper.Native;
using NvAPIWrapper.Native.General;

namespace DLSS_Swapper.Helpers;

record NVAPIResult<T>
{
    public bool Success { get; init; }
    public T Result { get; init; }
    public Status? Status { get; init; }

    public NVAPIResult(bool success, T result, Status? status = null)
    {
        Success = success;
        Result = result;
        Status = status;
    }
}

public class NVIDIAApiException : Exception
{
    public override string Message => GeneralApi.GetErrorMessage(Status) ?? Status.ToString();

    public Status Status { get; }

    internal NVIDIAApiException(Status status)
    {
        Status = status;
    }
}

internal partial class NVAPIHelper : ObservableObject
{
    // Via https://github.com/NVIDIA/nvapi/blob/main/NvApiDriverSettings.h
    const uint NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION_ID = 0x10E41DF7;
    const uint NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID = 0x10E41DF3;
    const uint NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION_ID = 0x10E41DF1;

    volatile bool _isSupported;
    public bool IsSupported
    {
        get => _isSupported;
        set
        {
            if (_isSupported != value)
            {
                _isSupported = value;
                NotifyPropertyChangedOnUIThread(nameof(IsSupported));
            }
        }
    }

    volatile bool _permissionIssue;
    public bool PermissionIssue
    {
        get => _permissionIssue;
        set
        {
            if (_permissionIssue != value)
            {
                _permissionIssue = value;
                if (value)
                {
                    IsSupported = false;
                }
                NotifyPropertyChangedOnUIThread(nameof(PermissionIssue));
            }
        }
    }

    volatile bool _isInitialized;
    public bool IsInitialized => _isInitialized;

    public IReadOnlyList<PresetOption> DlssPresetOptions { get; init; }

    public IReadOnlyList<PresetOption> DlssDPresetOptions { get; init; }

    public IReadOnlyList<PresetOption> DlssGPresetOptions { get; init; }

    public static NVAPIHelper Instance { get; private set; } = new NVAPIHelper();

    readonly object _initLock = new();
    readonly object _sessionLock = new();
    Task? _initTask;
    DriverSettingsSession? _driverSettingSession;
    Dictionary<string, DriverSettingsProfile> _cachedProfiles = new Dictionary<string, DriverSettingsProfile>();

    Status? _lastErrorStatus;

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string dllToLoad);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll")]
    private static extern bool FreeLibrary(IntPtr hModule);

    private NVAPIHelper()
    {
        try
        {
            var dlssPresetsJsonPath = Path.Combine(AppContext.BaseDirectory, "Assets", "dlss_presets.json");
            if (File.Exists(dlssPresetsJsonPath) == true)
            {
                var dlssPresetOptions = JsonSerializer.Deserialize(File.ReadAllText(dlssPresetsJsonPath), SourceGenerationContext.Default.ListPresetOption)?.Where(x => x.Used == true)?.ToList();
                if (dlssPresetOptions is not null && dlssPresetOptions.Count > 0)
                {
                    for (var i = 0; i < dlssPresetOptions.Count; ++i)
                    {
                        dlssPresetOptions[i].UpdateNameFromTranslation();
                    }
                    DlssPresetOptions = dlssPresetOptions.AsReadOnly();
                }
                else
                {
                    throw new Exception("dlss_presets.json is empty or invalid.");
                }
            }
            else
            {
                throw new Exception("dlss_presets.json not found.");
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, "Could not load dlss_presets.json, using default presets.");
            DlssPresetOptions = [
                new PresetOption(ResourceHelper.GetString("DLSS_Preset_Default"), 0x00000000),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "A"), 0x00000001),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "B"), 0x00000002),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "C"), 0x00000003),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "D"), 0x00000004),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "E"), 0x00000005),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "F"), 0x00000006),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "J"), 0x0000000A),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "K"), 0x0000000B),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "L"), 0x0000000C),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "M"), 0x0000000D),
                new PresetOption(ResourceHelper.GetString("DLSS_Preset_AlwaysUseLatest"), 0x00FFFFFF),
            ];
        }

        try
        {
            var dlssDPresetsJsonPath = Path.Combine(AppContext.BaseDirectory, "Assets", "dlss_d_presets.json");
            if (File.Exists(dlssDPresetsJsonPath) == true)
            {
                var dlssDPresetOptions = JsonSerializer.Deserialize(File.ReadAllText(dlssDPresetsJsonPath), SourceGenerationContext.Default.ListPresetOption)?.Where(x => x.Used == true)?.ToList();
                if (dlssDPresetOptions is not null && dlssDPresetOptions.Count > 0)
                {
                    for (var i = 0; i < dlssDPresetOptions.Count; ++i)
                    {
                        if (dlssDPresetOptions[i].Value == 1 || dlssDPresetOptions[i].Value == 2 || dlssDPresetOptions[i].Value == 3)
                        {
                            dlssDPresetOptions[i].Deprecated = true;
                        }
                        dlssDPresetOptions[i].UpdateNameFromTranslation();
                    }

                    DlssDPresetOptions = dlssDPresetOptions.AsReadOnly();
                }
                else
                {
                    throw new Exception("dlss_d_presets.json is empty or invalid.");
                }
            }
            else
            {
                throw new Exception("dlss_d_presets.json not found.");
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, "Could not load dlss_d_presets.json, using default presets.");
            DlssDPresetOptions = [
                new PresetOption(ResourceHelper.GetString("DLSS_Preset_Default"), 0x00000000),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter_Deprecated", "A"), 0x00000001),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter_Deprecated", "B"), 0x00000002),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter_Deprecated", "C"), 0x00000003),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "D"), 0x00000004),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "E"), 0x00000005),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "F"), 0x00000006),
                new PresetOption(ResourceHelper.GetString("DLSS_Preset_AlwaysUseLatest"), 0x00FFFFFF),
            ];
        }

        try
        {
            var dlssgPresetsJsonPath = Path.Combine(AppContext.BaseDirectory, "Assets", "dlss_g_presets.json");
            if (File.Exists(dlssgPresetsJsonPath) == true)
            {
                var dlssGPresetOptions = JsonSerializer.Deserialize(File.ReadAllText(dlssgPresetsJsonPath), SourceGenerationContext.Default.ListPresetOption)?.Where(x => x.Used == true)?.ToList();
                if (dlssGPresetOptions is not null && dlssGPresetOptions.Count > 0)
                {
                    for (var i = 0; i < dlssGPresetOptions.Count; ++i)
                    {
                        dlssGPresetOptions[i].UpdateNameFromTranslation();
                    }
                    DlssGPresetOptions = dlssGPresetOptions.AsReadOnly();
                }
                else
                {
                    throw new Exception("dlss_g_presets.json is empty or invalid.");
                }
            }
            else
            {
                throw new Exception("dlss_g_presets.json not found.");
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, "Could not load dlss_g_presets.json, using default presets.");
            DlssGPresetOptions = [
                new PresetOption(ResourceHelper.GetString("DLSS_Preset_Default"), 0x00000000),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "A"), 0x00000001),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "B"), 0x00000002),
                new PresetOption(ResourceHelper.GetFormattedResourceTemplate("DLSS_Preset_Letter", "C"), 0x00000003),
                new PresetOption(ResourceHelper.GetString("DLSS_Preset_AlwaysUseLatest"), 0x00FFFFFE)
            ];
        }

        WeakReferenceMessenger.Default.Register<LanguageChangedMessage>(
            this,
            static (recipient, _) => ((NVAPIHelper)recipient).LanguageManager_OnLanguageChanged());
    }

    public Task InitializeAsync()
    {
        lock (_initLock)
        {
            return _initTask ??= Task.Run(InitializeCore);
        }
    }

    void InitializeCore()
    {
        var supported = false;
        DriverSettingsSession? session = null;
        Dictionary<string, DriverSettingsProfile>? profiles = null;

        try
        {
            // Attempt to load nvapi64 before we try use NvAPIWrapper
            var handle = LoadLibrary("nvapi64.dll");
            if (handle == IntPtr.Zero)
            {
                // Could not load nvapi64.dll, NVIDIA drivers are not installed.
            }
            else
            {
                FreeLibrary(handle);

                NVIDIA.Initialize();

                session = DriverSettingsSession.CreateAndLoad();
                profiles = new Dictionary<string, DriverSettingsProfile>(StringComparer.Ordinal);
                foreach (var profile in session.Profiles)
                {
                    if (!string.IsNullOrEmpty(profile.Name))
                    {
                        profiles.TryAdd(profile.Name, profile);
                    }
                }
                supported = true;
            }
        }
        catch (Exception err)
        {
            Logger.Error(err, "If you don't have an NVIDIA card this is expected and can be ignored.");
        }
        finally
        {
            lock (_sessionLock)
            {
                _driverSettingSession = session;
                if (profiles is not null)
                {
                    _cachedProfiles = profiles;
                }
            }

            if (supported && !PermissionIssue)
            {
                IsSupported = true;
            }

            _isInitialized = true;
        }
    }

    void NotifyPropertyChangedOnUIThread(string propertyName)
    {
        App? app = null;
        try
        {
            app = Application.Current as App;
        }
        catch
        {
            // WinUI Application.Current may be unavailable in non-UI test hosts.
        }

        if (app is not null && app.RunOnUIThread(() => OnPropertyChanged(propertyName)))
        {
            return;
        }

        OnPropertyChanged(propertyName);
    }

    void LanguageManager_OnLanguageChanged()
    {
        foreach (var dlssPresetOption in DlssPresetOptions)
        {
            dlssPresetOption.UpdateNameFromTranslation();
        }

        foreach (var dlssDPresetOption in DlssDPresetOptions)
        {
            dlssDPresetOption.UpdateNameFromTranslation();
        }

        foreach (var dlssGPresetOption in DlssGPresetOptions)
        {
            dlssGPresetOption.UpdateNameFromTranslation();
        }
    }

    public DriverSettingsProfile? FindGameProfile(Game game)
    {
        if (game.DriverSettingsProfile is not null)
        {
            return game.DriverSettingsProfile;
        }

        Dictionary<string, DriverSettingsProfile> cachedProfiles;
        lock (_sessionLock)
        {
            cachedProfiles = _cachedProfiles;
        }

        if (cachedProfiles.Count == 0)
        {
            return null;
        }

        if (cachedProfiles.TryGetValue(game.Title, out var exactProfile))
        {
            game.DriverSettingsProfile = exactProfile;
            return exactProfile;
        }

        if (string.IsNullOrWhiteSpace(game.InstallPath) || Directory.Exists(game.InstallPath) == false)
        {
            return null;
        }

        // Title similarity orders candidates; executable names confirm the match.
        var possibleProfiles = cachedProfiles.OrderBy(entry => CommonHelpers.LevenshteinDistance(entry.Key, game.Title)).Select(x => x.Value).ToList();

        var executables = Directory.EnumerateFiles(
                game.InstallPath,
                "*.exe",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                })
            .Select(Path.GetFileName)
            .Where(name => !string.IsNullOrEmpty(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        lock (_sessionLock)
        {
            foreach (var possibleProfile in possibleProfiles)
            {
                foreach (var application in possibleProfile.Applications)
                {
                    if (executables.Contains(application.ApplicationName))
                    {
                        game.DriverSettingsProfile = possibleProfile;
                        return possibleProfile;
                    }
                }
            }
        }

        return null;
    }

    public NVAPIResult<uint> GetGlobalDLSSPreset()
    {
        lock (_sessionLock)
        {
            if (IsSupported == false || _driverSettingSession is null)
            {
                return new NVAPIResult<uint>(false, 0);
            }

            try
            {
                if (_driverSettingSession.CurrentGlobalProfile is null)
                {
                    Logger.Error("Current global profile is null, cannot get DLSS preset.");
                    return new NVAPIResult<uint>(false, 0);
                }

                var profileSetting = _driverSettingSession.CurrentGlobalProfile.GetSetting(NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID);
                if (profileSetting is null)
                {
                    Logger.Info("Current global profile setting is null, no DLSS preset exists.");
                    return new NVAPIResult<uint>(true, 0);
                }

                if (profileSetting.CurrentValue is uint profileSettingValue)
                {
                    return new NVAPIResult<uint>(true, profileSettingValue);
                }

                return new NVAPIResult<uint>(true, 0);
            }
            catch (NVIDIAApiException ex)
            {
                _lastErrorStatus = ex.Status;
                if (ex.Status == Status.InvalidUserPrivilege)
                {
                    PermissionIssue = true;
                }
                Logger.Error(ex, $"Could not get setting for GetGlobalDLSSPreset. ({ex.Status})");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<uint>(false, 0, ex.Status);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not get setting for GetGlobalDLSSPreset.");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<uint>(false, 0);
            }
        }
    }

    public NVAPIResult<uint> GetGlobalDLSSDPreset()
    {
        lock (_sessionLock)
        {
            if (IsSupported == false || _driverSettingSession is null)
            {
                return new NVAPIResult<uint>(false, 0);
            }

            try
            {
                if (_driverSettingSession.CurrentGlobalProfile is null)
                {
                    Logger.Error("Current global profile is null, cannot get DLSS D preset.");
                    return new NVAPIResult<uint>(false, 0);
                }

                var profileSetting = _driverSettingSession.CurrentGlobalProfile.GetSetting(NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION_ID);
                if (profileSetting is null)
                {
                    Logger.Info("Current global profile setting is null; no DLSS D preset exists.");
                    return new NVAPIResult<uint>(true, 0);
                }

                if (profileSetting.CurrentValue is uint currentValue)
                {
                    return new NVAPIResult<uint>(true, currentValue);
                }

                return new NVAPIResult<uint>(true, 0);
            }
            catch (NVIDIAApiException ex)
            {
                _lastErrorStatus = ex.Status;
                if (ex.Status == Status.InvalidUserPrivilege)
                {
                    PermissionIssue = true;
                }
                Logger.Error(ex, $"Could not get setting for GetGlobalDLSSDPreset. ({ex.Status})");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<uint>(false, 0, ex.Status);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not get setting for GetGlobalDLSSDPreset.");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<uint>(false, 0);
            }
        }
    }

    public NVAPIResult<uint> GetGlobalDLSSGPreset()
    {
        lock (_sessionLock)
        {
            if (IsSupported == false || _driverSettingSession is null)
            {
                return new NVAPIResult<uint>(false, 0);
            }

            try
            {
                if (_driverSettingSession.CurrentGlobalProfile is null)
                {
                    Logger.Error("Current global profile is null, cannot get DLSS G preset.");
                    return new NVAPIResult<uint>(false, 0);
                }

                var profileSetting = _driverSettingSession.CurrentGlobalProfile.GetSetting(NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION_ID);
                if (profileSetting is null)
                {
                    Logger.Info("Current global profile setting is null; no DLSS G preset exists.");
                    return new NVAPIResult<uint>(true, 0);
                }

                if (profileSetting.CurrentValue is uint currentValue)
                {
                    return new NVAPIResult<uint>(true, currentValue);
                }

                return new NVAPIResult<uint>(true, 0);
            }
            catch (NVIDIAApiException ex)
            {
                _lastErrorStatus = ex.Status;
                if (ex.Status == Status.InvalidUserPrivilege)
                {
                    PermissionIssue = true;
                }
                Logger.Error(ex, $"Could not get setting for GetGlobalDLSSGPreset. ({ex.Status})");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<uint>(false, 0, ex.Status);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, "Could not get setting for GetGlobalDLSSGPreset.");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<uint>(false, 0);
            }
        }
    }

    public NVAPIResult<bool> SetGlobalDLSSPreset(uint preset)
    {
        lock (_sessionLock)
        {
            if (IsSupported == false || _driverSettingSession is null)
            {
                return new NVAPIResult<bool>(false, false);
            }

            try
            {
                if (_driverSettingSession.CurrentGlobalProfile is null)
                {
                    Logger.Error("Current global profile is null, cannot set DLSS preset.");
                    return new NVAPIResult<bool>(false, false);
                }

                _driverSettingSession.CurrentGlobalProfile.SetSetting(NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID, preset);
                _driverSettingSession.Save();

                return new NVAPIResult<bool>(true, true);
            }
            catch (NVIDIAApiException ex)
            {
                _lastErrorStatus = ex.Status;
                if (ex.Status == Status.InvalidUserPrivilege)
                {
                    PermissionIssue = true;
                }
                Logger.Error(ex, $"Could not set setting for SetGlobalDLSSPreset with preset {preset}. ({ex.Status})");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<bool>(false, false, ex.Status);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Could not set setting for SetGlobalDLSSPreset with preset {preset}.");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<bool>(false, false);
            }
        }
    }

    public NVAPIResult<bool> SetGlobalDLSSDPreset(uint preset)
    {
        lock (_sessionLock)
        {
            if (IsSupported == false || _driverSettingSession is null)
            {
                return new NVAPIResult<bool>(false, false);
            }

            try
            {
                if (_driverSettingSession.CurrentGlobalProfile is null)
                {
                    Logger.Error("Current global profile is null, cannot set DLSS D preset.");
                    return new NVAPIResult<bool>(false, false);
                }

                _driverSettingSession.CurrentGlobalProfile.SetSetting(NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION_ID, preset);
                _driverSettingSession.Save();

                return new NVAPIResult<bool>(true, true);
            }
            catch (NVIDIAApiException ex)
            {
                _lastErrorStatus = ex.Status;
                if (ex.Status == Status.InvalidUserPrivilege)
                {
                    PermissionIssue = true;
                }
                Logger.Error(ex, $"Could not set setting for SetGlobalDLSSDPreset with preset {preset}. ({ex.Status})");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<bool>(false, false, ex.Status);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Could not set setting for SetGlobalDLSSDPreset with preset {preset}.");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<bool>(false, false);
            }
        }
    }

    public NVAPIResult<bool> SetGlobalDLSSGPreset(uint preset)
    {
        lock (_sessionLock)
        {
            if (IsSupported == false || _driverSettingSession is null)
            {
                return new NVAPIResult<bool>(false, false);
            }

            try
            {
                if (_driverSettingSession.CurrentGlobalProfile is null)
                {
                    Logger.Error("Current global profile is null, cannot set DLSS G preset.");
                    return new NVAPIResult<bool>(false, false);
                }

                _driverSettingSession.CurrentGlobalProfile.SetSetting(NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION_ID, preset);
                _driverSettingSession.Save();

                return new NVAPIResult<bool>(true, true);
            }
            catch (NVIDIAApiException ex)
            {
                _lastErrorStatus = ex.Status;
                if (ex.Status == Status.InvalidUserPrivilege)
                {
                    PermissionIssue = true;
                }
                Logger.Error(ex, $"Could not set setting for SetGlobalDLSSGPreset with preset {preset}. ({ex.Status})");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<bool>(false, false, ex.Status);
            }
            catch (Exception ex)
            {
                Logger.Error(ex, $"Could not set setting for SetGlobalDLSSGPreset with preset {preset}.");
                DebuggerHelper.BreakIfAttached();
                return new NVAPIResult<bool>(false, false);
            }
        }
    }

    public NVAPIResult<uint> GetGameDLSSPreset(Game game)
    {
        if (IsSupported == false)
        {
            return new NVAPIResult<uint>(false, 0);
        }

        try
        {
            var closestProfile = FindGameProfile(game);
            if (closestProfile is null)
            {
                Logger.Error($"Could not find profile for game {game.Title}.");
                return new NVAPIResult<uint>(false, 0);
            }

            lock (_sessionLock)
            {
                if (IsSupported == false || _driverSettingSession is null)
                {
                    return new NVAPIResult<uint>(false, 0);
                }

                var profileSetting = closestProfile.Settings.FirstOrDefault(x => x.SettingId == NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID);
                if (profileSetting is not null && profileSetting.CurrentValue is uint currentValue)
                {
                    return new NVAPIResult<uint>(true, currentValue);
                }

                return new NVAPIResult<uint>(true, 0);
            }
        }
        catch (NVIDIAApiException ex)
        {
            lock (_sessionLock)
            {
                _lastErrorStatus = ex.Status;
            }
            if (ex.Status == Status.InvalidUserPrivilege)
            {
                PermissionIssue = true;
            }
            Logger.Error(ex, $"Could not get setting for GetGameDLSSPreset for game {game.Title}. ({ex.Status})");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<uint>(false, 0, ex.Status);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Could not get setting for GetGameDLSSPreset for game {game.Title}.");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<uint>(false, 0);
        }
    }

    public NVAPIResult<uint> GetGameDLSSDPreset(Game game)
    {
        if (IsSupported == false)
        {
            return new NVAPIResult<uint>(false, 0);
        }

        try
        {
            var closestProfile = FindGameProfile(game);
            if (closestProfile is null)
            {
                Logger.Error($"Could not find profile for game {game.Title}.");
                return new NVAPIResult<uint>(false, 0);
            }

            lock (_sessionLock)
            {
                if (IsSupported == false || _driverSettingSession is null)
                {
                    return new NVAPIResult<uint>(false, 0);
                }

                var profileSetting = closestProfile.Settings.FirstOrDefault(x => x.SettingId == NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION_ID);
                if (profileSetting is not null && profileSetting.CurrentValue is uint currentValue)
                {
                    return new NVAPIResult<uint>(true, currentValue);
                }

                return new NVAPIResult<uint>(true, 0);
            }
        }
        catch (NVIDIAApiException ex)
        {
            lock (_sessionLock)
            {
                _lastErrorStatus = ex.Status;
            }
            if (ex.Status == Status.InvalidUserPrivilege)
            {
                PermissionIssue = true;
            }
            Logger.Error(ex, $"Could not get setting for GetGameDLSSDPreset for game {game.Title}. ({ex.Status})");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<uint>(false, 0, ex.Status);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Could not get setting for GetGameDLSSDPreset for game {game.Title}.");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<uint>(false, 0);
        }
    }

    public NVAPIResult<uint> GetGameDLSSGPreset(Game game)
    {
        if (IsSupported == false)
        {
            return new NVAPIResult<uint>(false, 0);
        }

        try
        {
            var closestProfile = FindGameProfile(game);
            if (closestProfile is null)
            {
                Logger.Error($"Could not find profile for game {game.Title}.");
                return new NVAPIResult<uint>(false, 0);
            }

            lock (_sessionLock)
            {
                if (IsSupported == false || _driverSettingSession is null)
                {
                    return new NVAPIResult<uint>(false, 0);
                }

                var profileSetting = closestProfile.Settings.FirstOrDefault(x => x.SettingId == NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION_ID);
                if (profileSetting is not null && profileSetting.CurrentValue is uint currentValue)
                {
                    return new NVAPIResult<uint>(true, currentValue);
                }

                return new NVAPIResult<uint>(true, 0);
            }
        }
        catch (NVIDIAApiException ex)
        {
            lock (_sessionLock)
            {
                _lastErrorStatus = ex.Status;
            }
            if (ex.Status == Status.InvalidUserPrivilege)
            {
                PermissionIssue = true;
            }
            Logger.Error(ex, $"Could not get setting for GetGameDLSSGPreset for game {game.Title}. ({ex.Status})");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<uint>(false, 0, ex.Status);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Could not get setting for GetGameDLSSGPreset for game {game.Title}.");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<uint>(false, 0);
        }
    }

    public NVAPIResult<bool> SetGameDLSSPreset(Game game, uint preset)
    {
        if (IsSupported == false)
        {
            return new NVAPIResult<bool>(false, false);
        }

        try
        {
            var gameProfile = FindGameProfile(game);
            if (gameProfile is null)
            {
                Logger.Error($"Could not find profile for game {game.Title}.");
                return new NVAPIResult<bool>(false, false);
            }

            lock (_sessionLock)
            {
                if (IsSupported == false || _driverSettingSession is null)
                {
                    return new NVAPIResult<bool>(false, false);
                }

                gameProfile.SetSetting(NGX_DLSS_SR_OVERRIDE_RENDER_PRESET_SELECTION_ID, preset);
                _driverSettingSession.Save();
            }

            game.DlssPreset = preset;

            return new NVAPIResult<bool>(true, true);
        }
        catch (NVIDIAApiException ex)
        {
            lock (_sessionLock)
            {
                _lastErrorStatus = ex.Status;
            }
            if (ex.Status == Status.InvalidUserPrivilege)
            {
                PermissionIssue = true;
            }
            Logger.Error(ex, $"Could not set setting for SetGameDLSSPreset for game {game.Title} with preset {preset}. ({ex.Status})");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<bool>(false, false, ex.Status);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Could not set setting for SetGameDLSSPreset for game {game.Title} with preset {preset}.");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<bool>(false, false);
        }
    }

    public NVAPIResult<bool> SetGameDLSSDPreset(Game game, uint preset)
    {
        if (IsSupported == false)
        {
            return new NVAPIResult<bool>(false, false);
        }

        try
        {
            var gameProfile = FindGameProfile(game);
            if (gameProfile is null)
            {
                Logger.Error($"Could not find profile for game {game.Title}.");
                return new NVAPIResult<bool>(false, false);
            }

            lock (_sessionLock)
            {
                if (IsSupported == false || _driverSettingSession is null)
                {
                    return new NVAPIResult<bool>(false, false);
                }

                gameProfile.SetSetting(NGX_DLSS_RR_OVERRIDE_RENDER_PRESET_SELECTION_ID, preset);
                _driverSettingSession.Save();
            }

            game.DlssDPreset = preset;

            return new NVAPIResult<bool>(true, false);
        }
        catch (NVIDIAApiException ex)
        {
            lock (_sessionLock)
            {
                _lastErrorStatus = ex.Status;
            }
            if (ex.Status == Status.InvalidUserPrivilege)
            {
                PermissionIssue = true;
            }
            Logger.Error(ex, $"Could not set setting for SetGameDLSSDPreset for game {game.Title} with preset {preset}. ({ex.Status})");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<bool>(false, false, ex.Status);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Could not set setting for SetGameDLSSDPreset for game {game.Title} with preset {preset}.");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<bool>(false, false);
        }
    }

    public NVAPIResult<bool> SetGameDLSSGPreset(Game game, uint preset)
    {
        if (IsSupported == false)
        {
            return new NVAPIResult<bool>(false, false);
        }

        try
        {
            var gameProfile = FindGameProfile(game);
            if (gameProfile is null)
            {
                Logger.Error($"Could not find profile for game {game.Title}.");
                return new NVAPIResult<bool>(false, false);
            }

            lock (_sessionLock)
            {
                if (IsSupported == false || _driverSettingSession is null)
                {
                    return new NVAPIResult<bool>(false, false);
                }

                gameProfile.SetSetting(NGX_DLSS_FG_OVERRIDE_RENDER_PRESET_SELECTION_ID, preset);
                _driverSettingSession.Save();
            }

            game.DlssGPreset = preset;

            return new NVAPIResult<bool>(true, false);
        }
        catch (NVIDIAApiException ex)
        {
            lock (_sessionLock)
            {
                _lastErrorStatus = ex.Status;
            }
            if (ex.Status == Status.InvalidUserPrivilege)
            {
                PermissionIssue = true;
            }
            Logger.Error(ex, $"Could not set setting for SetGameDLSSGPreset for game {game.Title} with preset {preset}. ({ex.Status})");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<bool>(false, false, ex.Status);
        }
        catch (Exception ex)
        {
            Logger.Error(ex, $"Could not set setting for SetGameDLSSGPreset for game {game.Title} with preset {preset}.");
            DebuggerHelper.BreakIfAttached();
            return new NVAPIResult<bool>(false, false);
        }
    }

    public async Task DisplayNVAPIErrorAsync(XamlRoot xamlRoot)
    {
        var dialog = new EasyContentDialog(xamlRoot)
        {
            Title = ResourceHelper.GetString("GamePage_NVAPIError_Title"),
            PrimaryButtonText = ResourceHelper.GetString("General_Okay"),
            SecondaryButtonText = ResourceHelper.GetString("General_OpenLogsDirectory"),
            DefaultButton = ContentDialogButton.Primary,
            Content = ResourceHelper.GetString("GamePage_NVAPIError_Message"),
        };

        Status? lastErrorStatus;
        lock (_sessionLock)
        {
            lastErrorStatus = _lastErrorStatus;
        }

        if (lastErrorStatus is not null)
        {
            dialog.Title = $"{dialog.Title} - {lastErrorStatus}";
        }

        if (Environment.IsPrivilegedProcess)
        {
            dialog.Content = ResourceHelper.GetString("GamePage_NVAPIError_Admin_Message");
        }

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Secondary)
        {
            FileSystemHelper.OpenFolderInExplorer(Logger.LogDirectory);
        }
    }

    public List<NGXModel> GetNGXModels()
    {
        var ngxModelsPath = Path.Combine(Environment.ExpandEnvironmentVariables("%ProgramData%"), "NVIDIA", "NGX", "models");
        if (Directory.Exists(ngxModelsPath) == false)
        {
            return [];
        }

        var ngxModels = new List<NGXModel>();

        var dlssPath = Path.Combine(ngxModelsPath, "dlss", "versions");
        var dlssdPath = Path.Combine(ngxModelsPath, "dlssd", "versions");
        var dlssgPath = Path.Combine(ngxModelsPath, "dlssg", "versions");

        // Local function so we can handle all DLSS at once.
        List<NGXModel> LocalNgxModelSearch(string path, GameAssetType gameAssetType)
        {
            var tempList = new List<NGXModel>();

            if (Directory.Exists(path))
            {
                var binFiles = Directory.GetFiles(path, "*.bin", SearchOption.AllDirectories);
                foreach (var binFile in binFiles)
                {
                    var fileInfo = new FileInfo(binFile);
                    var fileVersionInfo = FileVersionInfo.GetVersionInfo(binFile);
                    var isTrusted = WinTrust.VerifyEmbeddedSignature(binFile);

                    // Trust exceptions never bypass product/family and architecture checks.
                    if (NgxPayloadIdentity.Matches(binFile, fileVersionInfo.ProductName, gameAssetType)
                        && (isTrusted || Settings.Instance.AllowUntrusted))
                    {
                        tempList.Add(new NGXModel(binFile, new Version(fileVersionInfo.FileMajorPart, fileVersionInfo.FileMinorPart, fileVersionInfo.FileBuildPart, fileVersionInfo.FilePrivatePart), gameAssetType , fileInfo.Length, string.Empty));
                    }
                }
            }

            return tempList;
        }

        ngxModels.AddRange(LocalNgxModelSearch(dlssPath, GameAssetType.DLSS));
        ngxModels.AddRange(LocalNgxModelSearch(dlssdPath, GameAssetType.DLSS_D));
        ngxModels.AddRange(LocalNgxModelSearch(dlssgPath, GameAssetType.DLSS_G));

        return ngxModels;
    }

    long FactorOf1MB(long fileSize, int numParts)
    {
        var fileSizePerPart = fileSize / (double)numParts;
        var modulo1MB = fileSizePerPart % 1048576;
        return (long)(fileSizePerPart + 1048576 - modulo1MB);
    }

    public bool ValidateNVIDIAOtaHash(Stream stream, string hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return false;
        }

        stream.Position = 0;

        if (hash.Contains('-'))
        {
            var hashStringParts = hash.Trim('"').Split('-');
            if (hashStringParts.Length != 2)
            {
                Logger.Error("Could not find number of hash parts.");
                return false;
            }

            if (Int32.TryParse(hashStringParts[1], out var parts) == false)
            {
                return false;
            }

            var fileSize = stream.Length;

            // Via https://teppen.io/2018/10/23/aws_s3_verify_etags/
            var partSizesToTry = new long[] {
                8388608, // aws_cli/boto3
			    15728640, // s3cmd
			    FactorOf1MB(fileSize, parts) // Used by many clients to upload large files
		    };

            foreach (var partSize in partSizesToTry)
            {
                var partHashes = new List<byte[]>(parts);
                var buffer = new byte[partSize];

                stream.Position = 0;

                for (var i = 0; i < parts; ++i)
                {
                    Array.Clear(buffer);
                    var bytesRead = stream.Read(buffer, 0, buffer.Length);
                    var computedHash = MD5.HashData(buffer.AsSpan(0, bytesRead));
                    partHashes.Add(computedHash);
                }

                int totalBytes = partHashes.Count * 16;
                var allHashes = new byte[totalBytes];
                int offset = 0;
                foreach (var partHash in partHashes)
                {
                    Buffer.BlockCopy(partHash, 0, allHashes, offset, partHash.Length);
                    offset += partHash.Length;
                }

                var finalHash = MD5.HashData(allHashes);
                var hashStringWithQuotes = $"\"{Convert.ToHexStringLower(finalHash)}-{partHashes.Count}\"";
                var valid = string.Equals(hashStringWithQuotes, hash);
                if (valid)
                {
                    return true;
                }
            }
        }
        else
        {
            stream.Position = 0;

            var computedHash = MD5.HashData(stream);
            var hashStringWithQuotes = $"\"{Convert.ToHexStringLower(computedHash)}\"";
            return string.Equals(hashStringWithQuotes, hash);
        }

        return false;
    }
}
