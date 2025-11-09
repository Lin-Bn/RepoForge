using RepoForge.Models;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace RepoForge.Services
{
    public static class ConfigService
    {
        private static string ConfigFile = "config.yaml";

        public static void SaveConfig(ConfigModel cfg)
        {
            var serializer = new SerializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .Build();
            File.WriteAllText(ConfigFile, serializer.Serialize(cfg));
        }

        public static ConfigModel LoadConfig()
        {
            if (!File.Exists(ConfigFile)) return new ConfigModel();
            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .IgnoreUnmatchedProperties()
                .Build();
            return deserializer.Deserialize<ConfigModel>(File.ReadAllText(ConfigFile)) ?? new ConfigModel();
        }
    }
}