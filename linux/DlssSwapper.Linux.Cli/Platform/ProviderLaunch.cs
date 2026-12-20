using System.Diagnostics;
using DlssSwapper.Linux.Cli.Core;

namespace DlssSwapper.Linux.Cli.Platform;

public enum ProviderLauncher { Legendary, Heroic, HeroicFlatpak, Wine, Lutris, Bottles }

public sealed record ProviderLaunch(ProviderLauncher Launcher, string AppName, string ConfigurationDirectory)
{
    public string HeroicRunner { get; init; } = "legendary";
    public string? WindowsExecutable { get; init; }
    public string? WindowsArgument { get; init; }
    public string? ClientName { get; init; }
    public bool IsFlatpak { get; init; }
    public string? BottleName { get; init; }
    public string? ProgramName { get; init; }

    public static ProviderLaunch ForEa(string prefix, string offerId) => ForWineUri(prefix, offerId, "EA app",
        "origin2://game/launch?offerIds=" + Uri.EscapeDataString(offerId));

    public static ProviderLaunch ForEpic(string prefix, string id, string windowsInstallPath)
    {
        _ = EpicDiscovery.ResolveWinePath(prefix, windowsInstallPath); // Validate the Windows path; do not put a Linux host path in the URI.
        return ForWineUri(prefix, id, "Epic Games Launcher", "com.epicgames.launcher://apps/"
            + Uri.EscapeDataString(windowsInstallPath) + "?action=launch&silent=true");
    }

    public static ProviderLaunch ForUbisoft(string prefix, string installId) => ForWineUri(prefix, installId, "Ubisoft Connect",
        "uplay://launch/" + Uri.EscapeDataString(installId) + "/0");

    public static ProviderLaunch ForLutris(string gameIdOrSlug, bool isFlatpak, string? label = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameIdOrSlug);
        var id = gameIdOrSlug.Trim();
        var configDir = !string.IsNullOrWhiteSpace(label) ? label.Trim()
            : isFlatpak ? "Flatpak" : "Native";
        return new(ProviderLauncher.Lutris, id, configDir)
        {
            IsFlatpak = isFlatpak,
            ClientName = isFlatpak ? "Lutris (Flatpak)" : "Lutris",
        };
    }

    public static ProviderLaunch ForBottles(string bottleDirectory, string bottleName, string programName, bool isFlatpak, string? label = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bottleDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(bottleName);
        ArgumentException.ThrowIfNullOrWhiteSpace(programName);
        return new(ProviderLauncher.Bottles, programName.Trim(), Path.GetFullPath(bottleDirectory))
        {
            IsFlatpak = isFlatpak,
            BottleName = bottleName.Trim(),
            ProgramName = programName.Trim(),
            ClientName = !string.IsNullOrWhiteSpace(label) ? label.Trim()
                : isFlatpak ? "Bottles (Flatpak)" : "Bottles",
        };
    }

    private static ProviderLaunch ForWineUri(string prefix, string id, string client, string uri) =>
        new(ProviderLauncher.Wine, id, Path.GetFullPath(prefix))
        {
            WindowsExecutable = EpicDiscovery.ResolveWinePath(prefix, @"C:\windows\system32\start.exe"),
            WindowsArgument = uri,
            ClientName = client,
        };

    public string DisplayName => Launcher switch
    {
        ProviderLauncher.HeroicFlatpak => $"Heroic (Flatpak) · {ConfigurationDirectory}",
        ProviderLauncher.Lutris => $"{(IsFlatpak ? "Lutris (Flatpak)" : "Lutris")} · {AppName}",
        ProviderLauncher.Bottles => $"{(IsFlatpak ? "Bottles (Flatpak)" : "Bottles")} · {BottleName ?? ConfigurationDirectory}",
        ProviderLauncher.Wine when ClientName is not null => $"{ClientName} (Wine) · {ConfigurationDirectory}",
        _ => $"{Launcher} · {ConfigurationDirectory}",
    };

    // Building a request never starts a process or changes launcher configuration.
    public ProcessStartInfo CreateStartInfo(string? heroicExecutable = null, string? wineRunner = null,
        DlssPresetSelection? dlssPresets = null)
    {
        if (string.IsNullOrWhiteSpace(AppName) || AppName.StartsWith('-') || AppName.Any(char.IsControl))
            throw new InvalidOperationException("The launcher's game identifier is invalid.");

        if (Launcher == ProviderLauncher.Lutris)
        {
            var isNumeric = AppName.All(char.IsAsciiDigit);
            var uri = isNumeric
                ? $"lutris:rungameid/{AppName}"
                : $"lutris:rungame/{Uri.EscapeDataString(AppName)}";
            var lutris = new ProcessStartInfo
            {
                FileName = IsFlatpak ? "flatpak" : "lutris",
                UseShellExecute = false,
            };
            if (IsFlatpak)
            {
                lutris.ArgumentList.Add("run");
                lutris.ArgumentList.Add("net.lutris.Lutris");
            }
            lutris.ArgumentList.Add(uri);
            LinuxDlssPresets.ApplyToEnvironment(lutris.Environment, dlssPresets);
            return lutris;
        }

        if (!Path.IsPathFullyQualified(ConfigurationDirectory) || !Directory.Exists(ConfigurationDirectory))
            throw new InvalidOperationException("The game's launcher configuration directory is unavailable.");

        if (Launcher == ProviderLauncher.Bottles)
        {
            if (string.IsNullOrWhiteSpace(BottleName) || string.IsNullOrWhiteSpace(ProgramName)
                || BottleName.Any(char.IsControl) || ProgramName.Any(char.IsControl))
                throw new InvalidOperationException("The Bottles launch configuration is incomplete.");
            var bottles = new ProcessStartInfo
            {
                FileName = IsFlatpak ? "flatpak" : "bottles-cli",
                UseShellExecute = false,
            };
            if (IsFlatpak)
            {
                bottles.ArgumentList.Add("run");
                bottles.ArgumentList.Add("--command=bottles-cli");
                bottles.ArgumentList.Add("com.usebottles.bottles");
            }
            bottles.ArgumentList.Add("run");
            bottles.ArgumentList.Add("-b");
            bottles.ArgumentList.Add(BottleName);
            bottles.ArgumentList.Add("-p");
            bottles.ArgumentList.Add(ProgramName);
            LinuxDlssPresets.ApplyToEnvironment(bottles.Environment, dlssPresets);
            return bottles;
        }

        if (Launcher == ProviderLauncher.Wine)
        {
            if (string.IsNullOrWhiteSpace(WindowsExecutable) || WindowsArgument is null)
                throw new InvalidOperationException("The Windows client launch configuration is incomplete.");
            return new ManualGameLaunch(WindowsExecutable, Path.GetDirectoryName(WindowsExecutable)!,
                [WindowsArgument], ManualLaunchKind.Wine, wineRunner, ConfigurationDirectory).CreateStartInfo(dlssPresets);
        }

        if (Launcher is ProviderLauncher.Heroic or ProviderLauncher.HeroicFlatpak)
        {
            var directory = new DirectoryInfo(ConfigurationDirectory);
            var heroicRoot = HeroicRunner switch
            {
                "legendary" when directory.Name == "legendary" && directory.Parent?.Name == "legendaryConfig" => directory.Parent.Parent,
                "gog" => directory,
                _ => null,
            };
            if (heroicRoot?.Name != "heroic" || heroicRoot.Parent is null)
                throw new InvalidOperationException("The Heroic configuration path does not match the selected game store.");
            if (Launcher == ProviderLauncher.Heroic && !string.IsNullOrWhiteSpace(heroicExecutable)
                && (!Path.IsPathFullyQualified(heroicExecutable) || !File.Exists(heroicExecutable)))
                throw new InvalidOperationException("The configured Heroic executable is unavailable. Check its path in Settings.");
            // Address the selected client, not an OS URI association that may point at the other installation.
            var heroic = new ProcessStartInfo
            {
                FileName = Launcher == ProviderLauncher.HeroicFlatpak ? "flatpak"
                    : string.IsNullOrWhiteSpace(heroicExecutable) ? "heroic" : heroicExecutable,
                UseShellExecute = false,
            };
            if (Launcher == ProviderLauncher.HeroicFlatpak)
            {
                heroic.ArgumentList.Add("run");
                heroic.ArgumentList.Add("com.heroicgameslauncher.hgl");
            }
            else heroic.Environment["XDG_CONFIG_HOME"] = heroicRoot.Parent.FullName;
            heroic.ArgumentList.Add($"heroic://launch?appName={Uri.EscapeDataString(AppName)}&runner={HeroicRunner}");
            LinuxDlssPresets.ApplyToEnvironment(heroic.Environment, dlssPresets);
            return heroic;
        }
        if (Launcher != ProviderLauncher.Legendary)
            throw new InvalidOperationException("This launcher is not supported.");

        var request = new ProcessStartInfo { FileName = "legendary", UseShellExecute = false };
        request.ArgumentList.Add("launch");
        request.ArgumentList.Add(AppName);
        request.Environment["LEGENDARY_CONFIG_PATH"] = Path.GetFullPath(ConfigurationDirectory);
        LinuxDlssPresets.ApplyToEnvironment(request.Environment, dlssPresets);
        return request;
    }
}
