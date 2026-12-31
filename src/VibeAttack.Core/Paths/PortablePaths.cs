using VibeAttack.Core.Speech;

namespace VibeAttack.Core.Paths;

public sealed class PortablePaths
{
    public PortablePaths(string? baseDir = null)
    {
        var raw = string.IsNullOrWhiteSpace(baseDir)
            ? AppContext.BaseDirectory
            : baseDir;

        BaseDirectory = Path.GetFullPath(raw).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        ConfigFilePath = Path.Combine(BaseDirectory, "config.yaml");
        ProfilesDirectory = Path.Combine(BaseDirectory, "profiles");
        ModelsDirectory = Path.Combine(BaseDirectory, "models");
        LogsDirectory = Path.Combine(BaseDirectory, "logs");
        DefaultModelDirectory = Path.Combine(ModelsDirectory, ModelManager.DefaultModelName);
    }

    public string BaseDirectory { get; }

    public string ConfigFilePath { get; }

    public string ProfilesDirectory { get; }

    public string ModelsDirectory { get; }

    public string LogsDirectory { get; }

    public string DefaultModelDirectory { get; }

    public string ResolvePath(string relativeOrAbsolute)
    {
        if (string.IsNullOrWhiteSpace(relativeOrAbsolute))
        {
            return BaseDirectory;
        }

        if (Path.IsPathRooted(relativeOrAbsolute))
        {
            return Path.GetFullPath(relativeOrAbsolute);
        }

        return Path.GetFullPath(Path.Combine(BaseDirectory, relativeOrAbsolute));
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(ProfilesDirectory);
        Directory.CreateDirectory(ModelsDirectory);
        Directory.CreateDirectory(LogsDirectory);
    }
}
