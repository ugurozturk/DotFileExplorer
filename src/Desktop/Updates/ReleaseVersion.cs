using System.Text.RegularExpressions;

namespace DotFileExplorer.Updates;

internal sealed partial class ReleaseVersion(string[] numbers, string[] prerelease) : IComparable<ReleaseVersion>
{
    private readonly string[] numbers = numbers;
    private readonly string[] prerelease = prerelease;

    [GeneratedRegex(@"^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    public bool IsPrerelease => prerelease.Length != 0;

    public static ReleaseVersion? Parse(string? value)
    {
        var match = Pattern().Match(value ?? "");
        if (!match.Success)
        {
            return null;
        }
        var labels = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
        if (labels.Any(label => label.Length > 1 && label[0] == '0' && label.All(char.IsAsciiDigit)))
        {
            return null;
        }
        return new([match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value], labels);
    }

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
        {
            return 1;
        }
        for (var i = 0; i < numbers.Length; i++)
        {
            var comparison = CompareNumber(numbers[i], other.numbers[i]);
            if (comparison != 0)
            {
                return comparison;
            }
        }
        if (IsPrerelease != other.IsPrerelease)
        {
            return IsPrerelease ? -1 : 1;
        }
        for (var i = 0; i < Math.Min(prerelease.Length, other.prerelease.Length); i++)
        {
            var left = prerelease[i];
            var right = other.prerelease[i];
            var leftNumeric = left.All(char.IsAsciiDigit);
            var rightNumeric = right.All(char.IsAsciiDigit);
            var comparison = leftNumeric && rightNumeric ? CompareNumber(left, right)
                : leftNumeric != rightNumeric ? (leftNumeric ? -1 : 1)
                : string.CompareOrdinal(left, right);
            if (comparison != 0)
            {
                return comparison;
            }
        }
        return prerelease.Length.CompareTo(other.prerelease.Length);
    }

    private static int CompareNumber(string left, string right) =>
        left.Length == right.Length ? string.CompareOrdinal(left, right) : left.Length.CompareTo(right.Length);
}
