using System;
using System.Buffers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;

namespace DLSS_Swapper.Helpers;

public partial class FileDownloader : ObservableObject
{
    /// <summary>
    /// Percent, 0.0 to 100.0
    /// </summary>
    [ObservableProperty]
    public partial double Percent { get; set; } = 0.0;

    /// <summary>
    /// True while the total download size is unknown.
    /// </summary>
    [ObservableProperty]
    public partial bool IsIndeterminate { get; set; } = true;

    [ObservableProperty]
    public partial long DownloadedBytes { get; set; } = 0L;

    [ObservableProperty]
    public partial long TotalBytesToDownload { get; set; } = 0L;

    public Guid Guid { get; } = Guid.NewGuid();

    public const int BufferSize = 65536;

    public string LogPrefix { get; set; } = string.Empty;

    readonly string _url;
    readonly int _timerInterval;

    public FileDownloader(string url, int timerInterval = 100)
    {
        _url = url;
        _timerInterval = timerInterval;
    }

    public async Task<bool> DownloadFileToStreamAsync(Stream outputStream, CancellationToken cancellationToken = default(CancellationToken), Action<HttpStatusCode>? statusCodeCallback = null, Action<long, long, double>? progressCallback = null, string? userAgent = null, long? maxBytes = null)
    {
        ArgumentNullException.ThrowIfNull(outputStream);
        if (maxBytes.HasValue)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(maxBytes.Value, nameof(maxBytes));
        }

        var totalBytesRead = 0L;
        var lastReportedPercent = 0.0;
        var lastReportedBytes = 0L;
        var contentLength = -1L;
        var transferCompleted = 0;

        System.Timers.Timer? uiUpdateTimer = null;

        if (string.IsNullOrWhiteSpace(LogPrefix))
        {
            LogPrefix = $"{Guid.ToString("D")} - ";
        }

        if (_timerInterval > 0)
        {
            uiUpdateTimer = new System.Timers.Timer(_timerInterval)
            {
                AutoReset = true,
            };
            uiUpdateTimer.Elapsed += (sender, e) =>
            {
                var shouldUpdate = false;
                var newPercent = 0.0;
                var currentTotal = Interlocked.Read(ref contentLength);
                var currentRead = Interlocked.Read(ref totalBytesRead);
                // If we don't have a positive content length we don't calculate percent, but we do calculate bytes changed
                if (currentTotal <= 0)
                {
                    if (currentRead != lastReportedBytes)
                    {
                        lastReportedBytes = currentRead;
                        shouldUpdate = true;
                    }
                }
                else
                {
                    newPercent = (currentRead / (double)currentTotal) * 100.0;
                    if (lastReportedPercent != newPercent)
                    {
                        lastReportedPercent = newPercent;
                        shouldUpdate = true;
                    }
                }

                if (shouldUpdate)
                {
                    App.CurrentApp.RunOnUIThread(() =>
                    {
                        if (Volatile.Read(ref transferCompleted) != 0) return;
                        DownloadedBytes = currentRead;
                        Percent = newPercent;

                        progressCallback?.Invoke(DownloadedBytes, TotalBytesToDownload, Percent);
                    });
                }
            };
        }

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            Logger.Verbose($"{LogPrefix}Starting download of {_url}");

            using var request = new HttpRequestMessage(HttpMethod.Get, _url);
            if (userAgent == string.Empty)
                request.Headers.TryAddWithoutValidation("User-Agent", string.Empty);
            else if (userAgent is not null)
                request.Headers.Add("User-Agent", userAgent);
            using (var response = await App.CurrentApp.HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                Logger.Verbose($"{LogPrefix}Status Code: {response.StatusCode}");
                statusCodeCallback?.Invoke(response.StatusCode);

                response.EnsureSuccessStatusCode();

                var finalUri = response.RequestMessage?.RequestUri;
                if (finalUri is not null && !string.Equals(finalUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Refusing non-HTTPS download URL scheme '{finalUri.Scheme}'.");
                }

                if (Settings.Instance.LoggingLevel == LoggingLevel.Verbose)
                {
                    Logger.Verbose($"{LogPrefix}HTTP Version: {response.Version}");
                    if (response.RequestMessage?.Headers is not null)
                    {
                        foreach (var header in response.RequestMessage.Headers)
                        {
                            Logger.Verbose($"{LogPrefix}Request Header {header.Key}: {string.Join(", ", header.Value)}");
                        }
                    }

                    if (response.Headers is not null)
                    {
                        foreach (var header in response.Headers)
                        {
                            Logger.Verbose($"{LogPrefix}Response Header {header.Key}: {string.Join(", ", header.Value)}");
                        }
                    }

                    if (response.Content.Headers is not null)
                    {
                        foreach (var header in response.Content.Headers)
                        {
                            Logger.Verbose($"{LogPrefix}Content Header {header.Key}: {string.Join(", ", header.Value)}");
                        }
                    }
                }

                var responseContentLength = response.Content.Headers?.ContentLength ?? -1;
                if (maxBytes.HasValue && responseContentLength > maxBytes.Value)
                {
                    throw new InvalidDataException($"Download exceeds the maximum allowed size ({maxBytes.Value} bytes).");
                }
                Interlocked.Exchange(ref contentLength, responseContentLength);

                App.CurrentApp.RunOnUIThread(() =>
                {
                    Percent = 0.0;
                    // Stay on IsIndeterminate if there is no content length
                    IsIndeterminate = responseContentLength <= 0;
                    TotalBytesToDownload = responseContentLength;
                });

                uiUpdateTimer?.Start();

                using (var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                {
                    var bytesRead = 0;
                    while ((bytesRead = await responseStream.ReadAsync(buffer.AsMemory(0, BufferSize), cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (maxBytes.HasValue && Interlocked.Read(ref totalBytesRead) > maxBytes.Value - bytesRead)
                        {
                            throw new InvalidDataException($"Download exceeds the maximum allowed size ({maxBytes.Value} bytes).");
                        }

                        await outputStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                        Interlocked.Add(ref totalBytesRead, bytesRead);
                    }
                }
            }

            Interlocked.Exchange(ref transferCompleted, 1);
            var finalBytesRead = Interlocked.Read(ref totalBytesRead);
            var finalContentLength = Interlocked.Read(ref contentLength);
            App.CurrentApp.RunOnUIThread(() =>
            {
                DownloadedBytes = finalBytesRead;
                TotalBytesToDownload = finalContentLength > 0 ? finalContentLength : finalBytesRead;
                IsIndeterminate = false;
                Percent = 100.0;
                progressCallback?.Invoke(DownloadedBytes, TotalBytesToDownload, Percent);
            });

            Logger.Verbose($"{LogPrefix}Complete. Read {finalBytesRead} bytes from {_url}");
            return true;
        }
        catch (TaskCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Still throw the exception, but don't log it because it was cancelled by the user.
            throw;
        }
        catch (HttpRequestException err) when (err.StatusCode == HttpStatusCode.NotFound)
        {
            Logger.Error(err, $"{LogPrefix} could not download {_url}");
            throw;
        }
        catch (Exception err)
        {
            if (cancellationToken.IsCancellationRequested == false)
            {
                Logger.Error(err, $"{LogPrefix} could not download {_url}");
            }
            throw;
        }
        finally
        {
            Interlocked.Exchange(ref transferCompleted, 1);
            uiUpdateTimer?.Stop();
            uiUpdateTimer?.Dispose();
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
