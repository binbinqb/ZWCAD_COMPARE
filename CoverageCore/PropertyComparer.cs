using System;
using System.Collections.Generic;
using System.Linq;

namespace SmartCad.Coverage
{
    internal static class PropertyComparer
    {
        internal static IEnumerable<string> Describe(
            IDictionary<string, string> before, IDictionary<string, string> after)
        {
            if (before == null || after == null) yield break;
            foreach (var field in before.Keys.Union(after.Keys).OrderBy(key => key, StringComparer.Ordinal))
            {
                before.TryGetValue(field, out string oldValue);
                after.TryGetValue(field, out string newValue);
                if (oldValue != newValue)
                    yield return field + ": " + (oldValue ?? "未知") + " → " + (newValue ?? "未知");
            }
        }
    }
}
