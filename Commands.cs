using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;
using ZwSoft.ZwCAD.ApplicationServices;
using ZwSoft.ZwCAD.EditorInput;
using ZwSoft.ZwCAD.Runtime;
using Application = ZwSoft.ZwCAD.ApplicationServices.Application;

[assembly: CommandClass(typeof(DxfDiffPlugin.Commands))]

namespace DxfDiffPlugin
{
    internal class Commands
    {
        private sealed class OldDocumentChoice
        {
            public Document Document { get; set; }
            public string Keyword { get; set; }
        }

        internal const string PluginVersion = "2026.11.27-frame-align";
        private static DiffBrowserForm _browserForm;

        [CommandMethod("DXFDIFF")]
        public static void DxfDiff()
        {
            Document newDoc = Application.DocumentManager.MdiActiveDocument;
            if (newDoc == null)
            {
                return;
            }

            Editor ed = newDoc.Editor;
            if (Application.DocumentManager.Count < 2)
            {
                ed.WriteMessage("\nPlease open at least two drawings. The active drawing is treated as NEW.");
                return;
            }

            Document oldDoc = PickOpenOldDocument(newDoc);
            if (oldDoc == null)
            {
                ed.WriteMessage("\nDXFDIFF cancelled.");
                return;
            }

            try
            {
                DiffResult result = DiffSession.Compare(oldDoc, newDoc);
                int highlighted = DiffSession.ApplyHighlight(newDoc, result);
                ed.WriteMessage("\n" + result.Registration);
                ed.WriteMessage("\n" + result.ExtractionSummary);
                ed.WriteMessage(
                    "\nDXFDIFF finished. Total diffs={0}, highlighted in NEW={1}, removed(OLD-only)={2}. OLD={3} NEW={4}",
                    result.TotalDiffCount,
                    highlighted,
                    result.RemovedCount,
                    oldDoc.Name,
                    newDoc.Name
                );
                ed.WriteMessage(
                    "\nSupported entities include LINE, ARC, TEXT, INSERT and linear dimensions. OLD count: {0}, NEW count: {1}",
                    result.OldSignatureCount,
                    result.NewSignatureCount
                );
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nDXFDIFF failed: {0}", ex.Message);
            }
        }

        [CommandMethod("DXFDIFFUI", CommandFlags.Session)]
        public static void DxfDiffUi()
        {
            if (_browserForm == null || _browserForm.IsDisposed)
            {
                _browserForm = new DiffBrowserForm();
                Application.ShowModelessDialog(_browserForm);
                return;
            }

            if (!_browserForm.Visible)
            {
                _browserForm.Show();
            }

            _browserForm.BringToFront();
            _browserForm.Focus();
        }

        [CommandMethod("DXFDIFFCLEAR")]
        public static void DxfDiffClear()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return;
            }

            try
            {
                DiffSession.Clear(doc);
                doc.Editor.WriteMessage("\nDXFDIFFCLEAR cleared temporary highlights in the active drawing.");
            }
            catch (System.Exception ex)
            {
                doc.Editor.WriteMessage("\nDXFDIFFCLEAR failed: {0}", ex.Message);
            }
        }

        [CommandMethod("DXFDIFFEXPORT", CommandFlags.Session)]
        public static void DxfDiffExport()
        {
            Document newDoc = Application.DocumentManager.MdiActiveDocument;
            if (newDoc == null)
            {
                return;
            }

            Editor ed = newDoc.Editor;
            if (Application.DocumentManager.Count < 2)
            {
                ed.WriteMessage("\nPlease open at least two drawings. The active drawing is treated as NEW.");
                return;
            }

            Document oldDoc = PickOpenOldDocument(newDoc);
            if (oldDoc == null)
            {
                ed.WriteMessage("\nDXFDIFFEXPORT cancelled.");
                return;
            }

            try
            {
                DiffResult result = DiffSession.Compare(oldDoc, newDoc);
                using (SaveFileDialog dialog = new SaveFileDialog())
                {
                    dialog.Title = "导出图纸差异报告";
                    dialog.Filter = "CSV 文件 (*.csv)|*.csv|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                    dialog.FileName = DiffExport.BuildDefaultFileName(oldDoc.Name, newDoc.Name);
                    dialog.DefaultExt = "csv";
                    dialog.AddExtension = true;
                    dialog.OverwritePrompt = true;

                    if (dialog.ShowDialog() != DialogResult.OK)
                    {
                        ed.WriteMessage("\nDXFDIFFEXPORT export cancelled.");
                        return;
                    }

                    DiffExport.WriteCsv(dialog.FileName, result.Items, oldDoc.Name, newDoc.Name, result.Registration,
                        result.OldExtraction, result.NewExtraction);
                    ed.WriteMessage(
                        "\nDXFDIFFEXPORT finished. Exported {0} diff items to {1}",
                        result.TotalDiffCount,
                        dialog.FileName
                    );
                }
            }
            catch (System.Exception ex)
            {
                ed.WriteMessage("\nDXFDIFFEXPORT failed: {0}", ex.Message);
            }
        }

        [CommandMethod("DXFSNAPSHOT", CommandFlags.Session)]
        public static void DxfSnapshot() => SaveSnapshot(false);

        [CommandMethod("DXFCOMPARESNAPSHOT", CommandFlags.Session)]
        public static void DxfCompareSnapshot() => SaveSnapshot(true);

        private static void SaveSnapshot(bool raw)
        {
            string command = raw ? "DXFCOMPARESNAPSHOT" : "DXFSNAPSHOT";
            Document newDoc = Application.DocumentManager.MdiActiveDocument;
            if (newDoc == null) return;
            if (Application.DocumentManager.Count < 2)
            {
                newDoc.Editor.WriteMessage("\nOpen two drawings. The active drawing is NEW.");
                return;
            }
            Document oldDoc = PickOpenOldDocument(newDoc);
            if (oldDoc == null) return;
            try
            {
                using (var dialog = new SaveFileDialog
                {
                    Title = raw ? "导出未配准对比快照" : "导出几何对比回放快照",
                    Filter = "回放快照 (*.json)|*.json",
                    FileName = Path.ChangeExtension(DiffExport.BuildDefaultFileName(oldDoc.Name, newDoc.Name), "json"),
                    DefaultExt = "json",
                    AddExtension = true,
                    OverwritePrompt = true
                })
                {
                    if (dialog.ShowDialog() != DialogResult.OK) return;
                    if (raw)
                        DiffSession.ExportRawComparisonSnapshot(dialog.FileName, oldDoc, newDoc);
                    else
                        DiffSession.ExportCoverageSnapshot(dialog.FileName, oldDoc, newDoc);
                    newDoc.Editor.WriteMessage("\n" + command + " saved: " + dialog.FileName);
                }
            }
            catch (System.Exception ex)
            {
                newDoc.Editor.WriteMessage("\n" + command + " failed: " + ex.Message);
            }
        }

        [CommandMethod("DXFDIFFVER")]
        public static void DxfDiffVer()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return;
            }

            string loadedPath = typeof(Commands).Assembly.Location;
            doc.Editor.WriteMessage(
                "\nDXFDIFF plugin version={0} path={1}",
                PluginVersion,
                loadedPath
            );
        }

        [CommandMethod("CHECK")]
        public static void Check()
        {
            RunUserLayerCheck();
        }

        [CommandMethod("DXFCHECK")]
        public static void DxfCheck()
        {
            RunUserLayerCheck();
        }

        private static void RunUserLayerCheck()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
            {
                return;
            }

            try
            {
                UserLayerTextCheckResult result = DiffEngine.CheckUserLayerTwinText(doc.Database);
                if (result.IsOk)
                {
                    doc.Editor.WriteMessage("\nOK");
                    return;
                }

                MessageBox.Show(
                    result.Message,
                    "图纸检查未通过",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );
            }
            catch (System.Exception ex)
            {
                MessageBox.Show(
                    "检查失败：" + ex.Message,
                    "图纸检查失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error
                );
            }
        }

        private static Document PickOpenOldDocument(Document newDoc)
        {
            DocumentCollection docs = Application.DocumentManager;
            PromptKeywordOptions options = new PromptKeywordOptions("\n请选择旧图");
            List<OldDocumentChoice> choices = BuildOldDocumentChoices(docs, newDoc);
            if (choices.Count == 0)
            {
                return null;
            }

            foreach (OldDocumentChoice choice in choices)
            {
                options.Keywords.Add(choice.Keyword);
            }

            options.AllowNone = false;
            options.Keywords.Default = choices[0].Keyword;
            options.AppendKeywordsToMessage = true;

            PromptResult result = newDoc.Editor.GetKeywords(options);
            if (result.Status != PromptStatus.OK)
            {
                return null;
            }

            foreach (OldDocumentChoice choice in choices)
            {
                if (string.Equals(choice.Keyword, result.StringResult, StringComparison.OrdinalIgnoreCase))
                {
                    return choice.Document;
                }
            }

            return null;
        }

        private static List<OldDocumentChoice> BuildOldDocumentChoices(DocumentCollection docs, Document newDoc)
        {
            List<OldDocumentChoice> choices = new List<OldDocumentChoice>();
            HashSet<string> usedKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Document candidate in docs)
            {
                if (candidate == null || candidate == newDoc)
                {
                    continue;
                }

                string baseKeyword = BuildKeyword(candidate);
                string keyword = BuildUniqueKeyword(baseKeyword, usedKeywords);
                choices.Add(new OldDocumentChoice
                {
                    Document = candidate,
                    Keyword = keyword
                });
                usedKeywords.Add(keyword);
            }

            return choices;
        }

        private static string BuildUniqueKeyword(string baseKeyword, HashSet<string> usedKeywords)
        {
            if (usedKeywords == null)
            {
                return baseKeyword;
            }

            if (!usedKeywords.Contains(baseKeyword))
            {
                return baseKeyword;
            }

            int suffix = 2;
            while (true)
            {
                string candidate = baseKeyword + suffix.ToString();
                if (!usedKeywords.Contains(candidate))
                {
                    return candidate;
                }

                suffix++;
            }
        }

        private static string BuildKeyword(Document doc)
        {
            string name = doc.Name ?? "Drawing";
            string shortName = System.IO.Path.GetFileNameWithoutExtension(name);
            if (string.IsNullOrWhiteSpace(shortName))
            {
                shortName = "Drawing";
            }

            System.Text.StringBuilder sb = new System.Text.StringBuilder(shortName.Length);
            foreach (char ch in shortName)
            {
                if (char.IsLetterOrDigit(ch))
                {
                    sb.Append(ch);
                }
            }

            string keyword = sb.Length == 0 ? "Drawing" : sb.ToString();
            if (!char.IsLetter(keyword[0]))
            {
                keyword = "D" + keyword;
            }

            return keyword;
        }
    }
}
