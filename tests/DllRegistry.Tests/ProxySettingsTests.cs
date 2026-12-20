using DLSS_Swapper;
using Windows.Security.Credentials;
using Xunit;

namespace DllRegistry.Tests;

[Collection("StaticState")]
public sealed class ProxySettingsTests
{
    [Fact]
    public void SaveAndLoad_ValidatesUrlsPreservesStateOnVaultFailureAndDeletesCleanly()
    {
        var previousProxy = Settings.ProxySettings;
        var previousStored = PasswordVault.Stored;
        var previousFail = PasswordVault.Fail;
        try
        {
            PasswordVault.Stored = null;
            PasswordVault.Fail = false;
            var settings = Settings.ProxySettings = new ProxySettings();

            Assert.True(settings.SaveIfRequired("http://proxy.example:8080", "user", "secret"));
            var saved = PasswordVault.Stored;
            Assert.NotNull(saved);

            foreach (var invalid in new[]
            {
                "",
                "proxy",
                "ftp://proxy.example",
                "http://user:pass@proxy.example",
                "http://proxy.example/path",
                "http://proxy.example?q=1",
                "http://proxy.example/#fragment",
            })
            {
                Assert.False(settings.SaveIfRequired(invalid, null, null));
            }

            Assert.False(settings.SaveIfRequired("https://proxy.example", null, "secret"));
            Assert.Same(saved, PasswordVault.Stored);

            PasswordVault.Fail = true;
            Assert.False(settings.SaveIfRequired("https://other.example", null, null));
            Assert.False(settings.SaveIfRequired(null, null, null));
            Assert.Equal("http://proxy.example:8080", settings.Server);
            Assert.Equal("user", settings.Username);
            Assert.Equal("secret", settings.Password);

            PasswordVault.Fail = false;
            Settings.ProxySettings = new ProxySettings();
            Settings.ProxySettings.LoadIfNeeded();
            Assert.Equal(settings.Server, Settings.ProxySettings.Server);
            Assert.Equal("secret", Settings.ProxySettings.Password);

            Assert.True(Settings.ProxySettings.SaveIfRequired(null, null, null));
            Assert.Equal(string.Empty, Settings.ProxySettings.Server);
            Assert.Null(PasswordVault.Stored);
            Assert.True(Settings.ProxySettings.SaveIfRequired(null, null, null));
        }
        finally
        {
            Settings.ProxySettings = previousProxy;
            PasswordVault.Stored = previousStored;
            PasswordVault.Fail = previousFail;
        }
    }
}
