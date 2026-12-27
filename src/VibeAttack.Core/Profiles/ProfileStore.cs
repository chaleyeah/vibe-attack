using System.Text;
using VibeAttack.Core.Paths;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace VibeAttack.Core.Profiles;

public sealed class ProfileStore
{
    private readonly PortablePaths _paths;
    private readonly IDeserializer _deserializer;

    public ProfileStore(PortablePaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
        _deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
    }

    public IReadOnlyList<string> ListProfiles()
    {
        if (!Directory.Exists(_paths.ProfilesDirectory))
        {
            return [];
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.EnumerateFiles(_paths.ProfilesDirectory))
        {
            var ext = Path.GetExtension(file);
            if (ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".yml", StringComparison.OrdinalIgnoreCase))
            {
                names.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public MacroProfile Load(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName))
        {
            throw new ArgumentException("Profile name must not be empty.", nameof(profileName));
        }

        if (profileName.Contains('/') || profileName.Contains('\\') || profileName.Contains(".."))
        {
            throw new ArgumentException($"Invalid profile name: '{profileName}'.", nameof(profileName));
        }

        var trimmed = profileName.Trim();
        var candidates = trimmed.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
                         trimmed.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
            ? new[] { Path.Combine(_paths.ProfilesDirectory, trimmed) }
            : new[]
            {
                Path.Combine(_paths.ProfilesDirectory, trimmed + ".yaml"),
                Path.Combine(_paths.ProfilesDirectory, trimmed + ".yml")
            };

        var profilesRoot = Path.GetFullPath(_paths.ProfilesDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

        string? resolvedPath = null;
        foreach (var candidate in candidates)
        {
            var full = Path.GetFullPath(candidate);
            if (!full.StartsWith(profilesRoot, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"Profile path escapes profiles directory: '{profileName}'.", nameof(profileName));
            }

            if (File.Exists(full))
            {
                resolvedPath = full;
                break;
            }
        }

        if (resolvedPath is null)
        {
            throw new FileNotFoundException($"Profile '{profileName}' not found in '{_paths.ProfilesDirectory}'.");
        }

        var yaml = File.ReadAllText(resolvedPath, Encoding.UTF8);
        var profile = _deserializer.Deserialize<MacroProfile>(yaml)
            ?? throw new InvalidDataException($"Profile '{resolvedPath}' could not be deserialized.");

        profile.Categories ??= [];
        foreach (var category in profile.Categories)
        {
            category.Macros ??= [];
            foreach (var macro in category.Macros)
            {
                macro.Keys ??= [];
                macro.Category = category.Name;
            }
        }

        return profile;
    }
}
