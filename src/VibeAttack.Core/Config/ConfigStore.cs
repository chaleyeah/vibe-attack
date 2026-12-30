using System.Text;
using VibeAttack.Core.Paths;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace VibeAttack.Core.Config;

public sealed class ConfigStore
{
    private readonly PortablePaths _paths;
    private readonly ISerializer _serializer;
    private readonly IDeserializer _deserializer;

    public ConfigStore(PortablePaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));

        _serializer = new SerializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .Build();

        _deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
    }

    public bool Exists() => File.Exists(_paths.ConfigFilePath);

    public AppConfig Load()
    {
        if (!File.Exists(_paths.ConfigFilePath))
        {
            return new AppConfig();
        }

        var yaml = File.ReadAllText(_paths.ConfigFilePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(yaml))
        {
            return new AppConfig();
        }

        var config = _deserializer.Deserialize<AppConfig>(yaml) ?? new AppConfig();

        // Re-apply clamps and guard against null collections from hand-edited YAML.
        config.MatchThreshold = config.MatchThreshold;
        config.OpenerDelayMs = config.OpenerDelayMs;
        config.KeyDwellMs = config.KeyDwellMs;
        config.KeyGapMs = config.KeyGapMs;

        if (config.WakePhrases is null)
        {
            config.WakePhrases = ["calling", "requesting"];
        }

        if (string.IsNullOrWhiteSpace(config.ModelDirectory))
        {
            config.ModelDirectory = new AppConfig().ModelDirectory;
        }
        else
        {
            var normalizedModelDir = config.ModelDirectory.Trim().Replace('\\', '/').TrimEnd('/');
            if (string.Equals(normalizedModelDir, $"models/{Speech.ModelManager.LegacySherpaModelName}", StringComparison.OrdinalIgnoreCase))
            {
                config.ModelDirectory = new AppConfig().ModelDirectory;
            }
        }

        if (string.IsNullOrWhiteSpace(config.ActiveProfile))
        {
            config.ActiveProfile = "hd2";
        }

        if (string.IsNullOrWhiteSpace(config.StratagemOpenerKey))
        {
            config.StratagemOpenerKey = "LeftCtrl";
        }

        return config;
    }

    public void Save(AppConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        _paths.EnsureDirectories();

        var sanitized = config.Clone();
        var yaml = _serializer.Serialize(sanitized);

        var targetPath = _paths.ConfigFilePath;
        var tempPath = Path.Combine(
            Path.GetDirectoryName(targetPath) ?? _paths.BaseDirectory,
            $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, yaml, new UTF8Encoding(false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of temp file.
                }
            }
        }
    }
}
