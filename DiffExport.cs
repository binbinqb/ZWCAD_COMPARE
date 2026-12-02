using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SmartCad.Coverage;

namespace DxfDiffPlugin
{
    internal static class DiffExport
    {
        public static void WriteCsv(string path, IEnumerable<DiffItem> items, string oldDrawing, string newDrawing,
            string registration = null, ExtractionCoverage oldExtraction = null, ExtractionCoverage newExtraction = null)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                throw new ArgumentException("Export path is empty.", nameof(path));
            }

            using (StreamWriter writer = new StreamWriter(path, false, new UTF8Encoding(true)))
            {
                writer.WriteLine("DXFDIFF Change Record");
                writer.WriteLine("Export Time," + Escape(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)));
                writer.WriteLine("Old Drawing," + Escape(oldDrawing));
                writer.WriteLine("New Drawing," + Escape(newDrawing));
                if (!string.IsNullOrWhiteSpace(registration))
                    writer.WriteLine("Registration," + Escape(registration));
                WriteExtraction(writer, "OLD", oldExtraction);
                WriteExtraction(writer, "NEW", newExtraction);
                writer.WriteLine();
                writer.WriteLine(
                    string.Join(
                        ",",
                        new[]
                        {
                            "Index",
                            "Change",
                            "Exists In New",
                            "Type",
                            "Layer",
                            "Handle",
                            "Center X",
                            "Center Y",
                            "Min X",
                            "Min Y",
                            "Max X",
                            "Max Y",
                            "Old Value",
                            "New Value",
                            "Summary",
                            "Remark",
                            "Signature",
                            "Changed Fields",
                            "Old Source Handles",
                            "New Source Handles",
                            "Drawing Scope"
                        }
                    )
                );

                int index = 1;
                foreach (DiffItem item in items ?? new DiffItem[0])
                {
                    if (item == null)
                    {
                        continue;
                    }

                    writer.WriteLine(
                        string.Join(
                            ",",
                            new[]
                            {
                                Escape(index.ToString(CultureInfo.InvariantCulture)),
                                Escape(item.ChangeType),
                                Escape(item.ExistsInNew ? "Yes" : "No"),
                                Escape(item.Kind),
                                Escape(item.Layer),
                                Escape(item.Handle),
                                Escape(FormatDouble(item.CenterX)),
                                Escape(FormatDouble(item.CenterY)),
                                Escape(FormatDouble(item.MinX)),
                                Escape(FormatDouble(item.MinY)),
                                Escape(FormatDouble(item.MaxX)),
                                Escape(FormatDouble(item.MaxY)),
                                Escape(item.OldValue),
                                Escape(item.NewValue),
                                Escape(item.Summary),
                                Escape(item.Remark),
                                Escape(item.Signature),
                                Escape(item.AspectLabel),
                                Escape(item.OldSources),
                                Escape(item.NewSources),
                                Escape(item.ScopeName)
                            }
                        )
                    );
                    index++;
                }
            }
        }

        private static void WriteExtraction(StreamWriter writer, string side, ExtractionCoverage extraction)
        {
            if (extraction == null) return;
            writer.WriteLine("Extraction," + side + "," + Escape(extraction.Describe(side)));
            foreach (var issue in extraction.Issues)
                writer.WriteLine(string.Join(",", "Extraction Issue", side, Escape(issue.Status),
                    Escape(issue.Kind), Escape(issue.Handle), Escape(issue.Space), Escape(issue.Reason)));
        }

        public static string BuildDefaultFileName(string oldDrawing, string newDrawing)
        {
            string oldName = Path.GetFileNameWithoutExtension(oldDrawing);
            string newName = Path.GetFileNameWithoutExtension(newDrawing);
            if (string.IsNullOrWhiteSpace(oldName))
            {
                oldName = "old";
            }

            if (string.IsNullOrWhiteSpace(newName))
            {
                newName = "new";
            }

            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            return SanitizeFileName(oldName) + "_to_" + SanitizeFileName(newName) + "_diff_" + stamp + ".csv";
        }

        private static string Escape(string value)
        {
            value = value ?? string.Empty;
            bool needsQuote = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
            value = value.Replace("\"", "\"\"");
            return needsQuote ? "\"" + value + "\"" : value;
        }

        private static string FormatDouble(double value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string SanitizeFileName(string value)
        {
            StringBuilder builder = new StringBuilder();
            char[] invalid = Path.GetInvalidFileNameChars();
            foreach (char ch in value ?? string.Empty)
            {
                bool isInvalid = false;
                for (int i = 0; i < invalid.Length; i++)
                {
                    if (ch == invalid[i])
                    {
                        isInvalid = true;
                        break;
                    }
                }

                builder.Append(isInvalid ? '_' : ch);
            }

            return builder.Length == 0 ? "drawing" : builder.ToString();
        }
    }
}
