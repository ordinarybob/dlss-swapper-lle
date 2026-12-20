using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DLSS_Swapper;

internal static class AppDataReset
{
    const string ResetArgument = "--reset-all-local-app-data";
    const string CredentialResource = "DLSS Swapper";
    const string CredentialUserName = "proxy";
    const uint MbYesNo = 0x00000004;
    const uint MbIconWarning = 0x00000030;
    const uint MbDefButton2 = 0x00000100;
    const int IdYes = 6;

    internal static void RunHelperIfRequested()
    {
        var arguments = Environment.GetCommandLineArgs();
        if (arguments.Length != 3 ||
            string.Equals(arguments[1], ResetArgument, StringComparison.Ordinal) == false)
        {
            return;
        }

        try
        {
            if (int.TryParse(arguments[2], NumberStyles.None, CultureInfo.InvariantCulture, out var parentProcessId) == false)
            {
                throw new InvalidOperationException("The reset request did not contain a valid parent process ID.");
            }

            if (!WaitForParentToExit(parentProcessId) && !ConfirmResetWithUser())
            {
                Environment.Exit(0);
                return;
            }

            var storagePath = GetExpectedStoragePath();
            var configuredStoragePath = Storage.GetStorageFolder();
#if PORTABLE && DEBUG
            ValidateDeleteTargetPath(storagePath, configuredStoragePath, "DEBUG", "StoredData", "application data");
#elif PORTABLE
            ValidateDeleteTargetPath(storagePath, configuredStoragePath, "StoredData", null, "application data");
#elif DEBUG
            ValidateDeleteTargetPath(storagePath, configuredStoragePath, "DEBUG", "DLSS Swapper", "application data");
#else
            ValidateDeleteTargetPath(storagePath, configuredStoragePath, "DLSS Swapper", null, "application data");
#endif
            DeleteDirectoryWithRetries(storagePath);

#if !PORTABLE
            var tempPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "DLSS Swapper"));
            ValidateDeleteTargetPath(tempPath, Path.Combine(Path.GetTempPath(), "DLSS Swapper"), "DLSS Swapper", null, "temporary data");
            DeleteDirectoryWithRetries(tempPath);
#endif

            ClearProxyCredentials();

            StartApplication();
        }
        catch (Exception ex)
        {
            ShowResetError(ex.Message);
        }

        Environment.Exit(0);
    }

    internal static bool TryStart(out string? errorMessage)
    {
        try
        {
            var executablePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                throw new InvalidOperationException("The application executable could not be located.");
            }

            var startInfo = new ProcessStartInfo(executablePath)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
            };
            startInfo.ArgumentList.Add(ResetArgument);
            startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));

            if (Process.Start(startInfo) is null)
            {
                throw new InvalidOperationException("The reset process could not be started.");
            }

            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "Unable to start the local app data reset.");
            errorMessage = ex.Message;
            return false;
        }
    }

    static bool WaitForParentToExit(int parentProcessId)
    {
        var currentProcessName = Path.GetFileNameWithoutExtension(Environment.ProcessPath);
        if (parentProcessId <= 0 || parentProcessId == Environment.ProcessId || string.IsNullOrWhiteSpace(currentProcessName))
        {
            return false;
        }

        try
        {
            using var parentProcess = Process.GetProcessById(parentProcessId);
            if (!string.Equals(parentProcess.ProcessName, currentProcessName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (parentProcess.WaitForExit(TimeSpan.FromSeconds(60)) == false)
            {
                throw new TimeoutException("DLSS Swapper LLE did not close within 60 seconds. No app data was deleted.");
            }

            return true;
        }
        catch (ArgumentException)
        {
            // The process exited before the reset helper opened it; caller identity cannot be verified.
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Unable to inspect the parent process; require explicit user confirmation.
            return false;
        }
    }

    static bool ConfirmResetWithUser()
    {
        var result = MessageBox(
            IntPtr.Zero,
            "DLSS Swapper LLE was launched with the local app data reset option, but the parent application process could not be verified.\n\nDelete all local DLSS Swapper LLE settings, cache, and stored data?",
            "Confirm local app data reset",
            MbYesNo | MbIconWarning | MbDefButton2);
        return result == IdYes;
    }

    static string GetExpectedStoragePath()
    {
#if PORTABLE && DEBUG
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "StoredData", "DEBUG"));
#elif PORTABLE
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "StoredData"));
#elif DEBUG
        return Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLSS Swapper", "DEBUG"));
#else
        return Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLSS Swapper"));
#endif
    }

    static void ValidateDeleteTargetPath(
        string actualPath,
        string expectedPath,
        string expectedLeafName,
        string? expectedParentLeafName,
        string description)
    {
        if (string.IsNullOrWhiteSpace(actualPath) || string.IsNullOrWhiteSpace(expectedPath))
        {
            throw new InvalidOperationException($"Refusing to delete an empty {description} path.");
        }

        if (!Path.IsPathFullyQualified(actualPath) || !Path.IsPathFullyQualified(expectedPath))
        {
            throw new InvalidOperationException($"Refusing to delete a non-qualified {description} path: {actualPath}");
        }

        var normalizedActualPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(actualPath));
        var normalizedExpectedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedPath));
        var pathRoot = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(normalizedActualPath) ?? string.Empty);

        if (string.IsNullOrEmpty(normalizedActualPath)
            || string.Equals(normalizedActualPath, pathRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Refusing to delete a root {description} path: {normalizedActualPath}");
        }

        if (string.Equals(normalizedActualPath, normalizedExpectedPath, StringComparison.OrdinalIgnoreCase) == false)
        {
            throw new InvalidOperationException($"Refusing to delete an unexpected {description} path: {normalizedActualPath}");
        }

        var leafName = Path.GetFileName(normalizedActualPath);
        if (string.Equals(leafName, expectedLeafName, StringComparison.OrdinalIgnoreCase) == false)
        {
            throw new InvalidOperationException($"Refusing to delete an unexpected {description} folder name: {normalizedActualPath}");
        }

        if (expectedParentLeafName is not null)
        {
            var parentDirectory = Path.GetDirectoryName(normalizedActualPath);
            var parentLeafName = string.IsNullOrEmpty(parentDirectory) ? string.Empty : Path.GetFileName(parentDirectory);
            if (string.Equals(parentLeafName, expectedParentLeafName, StringComparison.OrdinalIgnoreCase) == false)
            {
                throw new InvalidOperationException($"Refusing to delete an unexpected {description} parent path: {normalizedActualPath}");
            }
        }

        if (IsReparsePoint(normalizedActualPath))
        {
            throw new InvalidOperationException($"Refusing to delete a reparse point {description} path: {normalizedActualPath}");
        }
    }

    static bool IsReparsePoint(string path)
    {
        try
        {
            return File.ResolveLinkTarget(path, returnFinalTarget: false) is not null
                || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    static void DeleteDirectoryWithRetries(string path)
    {
        for (var attempt = 1; attempt <= 10; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    if (IsReparsePoint(path))
                    {
                        throw new InvalidOperationException($"Refusing to delete a reparse point path: {path}");
                    }

                    StripReadOnlyAttributes(path);
                    Directory.Delete(path, recursive: true);
                }
                return;
            }
            catch (IOException) when (attempt < 10)
            {
                Thread.Sleep(250);
            }
            catch (UnauthorizedAccessException) when (attempt < 10)
            {
                Thread.Sleep(250);
            }
        }
    }

    static void StripReadOnlyAttributes(string rootPath)
    {
        if (!Directory.Exists(rootPath))
        {
            return;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };

        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(rootPath, "*", options))
            {
                ClearReadOnlyAttribute(entry);
            }
        }
        catch (IOException)
        {
            // Ignore transient enumeration errors; Directory.Delete retry loop will handle them.
        }
        catch (UnauthorizedAccessException)
        {
            // Ignore transient permission errors; Directory.Delete retry loop will handle them.
        }

        ClearReadOnlyAttribute(rootPath);
    }

    static void ClearReadOnlyAttribute(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReparsePoint) == 0 && (attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    static void ClearProxyCredentials()
    {
        try
        {
            var vault = new Windows.Security.Credentials.PasswordVault();
            var credentials = vault.Retrieve(CredentialResource, CredentialUserName);
            vault.Remove(credentials);
        }
        catch (COMException ex) when (ex.HResult == -2147023728)
        {
            // The credential does not exist.
        }
        catch (COMException ex)
        {
            ShowResetError($"Local data folders were removed, but saved proxy credentials could not be cleared.\n\n{ex.Message}");
        }
    }

    static void StartApplication()
    {
        var executablePath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new InvalidOperationException("The application executable could not be located for restart.");
        }

        var startInfo = new ProcessStartInfo(executablePath)
        {
            UseShellExecute = true,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The application could not be restarted after reset.");
    }

    static void ShowResetError(string errorMessage)
    {
        _ = MessageBox(
            IntPtr.Zero,
            $"DLSS Swapper LLE could not completely reset its local app data.\n\n{errorMessage}",
            "Reset local app data failed",
            0x00000010);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);
}
