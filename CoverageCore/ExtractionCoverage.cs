using System.Collections.Generic;
using System.Linq;

namespace SmartCad.Coverage
{
    public sealed class ExtractionCoverage
    {
        public int Total { get; set; }
        public int Units { get; set; }
        public List<ExtractionIssue> Issues { get; set; } = new List<ExtractionIssue>();

        internal string Describe(string drawing)
        {
            string counts = string.Join(", ", Issues.GroupBy(issue => issue.Status)
                .OrderBy(group => group.Key).Select(group => group.Key + " " + group.Count()));
            return $"{drawing}模型空间完整提取 {Total - Issues.Count}/{Total}"
                + (Issues.Count == 0 ? "。" : $"，校对范围不完整（{counts}）。");
        }

        internal Dictionary<string, int> UnsupportedCounts() =>
            Issues.Where(issue => issue.Status == "Unsupported")
                .GroupBy(issue => issue.Kind).ToDictionary(group => group.Key, group => group.Count());

        internal void Add(string status, string kind, string handle, string reason) =>
            Issues.Add(new ExtractionIssue { Status = status, Kind = kind, Handle = handle, Space = "Model", Reason = reason });
    }

    public sealed class ExtractionIssue
    {
        public string Status { get; set; }
        public string Kind { get; set; }
        public string Handle { get; set; }
        public string Space { get; set; }
        public string Reason { get; set; }
    }
}
