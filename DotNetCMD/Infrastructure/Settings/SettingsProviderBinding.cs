using System.Configuration;

namespace DotNetCommander.Properties
{
    [SettingsProvider(typeof(StableSettingsProvider))]
    internal sealed partial class Settings { }
}
