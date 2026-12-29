using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace StoreWorkbench.Updates;

public sealed partial class SemanticVersion : IComparable<SemanticVersion>
{
    [GeneratedRegex(@"^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?(?:\+([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
    private readonly BigInteger[] numbers;
    private readonly string[] prerelease;
    public string Value { get; }
    public bool IsPrerelease => prerelease.Length != 0;

    private SemanticVersion(string value, Match match)
    {
        Value = value;
        numbers = [BigInteger.Parse(match.Groups[1].Value), BigInteger.Parse(match.Groups[2].Value), BigInteger.Parse(match.Groups[3].Value)];
        prerelease = match.Groups[4].Success ? match.Groups[4].Value.Split('.') : [];
    }

    public static SemanticVersion Parse(string value, bool allowTagPrefix = false)
    {
        if (value.Length > 200) throw new FormatException("版本号过长。");
        var raw = allowTagPrefix && value.StartsWith('v') ? value[1..] : value;
        var match = Pattern().Match(raw);
        if (!match.Success || match.Groups[4].Value.Split('.').Any(id => id.Length > 1 && id[0] == '0' && id.All(char.IsAsciiDigit)))
            throw new FormatException("版本号不符合语义化版本规则。");
        return new SemanticVersion(raw, match);
    }

    public int CompareTo(SemanticVersion? other)
    {
        if (other is null) return 1;
        for (var i = 0; i < 3; i++)
            if (numbers[i].CompareTo(other.numbers[i]) is var result && result != 0) return result;
        if (!IsPrerelease || !other.IsPrerelease)
            return IsPrerelease == other.IsPrerelease ? 0 : IsPrerelease ? -1 : 1;
        for (var i = 0; i < Math.Min(prerelease.Length, other.prerelease.Length); i++)
        {
            var a = prerelease[i]; var b = other.prerelease[i];
            var numericA = a.All(char.IsAsciiDigit); var numericB = b.All(char.IsAsciiDigit);
            var result = numericA && numericB ? BigInteger.Parse(a).CompareTo(BigInteger.Parse(b))
                : numericA != numericB ? numericA ? -1 : 1 : string.CompareOrdinal(a, b);
            if (result != 0) return result;
        }
        return prerelease.Length.CompareTo(other.prerelease.Length);
    }

    public override string ToString() => Value;
    public static SemanticVersion Current => Parse(typeof(SemanticVersion).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new FormatException("无法读取程序发行版本。"));
}
