using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.Shell.Common;

namespace DLSS_Swapper.Helpers;

internal class FileSystemHelper
{
    internal struct FileFilter
    {
        public string Name { get; }
        public string Spec { get; }

        public FileFilter(string name, string spec)
        {
            Name = name;
            Spec = spec;
        }
    }

    const int ERROR_CANCELLED = unchecked((int)0x800704c7);

    internal static string OpenFolder(nint hWnd, string? defaultPath = null, string? okButtonLabel = null)
    {
        var folders = OpenFolderInternal(hWnd, false, defaultPath, okButtonLabel);
        return folders.Count == 1 ? folders[0] : string.Empty;
    }

    internal static List<string> OpenMultipleFolders(nint hWnd, string? defaultPath = null, string? okButtonLabel = null)
    {
        return OpenFolderInternal(hWnd, true, defaultPath, okButtonLabel);
    }

    static List<string> OpenFolderInternal(nint hWnd, bool pickMultiple, string? defaultPath, string? okButtonLabel)
    {
        try
        {
            var hResult = PInvoke.CoCreateInstance<IFileOpenDialog>(typeof(FileOpenDialog).GUID, null, CLSCTX.CLSCTX_INPROC_SERVER, out var folderOpenDialog);
            if (hResult < 0)
            {
                Marshal.ThrowExceptionForHR(hResult);
            }

            var options = FILEOPENDIALOGOPTIONS.FOS_PICKFOLDERS | FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM;
            if (pickMultiple)
            {
                options |= FILEOPENDIALOGOPTIONS.FOS_ALLOWMULTISELECT;
            }
            folderOpenDialog.SetOptions(options);

            // If no default is provided (or doesn't exist) use My Computer.
            if (string.IsNullOrWhiteSpace(defaultPath) || Directory.Exists(defaultPath) == false)
            { 
                defaultPath = Environment.GetFolderPath(Environment.SpecialFolder.MyComputer);
            }

            hResult = PInvoke.SHCreateItemFromParsingName<IShellItem>(defaultPath, null, out var directoryShellItem);
            if (hResult < 0)
            {
                Marshal.ThrowExceptionForHR(hResult);
            }

            folderOpenDialog.SetFolder((IShellItem)directoryShellItem);
            folderOpenDialog.SetDefaultFolder((IShellItem)directoryShellItem);
            if (string.IsNullOrWhiteSpace(okButtonLabel) == false)
            {
                folderOpenDialog.SetOkButtonLabel(okButtonLabel);
            }
            folderOpenDialog.Show(new HWND(hWnd));

            var results = new List<string>();
            if (pickMultiple)
            {
                folderOpenDialog.GetResults(out var selectedItems);
                selectedItems.GetCount(out uint count);
                for (uint index = 0; index < count; index++)
                {
                    selectedItems.GetItemAt(index, out var selectedItem);
                    results.Add(GetFileSystemPath(selectedItem));
                }
            }
            else
            {
                folderOpenDialog.GetResult(out var selectedItem);
                results.Add(GetFileSystemPath(selectedItem));
            }

            return results;
        }
        catch (COMException ex) when (ex.HResult == ERROR_CANCELLED)
        {
            // NOOP
            return new List<string>();
        }
    }

    static unsafe string GetFileSystemPath(IShellItem shellItem)
    {
        PWSTR value;
        shellItem.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &value);
        try
        {
            return value.ToString();
        }
        finally
        {
            Marshal.FreeCoTaskMem((nint)value.Value);
        }
    }

    internal static string OpenFile(nint hWnd, IReadOnlyList<FileFilter>? filters, string? defaultPath = null, string? defaultExtension = null, string? okButtonLabel = null)
    {
        var openedFile = OpenFileInternal(hWnd, false, filters, defaultPath, defaultExtension, okButtonLabel);
        if (openedFile.Count == 1)
        {
            return openedFile[0];
        }
        return string.Empty;
    }

    internal static List<string> OpenMultipleFiles(nint hWnd, IReadOnlyList<FileFilter>? filters, string? defaultPath = null, string? defaultExtension = null, string? okButtonLabel = null)
    {
        return OpenFileInternal(hWnd, true, filters, defaultPath, defaultExtension, okButtonLabel);
    }

    static List<string> OpenFileInternal(nint hWnd, bool pickMultiple, IReadOnlyList<FileFilter>? filters, string? defaultPath = null, string? defaultExtension = null, string? okButtonLabel = null)
    {
        try
        {
            var hResult = PInvoke.CoCreateInstance<IFileOpenDialog>(typeof(FileOpenDialog).GUID, null, CLSCTX.CLSCTX_INPROC_SERVER, out var fileOpenDialog);
            if (hResult < 0)
            {
                Marshal.ThrowExceptionForHR(hResult);
            }

            if (filters is null || filters.Count == 0)
            {
                filters = new List<FileFilter>()
                {
                    new FileFilter("All files", "*.*")
                }.AsReadOnly();
            }

            var extensions = CreateFilterSpecs(filters, out var unmanagedFilterStrings);
            try
            {
                fileOpenDialog.SetFileTypes(extensions);
            }
            finally
            {
                FreeFilterStrings(unmanagedFilterStrings);
            }

            // If no default is provided (or doesn't exist) use My Computer.
            if (string.IsNullOrWhiteSpace(defaultPath) || Directory.Exists(defaultPath) == false)
            {
                defaultPath = Environment.GetFolderPath(Environment.SpecialFolder.MyComputer);
            }

            hResult = PInvoke.SHCreateItemFromParsingName<IShellItem>(defaultPath, null, out var directoryShellItem);
            if (hResult < 0)
            {
                Marshal.ThrowExceptionForHR(hResult);
            }

            fileOpenDialog.SetFolder((IShellItem)directoryShellItem);
            fileOpenDialog.SetDefaultFolder((IShellItem)directoryShellItem);

            if (string.IsNullOrWhiteSpace(okButtonLabel) == false)
            {
                fileOpenDialog.SetOkButtonLabel(okButtonLabel);
            }

            if (string.IsNullOrWhiteSpace(defaultExtension) == false)
            {
                fileOpenDialog.SetDefaultExtension(defaultExtension);
            }

            if (pickMultiple)
            {
                fileOpenDialog.SetOptions(FILEOPENDIALOGOPTIONS.FOS_ALLOWMULTISELECT | FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM);
            }
            else
            {
                fileOpenDialog.SetOptions(FILEOPENDIALOGOPTIONS.FOS_FORCEFILESYSTEM);
            }

            fileOpenDialog.Show(new HWND(hWnd));

            var results = new List<string>();

            if (pickMultiple)
            {
                fileOpenDialog.GetResults(out var ppsiArray);

                unsafe
                {
                    ppsiArray.GetCount(out uint count);
                    for (uint i = 0; i < count; ++i)
                    {
                        ppsiArray.GetItemAt(i, out var ppsi);

                        if (ppsi is null)
                        {
                            throw new Exception("Failed to get result from file open dialog.");
                        }

                        PWSTR filename;
                        ppsi.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &filename);
                        try
                        {
                            var pathName = filename.ToString();
                            results.Add(pathName);
                        }
                        finally
                        {
                            Marshal.FreeCoTaskMem((nint)filename.Value);
                        }
                    }
                }
            }
            else
            {
                fileOpenDialog.GetResult(out var ppsi);

                if (ppsi is null)
                {
                    throw new Exception("Failed to get result from file open dialog.");
                }

                unsafe
                {
                    PWSTR filename;
                    ppsi.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &filename);
                    try
                    {
                        var pathName = filename.ToString();
                        results.Add(pathName);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem((nint)filename.Value);
                    }
                }
            }

            return results;
        }
        catch (COMException ex) when (ex.HResult == ERROR_CANCELLED)
        {
            // NOOP
            return new List<string>();
        }
    }

    internal static string SaveFile(nint hWnd, IReadOnlyList<FileFilter>? filters, string? defaultPath = null, string? defaultFileName = null, string? defaultExtension = null, string? okButtonLabel = null)
    {
        try
        {
            var hResult = PInvoke.CoCreateInstance<IFileSaveDialog>(typeof(FileSaveDialog).GUID, null, CLSCTX.CLSCTX_INPROC_SERVER, out var fileSaveDialog);
            if (hResult < 0)
            {
                Marshal.ThrowExceptionForHR(hResult);
            }

            if (filters is null || filters.Count == 0)
            {
                filters = new List<FileFilter>()
                {
                    new FileFilter("All files", "*.*")
                }.AsReadOnly();
            }

            var extensions = CreateFilterSpecs(filters, out var unmanagedFilterStrings);
            try
            {
                fileSaveDialog.SetFileTypes(extensions);
            }
            finally
            {
                FreeFilterStrings(unmanagedFilterStrings);
            }

            // If no default is provided (or doesn't exist) use My Computer.
            if (string.IsNullOrWhiteSpace(defaultPath) || Directory.Exists(defaultPath) == false)
            {
                defaultPath = Environment.GetFolderPath(Environment.SpecialFolder.MyComputer);
            }

            hResult = PInvoke.SHCreateItemFromParsingName<IShellItem>(defaultPath, null, out var directoryShellItem);
            if (hResult < 0)
            {
                Marshal.ThrowExceptionForHR(hResult);
            }

            fileSaveDialog.SetFolder((IShellItem)directoryShellItem);
            fileSaveDialog.SetDefaultFolder((IShellItem)directoryShellItem);

            if (string.IsNullOrWhiteSpace(okButtonLabel) == false)
            {
                fileSaveDialog.SetOkButtonLabel(okButtonLabel);
            }

            if (string.IsNullOrWhiteSpace(defaultFileName) == false)
            {
                fileSaveDialog.SetFileName(defaultFileName);
            }

            if (string.IsNullOrWhiteSpace(defaultExtension) == false)
            {
                fileSaveDialog.SetDefaultExtension(defaultExtension);
            }

            fileSaveDialog.Show(new HWND(hWnd));

            fileSaveDialog.GetResult(out var ppsi);

            unsafe
            {
                PWSTR filename;
                ppsi.GetDisplayName(SIGDN.SIGDN_FILESYSPATH, &filename);
                try
                {
                    var pathName = filename.ToString();
                    return pathName;
                }
                finally
                {
                    Marshal.FreeCoTaskMem((nint)filename.Value);
                }
            }
        }
        catch (COMException ex) when (ex.HResult == ERROR_CANCELLED)
        {
            // NOOP
            return string.Empty;
        }
    }

    internal static void OpenFolderInExplorer(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var startInfo = new ProcessStartInfo("explorer.exe")
        {
            UseShellExecute = true,
        };
        startInfo.ArgumentList.Add(path);
        using var process = Process.Start(startInfo);
    }

    static unsafe COMDLG_FILTERSPEC[] CreateFilterSpecs(
        IReadOnlyList<FileFilter> filters,
        out IntPtr[] unmanagedStrings)
    {
        var extensions = new COMDLG_FILTERSPEC[filters.Count];
        unmanagedStrings = new IntPtr[filters.Count * 2];
        try
        {
            for (var i = 0; i < filters.Count; ++i)
            {
                var specPointer = Marshal.StringToHGlobalUni(filters[i].Spec);
                unmanagedStrings[i * 2] = specPointer;
                var namePointer = Marshal.StringToHGlobalUni(filters[i].Name);
                unmanagedStrings[(i * 2) + 1] = namePointer;
                extensions[i] = new COMDLG_FILTERSPEC
                {
                    pszSpec = (char*)specPointer,
                    pszName = (char*)namePointer,
                };
            }

            return extensions;
        }
        catch
        {
            FreeFilterStrings(unmanagedStrings);
            throw;
        }
    }

    static void FreeFilterStrings(IEnumerable<IntPtr> unmanagedStrings)
    {
        foreach (var pointer in unmanagedStrings)
        {
            if (pointer != IntPtr.Zero)
            {
                Marshal.FreeHGlobal(pointer);
            }
        }
    }

    internal static void OpenFolderInExplorerSelectFile(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        foreach (var ch in path)
        {
            if (ch == '"' || char.IsControl(ch))
            {
                throw new ArgumentException("File path contains invalid characters.", nameof(path));
            }
        }
        var startInfo = new ProcessStartInfo("explorer.exe")
        {
            UseShellExecute = true,
            Arguments = $"/select,\"{path}\"",
        };
        using var process = Process.Start(startInfo);
    }
}
