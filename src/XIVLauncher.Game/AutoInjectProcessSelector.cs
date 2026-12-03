namespace XIVLauncher.Game;

public static class AutoInjectProcessSelector
{
    public static void CleanupAttemptedProcessIDs(IEnumerable<FFXIVProcess> processes, HashSet<int> attemptedProcessIDs)
    {
        var activeProcessIDs = processes.Select(process => process.ProcessID).ToHashSet();
        attemptedProcessIDs.RemoveWhere(processID => !activeProcessIDs.Contains(processID));
    }

    public static FFXIVProcess? FindNextCandidate(IEnumerable<FFXIVProcess> processes, IReadOnlySet<int> attemptedProcessIDs) =>
        processes.FirstOrDefault(process => !process.HasInjected && !attemptedProcessIDs.Contains(process.ProcessID));
}
