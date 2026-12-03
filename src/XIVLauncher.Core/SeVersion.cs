using System.Globalization;

namespace XIVLauncher.Core;

public class SeVersion : IComparable, IComparable<SeVersion>, IEquatable<SeVersion>
{
    public uint Year     { get; init; }
    public uint Month    { get; init; }
    public uint Day      { get; init; }
    public uint Revision { get; init; }
    public uint Part     { get; init; }

    public static SeVersion Parse(string input)
    {
        var parts = input.Split('.');
        return new SeVersion
        {
            Year     = uint.Parse(parts[0], CultureInfo.InvariantCulture),
            Month    = uint.Parse(parts[1], CultureInfo.InvariantCulture),
            Day      = uint.Parse(parts[2], CultureInfo.InvariantCulture),
            Revision = uint.Parse(parts[3], CultureInfo.InvariantCulture),
            Part     = uint.Parse(parts[4], CultureInfo.InvariantCulture)
        };
    }

    public static bool operator ==(SeVersion x, SeVersion y)
    {
        if (ReferenceEquals(x, y)) return true;
        return !ReferenceEquals(x, null) && x.Equals(y);
    }

    public static bool operator !=(SeVersion x, SeVersion y) => !(x == y);

    public static bool operator <(SeVersion x, SeVersion y) => ReferenceEquals(x, null) ?
                                                                   !ReferenceEquals(y, null) :
                                                                   x.CompareTo(y) < 0;

    public static bool operator >(SeVersion x, SeVersion y) => !ReferenceEquals(x, null) && x.CompareTo(y) > 0;

    public static bool operator <=(SeVersion x, SeVersion y) => ReferenceEquals(x, null) || x.CompareTo(y) <= 0;

    public static bool operator >=(SeVersion x, SeVersion y) => ReferenceEquals(x, null) ?
                                                                    ReferenceEquals(y, null) :
                                                                    x.CompareTo(y) >= 0;

    public override bool Equals(object? obj) =>
        Equals(obj as SeVersion);

    public bool Equals(SeVersion? other)
    {
        if (ReferenceEquals(null, other)) return false;
        if (ReferenceEquals(this, other)) return true;
        return Year == other.Year && Month == other.Month && Day == other.Day && Revision == other.Revision && Part == other.Part;
    }

    public override int GetHashCode() =>
        HashCode.Combine(Year, Month, Day, Revision, Part);

    public int CompareTo(SeVersion? other)
    {
        if (ReferenceEquals(this, other)) return 0;
        if (ReferenceEquals(null, other)) return 1;

        var comparison = Year.CompareTo(other.Year);
        if (comparison != 0) return comparison;
        comparison = Month.CompareTo(other.Month);
        if (comparison != 0) return comparison;
        comparison = Day.CompareTo(other.Day);
        if (comparison != 0) return comparison;
        comparison = Revision.CompareTo(other.Revision);
        return comparison != 0 ?
                   comparison :
                   Part.CompareTo(other.Part);
    }

    public int CompareTo(object? obj) =>
        obj switch
        {
            null            => 1,
            SeVersion other => CompareTo(other),
            _               => throw new ArgumentException($"Object must be of type {nameof(SeVersion)}")
        };

    public override string ToString() =>
        string.Format(CultureInfo.InvariantCulture, "{0:0000}.{1:00}.{2:00}.{3:0000}.{4:0000}", Year, Month, Day, Revision, Part);
}
