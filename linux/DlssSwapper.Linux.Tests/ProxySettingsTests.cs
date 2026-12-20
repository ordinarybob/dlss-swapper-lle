using System.Text.Json;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class ProxySettingsTests
{
    [Fact]
    public void ProxySettings_ValidationCredentialsPersistenceAndReset()
    {
        var settings = new ProxySettings("http://localhost:8181", "fixture-user", "fixture-id");
        var proxy = settings.CreateProxy("fixture-password");
        Assert.Equal(settings.Address(), proxy.GetProxy(new Uri("https://ngx.download.nvidia.com/")));
        Assert.Equal("fixture-password", proxy.Credentials?.GetCredential(settings.Address(), "Basic")?.Password);
        foreach (var invalid in new[] { "", "localhost:8181", "file:///tmp/proxy", "http://user:pass@localhost:8181", "http://localhost/path", "http://localhost/?query" })
        {
            Assert.Throws<IOException>(() => _ = new ProxySettings(invalid).Address());
        }

        Assert.Throws<IOException>(() => settings.CreateProxy(null));
        var root = Directory.CreateTempSubdirectory("lle-proxy-fixture-");
        try
        {
            var library = new PersistentLibrary(new LibraryStateStore(root.FullName));
            library.UpdateState(state => state.Proxy = settings);
            var reopened = new PersistentLibrary(new LibraryStateStore(root.FullName));
            Assert.Equal(settings, reopened.State.Proxy);
            Assert.DoesNotContain("fixture-password", JsonSerializer.Serialize(reopened.State), StringComparison.Ordinal);
            reopened.UpdateState(state => state.Proxy = null);
            Assert.Null(new PersistentLibrary(new LibraryStateStore(root.FullName)).State.Proxy);
        }
        finally
        {
            root.Delete(true);
        }
    }
}
