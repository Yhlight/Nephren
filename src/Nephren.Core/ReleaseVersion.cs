using System.Globalization;
using System.Text.RegularExpressions;

namespace Nephren.Core;

public sealed partial record ReleaseVersion(int Major, int Minor, int Patch, string Prerelease) : IComparable<ReleaseVersion>
{
    [GeneratedRegex(@"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
    public static ReleaseVersion Parse(string text)
    {
        var match = Pattern().Match(text);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int major) || !int.TryParse(match.Groups[2].Value, out int minor) || !int.TryParse(match.Groups[3].Value, out int patch))
            throw new InvalidDataException("版本号无效。");
        string pre = match.Groups[4].Value;
        if (pre.Split('.').Any(part => part.Length > 1 && part.All(char.IsAsciiDigit) && part[0] == '0')) throw new InvalidDataException("版本号无效。");
        return new(major, minor, patch, pre);
    }
    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null) return 1;
        foreach (int result in new[] { Major.CompareTo(other.Major), Minor.CompareTo(other.Minor), Patch.CompareTo(other.Patch) }) if (result != 0) return result;
        if (Prerelease.Length == 0 || other.Prerelease.Length == 0) return Prerelease.Length == other.Prerelease.Length ? 0 : Prerelease.Length == 0 ? 1 : -1;
        string[] left = Prerelease.Split('.'), right = other.Prerelease.Split('.');
        for (int index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            bool a = left[index].All(char.IsAsciiDigit), b = right[index].All(char.IsAsciiDigit);
            int result = a && b ? left[index].Length.CompareTo(right[index].Length) : a != b ? (a ? -1 : 1) : 0;
            if (result == 0) result = string.Compare(left[index], right[index], StringComparison.Ordinal);
            if (result != 0) return result;
        }
        return left.Length.CompareTo(right.Length);
    }
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}.{Patch}") + (Prerelease.Length == 0 ? "" : "-" + Prerelease);
}
