using RepoForge.Models;
using System.Configuration;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace RepoForge.Services
{
    public static class ConfigService
    {
        private static string configFile = "config.yaml";

        public static void SaveConfig(Config config)
        {
            var serializer = new SerializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .Build();
            File.WriteAllText(configFile, serializer.Serialize(config));
        }

        public static Config LoadConfig()
        {
            if (!File.Exists(configFile))
            {
                return new Config();
            }

            var deserializer = new DeserializerBuilder()
                .WithNamingConvention(CamelCaseNamingConvention.Instance)
                .Build();
            return deserializer.Deserialize<Config>(File.ReadAllText(configFile));
        }
    }
}