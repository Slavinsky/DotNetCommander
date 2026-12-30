using System.ComponentModel;
using System.Configuration;
using System.Xml;
using System.Xml.Linq;

namespace DotNetCommander
{
    /// <summary>Stores user-scoped settings at a path independent of assembly version and location.</summary>
    public sealed class StableSettingsProvider : SettingsProvider
    {
        private static readonly object Sync = new object();
        private readonly string pathOverride;
        public StableSettingsProvider() { }
        internal StableSettingsProvider(string path) { pathOverride = path; }
        private string SettingsPath => pathOverride ?? SettingsStorage.GetUserConfigPath();
        public override string ApplicationName { get; set; } = "DotNetCommander";

        public override void Initialize(string name, System.Collections.Specialized.NameValueCollection config)
            => base.Initialize(string.IsNullOrEmpty(name) ? nameof(StableSettingsProvider) : name, config);

        public override SettingsPropertyValueCollection GetPropertyValues(SettingsContext context, SettingsPropertyCollection properties)
        {
            lock (Sync)
            {
                var entries = ReadEntries(SettingsPath);
                var values = new SettingsPropertyValueCollection();
                foreach (SettingsProperty property in properties)
                {
                    var value = new SettingsPropertyValue(property);
                    if (entries.TryGetValue(property.Name, out string text) && TryConvert(property, text, out object parsed))
                        value.PropertyValue = parsed;
                    else
                        value.SerializedValue = property.DefaultValue;
                    value.IsDirty = false;
                    values.Add(value);
                }
                return values;
            }
        }

        public override void SetPropertyValues(SettingsContext context, SettingsPropertyValueCollection values)
        {
            lock (Sync)
            {
                string path = SettingsPath;
                var entries = ReadEntries(path);
                foreach (SettingsPropertyValue value in values)
                {
                    if (!value.Property.Attributes.ContainsKey(typeof(UserScopedSettingAttribute))) continue;
                    var converter = TypeDescriptor.GetConverter(value.Property.PropertyType);
                    entries[value.Name] = converter.ConvertToInvariantString(value.PropertyValue) ?? string.Empty;
                }
                WriteEntries(path, entries);
            }
        }

        internal static Dictionary<string, string> ReadEntries(string path)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!File.Exists(path)) return result;
            using var reader = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 16 * 1024 * 1024 });
            XDocument document = XDocument.Load(reader);
            var section = document.Root?.Element("userSettings")?.Element("DotNetCommander.Properties.Settings");
            if (section == null) throw new InvalidDataException("The settings section is missing.");
            foreach (var setting in section.Elements("setting"))
            {
                string name = (string)setting.Attribute("name");
                if (!string.IsNullOrEmpty(name) && setting.Element("value") is XElement element)
                    result[name] = element.Value;
            }
            return result;
        }

        internal static bool TryConvert(SettingsProperty property, string text, out object result)
        {
            result = null;
            try
            {
                if (property.SerializeAs != SettingsSerializeAs.String) return false;
                var converter = TypeDescriptor.GetConverter(property.PropertyType);
                result = converter.ConvertFromInvariantString(text);
                return result != null && property.PropertyType.IsInstanceOfType(result);
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException || ex is ArgumentException || ex is OverflowException || ex is InvalidOperationException)
            {
                return false;
            }
        }

        internal static void WriteEntries(string path, IDictionary<string, string> entries)
        {
            string directory = Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Settings path has no directory.");
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, ".user.config." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                var section = new XElement("DotNetCommander.Properties.Settings",
                    entries.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair =>
                        new XElement("setting", new XAttribute("name", pair.Key), new XAttribute("serializeAs", "String"), new XElement("value", pair.Value))));
                var document = new XDocument(new XElement("configuration", new XElement("userSettings", section)));
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    document.Save(stream);
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
