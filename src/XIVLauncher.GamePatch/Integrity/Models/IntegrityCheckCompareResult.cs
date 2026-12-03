namespace XIVLauncher.GamePatch.Integrity.Models;

public enum IntegrityCheckCompareResult
{
    Valid,
    Invalid,
    VersionUnsupported,
    ReferenceNotFound,
    ReferenceFetchFailure
}
