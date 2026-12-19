using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Models;
using SkyCD.SDK.Capabilities.FileFormats;

namespace SkyCD.Plugin.FileFormat.NativeSkyCD.Export;

internal sealed class OlderReaderPropertyNameAssessment
{
    private const int MaximumCachedPairs = 4096;

    // Older readers used the active culture's comparer. Include every available collation.
    private static readonly Lazy<StringComparer[]> OlderReaderComparers = new(() =>
        CultureInfo.GetCultures(CultureTypes.AllCultures)
            .GroupBy(culture => culture.CompareInfo.Name, StringComparer.Ordinal)
            .Select(group => StringComparer.Create(group.First(), ignoreCase: true))
            .ToArray());

    private readonly Dictionary<(string First, string Second), bool> comparedPairs = new();
    private readonly List<string> samples = new(3);
    private int comparisonsRemaining = 500_000;
    private int affected;
    private int uncheckedCount;

    internal void Add(CatalogItem record)
    {
        if (record.Properties.Count < 2)
        {
            return;
        }

        var keys = record.Properties.Keys;
        var collision = FindCollision(keys, StringComparer.OrdinalIgnoreCase) ??
            FindCollision(keys, StringComparer.CurrentCultureIgnoreCase);
        if (collision is null)
        {
            collision = FindOlderReaderCollision(keys.ToArray(), comparedPairs, ref comparisonsRemaining,
                out var fullyAssessed);
            if (!fullyAssessed)
            {
                uncheckedCount++;
            }
        }

        if (collision is null)
        {
            return;
        }

        affected++;
        if (samples.Count < 3)
        {
            samples.Add($"{record.Name} ({string.Join(" / ", collision)})");
        }
    }

    internal IEnumerable<FileFormatDataLossItem> GetLosses()
    {
        if (affected > 0)
        {
            yield return new FileFormatDataLossItem(FileFormatDataLossCategories.Entries,
                "propertyNameOlderReaderCompatibility", affected, string.Join(", ", samples));
        }

        if (uncheckedCount > 0)
        {
            yield return new FileFormatDataLossItem(FileFormatDataLossCategories.Entries,
                "propertyNameOlderReaderCompatibilityUnchecked", uncheckedCount);
        }
    }

    private static IEnumerable<string>? FindCollision(IEnumerable<string> keys, StringComparer comparer) =>
        keys.GroupBy(key => key, comparer).FirstOrDefault(group => group.Skip(1).Any());

    private static string[]? FindOlderReaderCollision(string[] keys,
        Dictionary<(string First, string Second), bool> comparedPairs, ref int comparisonsRemaining,
        out bool fullyAssessed)
    {
        fullyAssessed = true;
        for (var first = 0; first < keys.Length - 1; first++)
        {
            for (var second = first + 1; second < keys.Length; second++)
            {
                if (comparisonsRemaining <= 0)
                {
                    fullyAssessed = false;
                    return null;
                }

                comparisonsRemaining--;
                var pair = (First: keys[first], Second: keys[second]);
                if (!comparedPairs.TryGetValue(pair, out var matches))
                {
                    foreach (var comparer in OlderReaderComparers.Value)
                    {
                        if (comparisonsRemaining <= 0)
                        {
                            fullyAssessed = false;
                            return null;
                        }

                        comparisonsRemaining--;
                        if (comparer.Equals(pair.First, pair.Second))
                        {
                            matches = true;
                            break;
                        }
                    }

                    if (comparedPairs.Count < MaximumCachedPairs)
                    {
                        comparedPairs.Add(pair, matches);
                    }
                }

                if (matches)
                {
                    return [pair.First, pair.Second];
                }
            }
        }

        return null;
    }
}
