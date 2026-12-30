using System;
using System.Configuration;
using Xunit;

namespace DotNetCommander.Tests
{
    public class SettingsMigrationTests
    {
        private sealed class SampleSettings : ApplicationSettingsBase
        {
            [UserScopedSetting, DefaultSettingValue("default")]
            public string Language { get => (string)this[nameof(Language)]; set => this[nameof(Language)] = value; }

            [UserScopedSetting, DefaultSettingValue("42")]
            public int Size { get => (int)this[nameof(Size)]; set => this[nameof(Size)] = value; }

            [UserScopedSetting, DefaultSettingValue("kept")]
            public string Broken { get => (string)this[nameof(Broken)]; set => this[nameof(Broken)] = value; }
        }

        [Fact]
        public void ApplicationSettingsUsesStableProvider()
        {
            Assert.IsType<StableSettingsProvider>(DotNetCommander.Properties.Settings.Default.Properties[nameof(DotNetCommander.Properties.Settings.UiLanguage)].Provider);
        }

        [Fact]
        public void CopiesCompatibleValuesAndSkipsInvalidOrUnreadableValues()
        {
            var settings = new SampleSettings();
            bool migrated = SettingsStorage.CopyCompatibleSettings(settings, name => name switch
            {
                nameof(SampleSettings.Language) => "uk",
                nameof(SampleSettings.Size) => "not an integer",
                _ => throw new InvalidOperationException("bad value")
            });

            Assert.True(migrated);
            Assert.Equal("uk", settings.Language);
            Assert.Equal(42, settings.Size);
            Assert.Equal("kept", settings.Broken);
        }

        [Fact]
        public void StableProviderPersistsAndRestoresTypedValuesInChosenFile()
        {
            using var temp = new TemporaryDirectory();
            string path = temp.GetPath("user.config");
            var settings = new SampleSettings();
            var provider = new StableSettingsProvider(path);
            provider.Initialize(null, null);
            var values = new SettingsPropertyValueCollection();
            var language = new SettingsPropertyValue(settings.Properties[nameof(SampleSettings.Language)]) { PropertyValue = "uk" };
            var size = new SettingsPropertyValue(settings.Properties[nameof(SampleSettings.Size)]) { PropertyValue = 123 };
            values.Add(language);
            values.Add(size);
            provider.SetPropertyValues(new SettingsContext(), values);
            var loaded = provider.GetPropertyValues(new SettingsContext(), settings.Properties);
            Assert.Equal("uk", loaded[nameof(SampleSettings.Language)].PropertyValue);
            Assert.Equal(123, loaded[nameof(SampleSettings.Size)].PropertyValue);
            Assert.Equal("kept", loaded[nameof(SampleSettings.Broken)].PropertyValue);
        }

        [Fact]
        public void InvalidValuesAreRejectedIndividually()
        {
            var settings = new SampleSettings();
            Assert.False(StableSettingsProvider.TryConvert(settings.Properties[nameof(SampleSettings.Size)], "bad", out _));
            Assert.True(StableSettingsProvider.TryConvert(settings.Properties[nameof(SampleSettings.Size)], "42", out object value));
            Assert.Equal(42, value);
        }

        [Fact]
        public void ImportKeepsBackupAndSkipsInvalidAndUnknownValues()
        {
            using var temp = new TemporaryDirectory();
            string source = temp.GetPath("source.config");
            string target = temp.GetPath("user.config");
            StableSettingsProvider.WriteEntries(source, new System.Collections.Generic.Dictionary<string, string> { ["Language"] = "uk", ["Size"] = "bad", ["Unknown"] = "x" });
            StableSettingsProvider.WriteEntries(target, new System.Collections.Generic.Dictionary<string, string> { ["Language"] = "en" });
            var result = SettingsStorage.ImportFile(source, target, new SampleSettings().Properties);
            Assert.Equal((1, 2), result);
            Assert.Equal("uk", StableSettingsProvider.ReadEntries(target)["Language"]);
            string backup = Assert.Single(System.IO.Directory.GetFiles(temp.Root, "user.config.backup-*"));
            Assert.Equal("en", StableSettingsProvider.ReadEntries(backup)["Language"]);
            Assert.Equal("bad", StableSettingsProvider.ReadEntries(source)["Size"]);
        }
    }
}
