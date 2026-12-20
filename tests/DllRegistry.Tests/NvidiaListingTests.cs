using System.Text;
using DLSS_Swapper.Data.NVIDIA;
using Xunit;

namespace DllRegistry.Tests;

public sealed class NvidiaListingTests
{
    const string RootUrl = "https://example.invalid";

    static string Page(bool more, string key, string marker = "") =>
        $"<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><IsTruncated>{more.ToString().ToLowerInvariant()}</IsTruncated><NextMarker>{marker}</NextMarker><Contents><Key>{key}</Key><Size>1</Size></Contents></ListBucketResult>";

    [Fact]
    public async Task ReadAllAsync_FollowsEscapedMarkersLastKeyFallbackRejectsLoopAndRespectsCancellation()
    {
        var requests = new List<string>();
        var result = await ListBucketResult.ReadAllAsync(
            RootUrl,
            async (url, output, token) =>
            {
                requests.Add(url);
                var xml = requests.Count == 1 ? Page(true, "first/key", "next/key") : Page(false, "second/key");
                await output.WriteAsync(Encoding.UTF8.GetBytes(xml), token);
            },
            CancellationToken.None);

        Assert.Equal(2, result.Count);
        Assert.Equal("second/key", result[1].Key);
        Assert.Equal([RootUrl, RootUrl + "?marker=next%2Fkey"], requests);

        requests.Clear();
        _ = await ListBucketResult.ReadAllAsync(
            RootUrl,
            async (url, output, token) =>
            {
                requests.Add(url);
                await output.WriteAsync(Encoding.UTF8.GetBytes(Page(requests.Count == 1, "last/key")), token);
            },
            CancellationToken.None);
        Assert.Equal(RootUrl + "?marker=last%2Fkey", requests[1]);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ListBucketResult.ReadAllAsync(
                RootUrl,
                async (_, output, token) => await output.WriteAsync(Encoding.UTF8.GetBytes(Page(true, "same")), token),
                CancellationToken.None));

        using var cancel = new CancellationTokenSource();
        var calls = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ListBucketResult.ReadAllAsync(
                RootUrl,
                async (_, output, token) =>
                {
                    calls++;
                    await output.WriteAsync(Encoding.UTF8.GetBytes(Page(true, "first")), token);
                    cancel.Cancel();
                },
                cancel.Token));
        Assert.Equal(1, calls);
    }
}
