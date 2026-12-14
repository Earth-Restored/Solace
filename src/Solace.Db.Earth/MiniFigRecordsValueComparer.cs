using Microsoft.EntityFrameworkCore.ChangeTracking;
using Solace.Db.Earth.Models.Player;

namespace Solace.Db.Earth;

internal sealed class MiniFigRecordsValueComparer : ValueComparer<Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>>
{
    public MiniFigRecordsValueComparer()
        : base(
            (d1, d2) => DictionariesEqual(d1, d2),
            d => ComputeHashCode(d),
            d => Clone(d))
    {
    }

    public static Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>> Clone(Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>> d)
    {
        var copy = new Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>(d.Count, StringComparer.Ordinal);
        foreach (var (productId, records) in d)
        {
            copy[productId] = new Dictionary<string, BoostsEF.MiniFigRecord>(records, StringComparer.Ordinal);
        }

        return copy;
    }

    public static bool DictionariesEqual(
        Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>? d1,
        Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>? d2)
    {
        if (ReferenceEquals(d1, d2))
        {
            return true;
        }

        if (d1 is null || d2 is null || d1.Count != d2.Count)
        {
            return false;
        }

        foreach (var (productId, records1) in d1)
        {
            if (!d2.TryGetValue(productId, out var records2) || records1.Count != records2.Count)
            {
                return false;
            }

            foreach (var (uniqueId, record1) in records1)
            {
                if (!records2.TryGetValue(uniqueId, out var record2) || record1 != record2)
                {
                    return false;
                }
            }
        }

        return true;
    }

    public static int ComputeHashCode(Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>? d)
    {
        if (d is null)
        {
            return 0;
        }

        var hash = new HashCode();
        foreach (var (productId, records) in d.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            hash.Add(productId, StringComparer.Ordinal);
            foreach (var (uniqueId, record) in records.OrderBy(x => x.Key, StringComparer.Ordinal))
            {
                hash.Add(uniqueId, StringComparer.Ordinal);
                hash.Add(record);
            }
        }

        return hash.ToHashCode();
    }
}
