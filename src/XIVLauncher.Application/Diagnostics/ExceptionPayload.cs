namespace XIVLauncher.Application.Diagnostics;

internal sealed class ExceptionPayload
{
    public required DateTime When { get; set; }

    public required string Info { get; set; }

    public required string Context { get; set; }
}
