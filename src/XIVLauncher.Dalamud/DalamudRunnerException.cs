namespace XIVLauncher.Dalamud;

public class DalamudRunnerException
(
    string     message,
    Exception? innerException = null
) : Exception(message, innerException);
