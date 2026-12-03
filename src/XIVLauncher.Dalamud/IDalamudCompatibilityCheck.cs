namespace XIVLauncher.Dalamud;

public interface IDalamudCompatibilityCheck
{
    void EnsureCompatibility();

    class ArchitectureNotSupportedException
    (
        string message
    ) : Exception(message);

    class NoRedistsException : Exception
    {
    }
}
