using System.IO.Compression;
using DlssSwapper.Linux.Cli.Core;
using Xunit;

namespace DlssSwapper.Linux.Tests;

public sealed class TranslationDocumentTests
{
    [Fact]
    public async Task TranslationDocument_RoundTripZipExportAndFailedLoadPreservation()
    {
        var root = Directory.CreateTempSubdirectory("lle-translation-document-");
        try
        {
            var source = new Translations("en-US");
            var document = new TranslationDocument(source);
            const string key = "General_Cancel";
            const string translated = "Line one, \"quoted\"\n第二行";
            document.Rows[key] = document.Rows[key] with { NewTranslation = translated };
            foreach (var extension in new[] { "json", "csv" })
            {
                var path = Path.Combine(root.FullName, "draft." + extension);
                await document.SaveAsync(path);
                var loaded = new TranslationDocument(source);
                loaded.Load(path);
                Assert.Single(loaded.Edits());
                Assert.Equal(translated, loaded.Edits()[key]);
                Assert.Equal(source.Get(key, ""), loaded.Rows[key].SourceTranslation);
            }

            var bad = Path.Combine(root.FullName, "bad.csv");
            await File.WriteAllTextAsync(bad, "key,NewTranslations\nOnly-one-field");
            Assert.Throws<IOException>(() => document.Load(bad));
            Assert.Equal(translated, document.Edits()[key]);
            var zipPath = Path.Combine(root.FullName, "translations.zip");
            await document.PublishAsync(zipPath);
            using (var zip = ZipFile.OpenRead(zipPath))
            {
                Assert.Equal("Resources.resw", Assert.Single(zip.Entries).FullName);
                var xmlPath = Path.Combine(root.FullName, "Resources.resw");
                zip.Entries[0].ExtractToFile(xmlPath);
                Assert.Equal(translated, Translations.Read(xmlPath)[key]);
            }

            var before = await File.ReadAllBytesAsync(zipPath);
            document.Rows[key] = document.Rows[key] with { NewTranslation = "\0" };
            await Assert.ThrowsAsync<ArgumentException>(() => document.PublishAsync(zipPath));
            Assert.Equal(before, await File.ReadAllBytesAsync(zipPath));
            await Assert.ThrowsAsync<IOException>(() => document.SaveAsync(zipPath));
            document.Rows[key] = document.Rows[key] with { NewTranslation = "" };
            await Assert.ThrowsAsync<IOException>(() => document.PublishAsync(zipPath));
            Assert.Equal(before, await File.ReadAllBytesAsync(zipPath));
            Assert.Empty(Directory.GetFiles(root.FullName, "*.tmp"));
        }
        finally
        {
            root.Delete(true);
        }
    }
}
