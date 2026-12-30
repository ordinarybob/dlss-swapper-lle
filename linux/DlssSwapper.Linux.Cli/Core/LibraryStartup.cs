using DlssSwapper.Shared;

namespace DlssSwapper.Linux.Cli.Core;

public sealed record LibraryStartupResult(DllCatalog? Catalog, PersistentLibrary? Library, string? Error)
{
    public bool Succeeded => Catalog is not null && Library is not null && Error is null;
}

public static class LibraryStartup
{
    public static async Task<DllCatalog?> RefreshForVersionAsync(HttpClient http, PersistentLibrary library,
        string version, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (library.ReadState(state => state.LastLaunchVersion) == version) return null;
        var path = Path.Combine(library.StateDirectory, "manifest.json");
        // A fresh installation already loaded its bundled catalog. Existing installations
        // refresh from the catalog source, never by comparing embedded/cached byte lengths.
        var catalog = File.Exists(path)
            ? await DllCatalogRefresh.FetchAsync(http, path, cancellationToken).ConfigureAwait(false)
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        library.UpdateState(state => state.LastLaunchVersion = version);
        return catalog;
    }

    internal static DllCatalog LoadVerifiedCatalog(string catalogPath, string fallbackCatalogPath)
    {
        if (!TryLoadVerifiedWithFreshness(catalogPath, fallbackCatalogPath, out var catalog, out var errorMessage))
        {
            throw new InvalidDataException(errorMessage ?? "Neither DLL catalog could be loaded.");
        }

        return catalog;
    }

    // Loading must not create defaults on disk or replace unreadable user data.
    public static LibraryStartupResult Load(string catalogPath, LibraryStateStore stateStore,
        string? fallbackCatalogPath = null, bool verifySignature = false)
    {
        ArgumentNullException.ThrowIfNull(stateStore);
        DllCatalog catalog;
        if (verifySignature && fallbackCatalogPath is not null)
        {
            if (!TryLoadVerifiedWithFreshness(catalogPath, fallbackCatalogPath, out var loaded, out var errorMessage))
            {
                return new(null, null, errorMessage);
            }

            catalog = loaded;
        }
        else
        {
            try { catalog = DllCatalog.Load(catalogPath, verifySignature); }
            catch (Exception error)
            {
                if (fallbackCatalogPath is null)
                    return new(null, null,
                        $"The DLL catalog could not be loaded. Check this file and then retry:\n{catalogPath}\n\n{error.Message}");
                try { catalog = DllCatalog.Load(fallbackCatalogPath, verifySignature); }
                catch (Exception fallbackError)
                {
                    return new(null, null,
                        $"Neither DLL catalog could be loaded. No saved data was replaced. Check these files and retry:\n{catalogPath}: {error.Message}\n{fallbackCatalogPath}: {fallbackError.Message}");
                }
            }
        }
        try { return new(catalog, new PersistentLibrary(stateStore), null); }
        catch (Exception error)
        {
            return new(catalog, null,
                $"Your saved library could not be loaded. No saved data was replaced. Check the file or restore a known-good backup, then retry:\n{stateStore.StatePath}\n\n{error.Message}");
        }
    }

    private static bool TryLoadVerifiedWithFreshness(
        string catalogPath,
        string fallbackCatalogPath,
        out DllCatalog catalog,
        out string? errorMessage)
    {
        catalog = null!;
        errorMessage = null;

        var primaryText = TryReadVerifiedText(catalogPath, out var primaryError);
        var fallbackText = TryReadVerifiedText(fallbackCatalogPath, out var fallbackError);

        if (primaryText is not null && fallbackText is not null)
        {
            var primaryHasDate = ManifestSignatureVerifier.TryGetSignatureDate(primaryText, out var primaryDate);
            var fallbackHasDate = ManifestSignatureVerifier.TryGetSignatureDate(fallbackText, out var fallbackDate);
            var preferFallback = fallbackHasDate && (!primaryHasDate || fallbackDate > primaryDate);

            if (preferFallback)
            {
                try
                {
                    catalog = DllCatalog.LoadFromJson(fallbackText);
                    TryWriteCatalogAtomically(catalogPath, fallbackText);
                    return true;
                }
                catch (Exception error)
                {
                    fallbackError = error;
                }

                try
                {
                    catalog = DllCatalog.LoadFromJson(primaryText);
                    return true;
                }
                catch (Exception error)
                {
                    primaryError = error;
                }
            }
            else
            {
                try
                {
                    catalog = DllCatalog.LoadFromJson(primaryText);
                    return true;
                }
                catch (Exception error)
                {
                    primaryError = error;
                }

                try
                {
                    catalog = DllCatalog.LoadFromJson(fallbackText);
                    return true;
                }
                catch (Exception error)
                {
                    fallbackError = error;
                }
            }
        }
        else if (primaryText is not null)
        {
            try
            {
                catalog = DllCatalog.LoadFromJson(primaryText);
                return true;
            }
            catch (Exception error)
            {
                primaryError = error;
            }
        }
        else if (fallbackText is not null)
        {
            try
            {
                catalog = DllCatalog.LoadFromJson(fallbackText);
                return true;
            }
            catch (Exception error)
            {
                fallbackError = error;
            }
        }

        errorMessage =
            $"Neither DLL catalog could be loaded. No saved data was replaced. Check these files and retry:\n{catalogPath}: {primaryError?.Message ?? "Failed to load."}\n{fallbackCatalogPath}: {fallbackError?.Message ?? "Failed to load."}";
        return false;
    }

    private static string? TryReadVerifiedText(string path, out Exception? error)
    {
        error = null;
        try
        {
            var text = File.ReadAllText(path);
            if (!ManifestSignatureVerifier.Verify(text))
            {
                error = new InvalidDataException("DLL catalog failed ECDSA signature verification.");
                return null;
            }

            return text;
        }
        catch (Exception ex)
        {
            error = ex;
            return null;
        }
    }

    private static void TryWriteCatalogAtomically(string destinationPath, string content)
    {
        string? temporaryPath = null;
        try
        {
            var fullPath = Path.GetFullPath(destinationPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (directory is null)
            {
                return;
            }

            Directory.CreateDirectory(directory);
            temporaryPath = fullPath + ".update-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temporaryPath, content);
            File.Move(temporaryPath, fullPath, overwrite: true);
            temporaryPath = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Best-effort cache refresh; ignore read-only or inaccessible destinations.
        }
        finally
        {
            if (temporaryPath is not null && File.Exists(temporaryPath))
            {
                try { File.Delete(temporaryPath); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
