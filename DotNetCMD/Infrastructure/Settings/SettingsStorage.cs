using System.Configuration;

namespace DotNetCommander
{
    internal static class SettingsStorage
    {
        internal static (int Imported, int Skipped) ImportFile(string source, string destination, SettingsPropertyCollection properties)
        {
            var entries = StableSettingsProvider.ReadEntries(source);
            var compatible = new Dictionary<string, string>(StringComparer.Ordinal);
            int skipped = 0;
            foreach (var entry in entries)
            {
                SettingsProperty property = properties[entry.Key];
                if (property != null && property.Attributes.ContainsKey(typeof(UserScopedSettingAttribute)) && StableSettingsProvider.TryConvert(property, entry.Value, out _))
                    compatible[entry.Key] = entry.Value;
                else skipped++;
            }
            if (compatible.Count == 0) throw new InvalidDataException(Language.getString("settingsImportNoValues"));
            if (File.Exists(destination))
                File.Copy(destination, destination + ".backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff"), false);
            StableSettingsProvider.WriteEntries(destination, compatible);
            return (compatible.Count, skipped);
        }

        internal static bool CopyCompatibleSettings(ApplicationSettingsBase settings, Func<string, object> getPreviousValue)
        {
            bool migrated = false;
            foreach (SettingsProperty property in settings.Properties)
            {
                if (property.IsReadOnly || !property.Attributes.ContainsKey(typeof(UserScopedSettingAttribute))) continue;
                try
                {
                    object value = getPreviousValue(property.Name);
                    if (value == null || !property.PropertyType.IsInstanceOfType(value)) continue;
                    settings[property.Name] = value;
                    migrated = true;
                }
                catch (Exception ex)
                {
                    LogService.LogException("SettingsStorage.Migrate." + property.Name, ex);
                }
            }
            return migrated;
        }

        public static string GetUserConfigPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DotNetCommander", "user.config");
        }

        public static string GetDefaultVectorStoreBasePath()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DotNetCommander",
                "VectorStores");
        }

        public static string GetVectorStoreBasePath()
        {
            string configuredPath = Properties.Settings.Default.VectorStoreBasePath;
            return string.IsNullOrWhiteSpace(configuredPath)
                ? GetDefaultVectorStoreBasePath()
                : Path.GetFullPath(Environment.ExpandEnvironmentVariables(configuredPath.Trim()));
        }
    }
}
