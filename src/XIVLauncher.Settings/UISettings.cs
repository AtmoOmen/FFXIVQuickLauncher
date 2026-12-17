namespace XIVLauncher.Settings;

public sealed class UISettings
{
    /// <summary>主窗口位置和状态</summary>
    public WindowPlacement? MainWindowPlacement { get; set; }

    /// <summary>界面外观模式（旧用户默认深色）</summary>
    public AppearanceMode AppearanceMode { get; set; } = AppearanceMode.Dark;

    /// <summary>界面主题色（旧用户默认原版橙）</summary>
    public ThemeAccent Accent { get; set; } = ThemeAccent.Orange;

    /// <summary>自定义主题色（#RRGGBB）</summary>
    public string? CustomAccentColor { get; set; }

    public static bool TryNormalizeColorCode
    (
        string?    raw,
        out string normalized,
        bool       allowShort = true
    )
    {
        normalized = string.Empty;

        if (string.IsNullOrWhiteSpace(raw))
            return false;

        var span = raw.AsSpan().Trim();
        if (span.StartsWith("#"))
            span = span[1..];

        if (span.Length != 6 && !(allowShort && span.Length == 3))
            return false;

        foreach (var ch in span)
        {
            if (!char.IsAsciiHexDigit(ch))
                return false;
        }

        if (span.Length == 3)
        {
            Span<char> expanded = stackalloc char[7];
            expanded[0] = '#';
            expanded[1] = char.ToUpperInvariant(span[0]);
            expanded[2] = expanded[1];
            expanded[3] = char.ToUpperInvariant(span[1]);
            expanded[4] = expanded[3];
            expanded[5] = char.ToUpperInvariant(span[2]);
            expanded[6] = expanded[5];
            normalized  = new string(expanded);
            return true;
        }

        normalized = $"#{span.ToString().ToUpperInvariant()}";
        return true;
    }
}
