using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ZwSoft.ZwCAD.ApplicationServices;

namespace DxfDiffPlugin
{
    internal sealed class DiffBrowserForm : Form
    {
        private readonly ComboBox _oldCombo;
        private readonly ComboBox _newCombo;
        private readonly ComboBox _filterCombo;
        private readonly ComboBox _registrationMode;
        private readonly TextBox _scaleInput;
        private readonly Label _registrationLabel;
        private readonly ToolTip _registrationToolTip;
        private readonly Button _refreshButton;
        private readonly Button _compareButton;
        private readonly Button _aiCompareButton;
        private readonly Button _cancelCompareButton;
        private readonly Button _locateButton;
        private readonly Button _clearButton;
        private readonly Button _exportButton;
        private readonly Label _statusLabel;
        private readonly ProgressBar _progressBar;
        private readonly DataGridView _grid;
        private readonly TextBox _details;

        private IList<OpenDocumentItem> _documents;
        private Document _currentOldDocument;
        private Document _currentNewDocument;
        private readonly List<DiffItem> _allDiffItems = new List<DiffItem>();
        private CancellationTokenSource _compareCts;
        private bool _isComparing;
        private string _currentRegistration;

        public DiffBrowserForm()
        {
            Text = "图纸差异对比 " + Commands.PluginVersion;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(900, 560);
            Size = new Size(1100, 680);

            Panel topPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 174,
                Padding = new Padding(12, 12, 12, 8)
            };

            Label oldLabel = new Label
            {
                AutoSize = true,
                Location = new Point(8, 14),
                Text = "旧图"
            };

            _oldCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(100, 10),
                Width = 360
            };

            Label newLabel = new Label
            {
                AutoSize = true,
                Location = new Point(8, 50),
                Text = "新图"
            };

            _newCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(100, 46),
                Width = 360
            };

            _refreshButton = new Button
            {
                Location = new Point(490, 10),
                Size = new Size(95, 27),
                Text = "刷新图纸"
            };
            _refreshButton.Click += OnRefreshClicked;

            _compareButton = new Button
            {
                Location = new Point(490, 45),
                Size = new Size(95, 27),
                Text = "开始对比"
            };
            _compareButton.Click += OnCompareClicked;

            _aiCompareButton = new Button
            {
                Location = new Point(365, 78),
                Size = new Size(95, 27),
                Text = "智能对比"
            };
            _aiCompareButton.Click += OnCompareClicked;

            _cancelCompareButton = new Button
            {
                Location = new Point(600, 45),
                Size = new Size(95, 27),
                Text = "取消",
                Enabled = false
            };
            _cancelCompareButton.Click += OnCancelCompareClicked;

            _locateButton = new Button
            {
                Location = new Point(600, 10),
                Size = new Size(95, 27),
                Text = "定位"
            };
            _locateButton.Click += OnLocateClicked;

            _clearButton = new Button
            {
                Location = new Point(600, 78),
                Size = new Size(95, 27),
                Text = "清除结果"
            };
            _clearButton.Click += OnClearClicked;

            _exportButton = new Button
            {
                Location = new Point(490, 78),
                Size = new Size(95, 27),
                Text = "导出报告"
            };
            _exportButton.Click += OnExportClicked;

            var registrationLabel = new Label { AutoSize = true, Location = new Point(8, 83), Text = "坐标基准" };
            _registrationMode = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(100, 78), Width = 154
            };
            _registrationMode.Items.AddRange(new object[] { "自动对齐", "原坐标", "确认视图比例" });
            _scaleInput = new TextBox { Location = new Point(260, 78), Width = 89, Visible = false };
            _registrationMode.SelectedIndexChanged += (sender, args) => _scaleInput.Visible = _registrationMode.SelectedIndex == 2;
            _registrationMode.SelectedIndex = 0;
            _registrationToolTip = new ToolTip();
            _registrationToolTip.SetToolTip(_scaleInput, "输入新版相对旧版的比例，例如 2 或 0.5。");
            _registrationLabel = new Label
            {
                AutoEllipsis = true, Location = new Point(8, 109), Size = new Size(1060, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };

            Label filterLabel = new Label
            {
                AutoSize = true,
                Location = new Point(720, 14),
                Text = "筛选"
            };

            _filterCombo = new ComboBox
            {
                DropDownStyle = ComboBoxStyle.DropDownList,
                Location = new Point(770, 10),
                Width = 130
            };
            _filterCombo.Items.Add("全部");
            _filterCombo.Items.Add("新增");
            _filterCombo.Items.Add("修改");
            _filterCombo.Items.Add("删除");
            _filterCombo.Items.Add("移动");
            _filterCombo.Items.Add("智能建议");
            _filterCombo.Items.Add("待复核");
            _filterCombo.Items.Add("几何覆盖与结构");
            _filterCombo.Items.Add("图块");
            _filterCombo.Items.Add("尺寸标注");
            _filterCombo.Items.Add("表格 / BOM");
            _filterCombo.Items.Add("图框");
            _filterCombo.Items.Add("文字内容");
            _filterCombo.Items.Add("仅位置");
            _filterCombo.SelectedIndex = 0;
            _filterCombo.SelectedIndexChanged += OnFilterChanged;

            _statusLabel = new Label
            {
                AutoEllipsis = true,
                Location = new Point(8, 137),
                Size = new Size(1060, 26),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Text = "请打开两张图纸，选择旧图和新图后开始对比。"
            };

            _progressBar = new ProgressBar
            {
                Location = new Point(720, 80),
                Size = new Size(350, 18),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Visible = false
            };

            topPanel.Controls.Add(oldLabel);
            topPanel.Controls.Add(_oldCombo);
            topPanel.Controls.Add(newLabel);
            topPanel.Controls.Add(_newCombo);
            topPanel.Controls.Add(_refreshButton);
            topPanel.Controls.Add(_compareButton);
            topPanel.Controls.Add(_aiCompareButton);
            topPanel.Controls.Add(_cancelCompareButton);
            topPanel.Controls.Add(_locateButton);
            topPanel.Controls.Add(_clearButton);
            topPanel.Controls.Add(_exportButton);
            topPanel.Controls.Add(filterLabel);
            topPanel.Controls.Add(_filterCombo);
            topPanel.Controls.Add(registrationLabel);
            topPanel.Controls.Add(_registrationMode);
            topPanel.Controls.Add(_scaleInput);
            topPanel.Controls.Add(_registrationLabel);
            topPanel.Controls.Add(_statusLabel);
            topPanel.Controls.Add(_progressBar);

            _grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                MultiSelect = false,
                ReadOnly = true,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            _grid.Columns.Add("index", "序号");
            _grid.Columns.Add("changeType", "变化类型");
            _grid.Columns.Add("kind", "图元类型");
            _grid.Columns.Add("layer", "图层");
            _grid.Columns.Add("handle", "句柄");
            _grid.Columns.Add("summary", "摘要");
            _grid.Columns.Add("oldValue", "旧值");
            _grid.Columns.Add("newValue", "新值");
            _grid.Columns.Add("aspects", "变化项");
            _grid.Columns.Add("drawingScope", "图框");
            _grid.Columns[0].FillWeight = 6;
            _grid.Columns[1].FillWeight = 10;
            _grid.Columns[2].FillWeight = 10;
            _grid.Columns[3].FillWeight = 10;
            _grid.Columns[4].FillWeight = 10;
            _grid.Columns[5].FillWeight = 19;
            _grid.Columns[6].FillWeight = 16;
            _grid.Columns[7].FillWeight = 16;
            _grid.Columns[8].FillWeight = 22;
            _grid.Columns[8].MinimumWidth = 130;
            _grid.Columns["drawingScope"].FillWeight = 21;
            _grid.Columns["drawingScope"].Visible = false;
            _details = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 105,
                ReadOnly = true,
                Multiline = true,
                ScrollBars = ScrollBars.Vertical,
                Text = "选择一行查看完整变化、位移和新旧值。"
            };
            _grid.CellDoubleClick += OnGridCellDoubleClick;
            _grid.SelectionChanged += OnGridSelectionChanged;

            Controls.Add(_grid);
            Controls.Add(_details);
            Controls.Add(topPanel);

            Load += OnFormLoad;
            FormClosed += OnFormClosed;
        }

        private void OnFormLoad(object sender, EventArgs e)
        {
            RefreshDocuments();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _registrationToolTip?.Dispose();
            base.Dispose(disposing);
        }

        private void OnFormClosed(object sender, FormClosedEventArgs e)
        {
            try
            {
                if (_compareCts != null && !_compareCts.IsCancellationRequested)
                {
                    _compareCts.Cancel();
                }
            }
            catch
            {
            }

            try
            {
                DiffSession.ClearAll();
            }
            catch
            {
            }
        }

        private void OnRefreshClicked(object sender, EventArgs e)
        {
            RefreshDocuments();
        }

        private async void OnCompareClicked(object sender, EventArgs e)
        {
            if (_isComparing)
            {
                return;
            }

            OpenDocumentItem oldItem = _oldCombo.SelectedItem as OpenDocumentItem;
            OpenDocumentItem newItem = _newCombo.SelectedItem as OpenDocumentItem;
            if (oldItem == null || newItem == null || oldItem.Document == null || newItem.Document == null)
            {
                SetStatus("请选择旧图和新图。");
                return;
            }

            if (ReferenceEquals(oldItem.Document, newItem.Document))
            {
                SetStatus("请选择两张不同的图纸。");
                return;
            }

            Document oldDoc = oldItem.Document;
            Document newDoc = newItem.Document;
            double? scale = null;
            if (_registrationMode.SelectedIndex == 2)
            {
                if (!double.TryParse(_scaleInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value)
                    && !double.TryParse(_scaleInput.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
                    value = 0;
                if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value))
                {
                    SetStatus("请输入有效的正比例，例如 2 或 0.5。");
                    return;
                }
                scale = value;
            }
            var registrationOptions = new RegistrationOptions(_registrationMode.SelectedIndex == 1, scale);
            _compareCts = new CancellationTokenSource();
            CancellationToken token = _compareCts.Token;
            SetCompareUiState(true);
            OnCompareProgress(new DiffProgressInfo("正在准备对比…", 0));

            try
            {
                Progress<DiffProgressInfo> progress = new Progress<DiffProgressInfo>(OnCompareProgress);
                bool useAi = ReferenceEquals(sender, _aiCompareButton);
                string reviewStatus = string.Empty;
                List<EntitySnapshot> oldItems = DiffSession.ReadDrawing(oldDoc, token, progress, "正在读取旧图…", 0, 25, out var oldExtraction);
                List<EntitySnapshot> newItems = DiffSession.ReadDrawing(newDoc, token, progress, "正在读取新图…", 25, 50, out var newExtraction);
                SetStatus("正在对齐图纸…");
                var analysis = await Task.Run(() => DrawingComparison.Analyze(oldItems, newItems, token, registrationOptions), token);
                DiffResult result = (await Task.Run(() => analysis.Result(token), token))
                    .WithExtraction(oldExtraction, newExtraction);
                token.ThrowIfCancellationRequested();
                if (!CanDisplayResult(oldDoc, newDoc))
                {
                    return;
                }
                ShowResult(oldDoc, newDoc, result);
                if (useAi)
                {
                    _locateButton.Enabled = true;
                    _filterCombo.Enabled = true;
                    reviewStatus = await Task.Run(() => analysis.ReviewAsync(progress, token), token);
                    result = (await Task.Run(() => analysis.Result(token), token))
                        .WithExtraction(oldExtraction, newExtraction);
                    token.ThrowIfCancellationRequested();
                    if (!CanDisplayResult(oldDoc, newDoc))
                    {
                        return;
                    }
                    ShowResult(oldDoc, newDoc, result);
                }
                int highlighted = DiffSession.ApplyHighlight(newDoc, result);

                SetStatus(
                    (reviewStatus.Length > 0 ? reviewStatus + " " : string.Empty) + string.Format(
                        "共 {0} 条差异，新图高亮 {1} 项，删除 {2} 项。已读取图元：旧图 {3}，新图 {4}。",
                        result.TotalDiffCount,
                        highlighted,
                        result.RemovedCount,
                        result.OldSignatureCount,
                        result.NewSignatureCount
                    ) + " " + result.ExtractionSummary
                );
            }
            catch (OperationCanceledException)
            {
                SetStatus("已取消对比。");
            }
            catch (Exception ex)
            {
                SetStatus("对比失败：" + ex.Message);
            }
            finally
            {
                if (_compareCts != null)
                {
                    _compareCts.Dispose();
                    _compareCts = null;
                }

                if (!IsDisposed)
                {
                    SetCompareUiState(false);
                }
            }
        }

        private bool CanDisplayResult(Document oldDoc, Document newDoc)
        {
            if (IsDisposed)
            {
                return false;
            }
            var open = DiffSession.GetOpenDocuments();
            if (open.Any(item => ReferenceEquals(item.Document, oldDoc)) &&
                open.Any(item => ReferenceEquals(item.Document, newDoc)))
            {
                return true;
            }
            _currentOldDocument = null;
            _currentNewDocument = null;
            _allDiffItems.Clear();
            UpdateRegistration(null);
            ApplyFilter();
            SetStatus("对比期间有图纸被关闭。");
            return false;
        }

        private DiffResult _currentResult;

        private void ShowResult(Document oldDoc, Document newDoc, DiffResult result)
        {
            _currentOldDocument = oldDoc;
            _currentNewDocument = newDoc;
            _allDiffItems.Clear();
            _allDiffItems.AddRange(result.Items);
            UpdateRegistration(result.Registration);
            _currentResult = result;
            _registrationLabel.Text += " " + result.ExtractionSummary;
            _registrationToolTip.SetToolTip(_registrationLabel, _registrationLabel.Text);
            ApplyFilter();
        }

        private void UpdateRegistration(string value)
        {
            _currentResult = default;
            _currentRegistration = value;
            _registrationLabel.Text = value ?? "";
            _registrationToolTip.SetToolTip(_registrationLabel, value ?? "");
        }

        private void OnExportClicked(object sender, EventArgs e)
        {
            if (_currentOldDocument == null || _currentNewDocument == null)
            {
                SetStatus("请先对比，再导出报告。");
                return;
            }

            string oldName = _currentOldDocument == null ? string.Empty : _currentOldDocument.Name;
            string newName = _currentNewDocument == null ? string.Empty : _currentNewDocument.Name;
            using (SaveFileDialog dialog = new SaveFileDialog())
            {
                dialog.Title = "导出图纸差异报告";
                dialog.Filter = "CSV 文件 (*.csv)|*.csv|文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                dialog.FileName = DiffExport.BuildDefaultFileName(oldName, newName);
                dialog.DefaultExt = "csv";
                dialog.AddExtension = true;
                dialog.OverwritePrompt = true;

                if (dialog.ShowDialog(this) != DialogResult.OK)
                {
                    SetStatus("已取消导出。");
                    return;
                }

                try
                {
                    DiffExport.WriteCsv(dialog.FileName, _allDiffItems, oldName, newName, _currentRegistration,
                        _currentResult.OldExtraction, _currentResult.NewExtraction);
                    SetStatus($"已导出 {_allDiffItems.Count} 条差异：{dialog.FileName}");
                }
                catch (Exception ex)
                {
                    SetStatus("导出失败：" + ex.Message);
                }
            }
        }

        private void OnCancelCompareClicked(object sender, EventArgs e)
        {
            if (_compareCts == null || _compareCts.IsCancellationRequested)
            {
                return;
            }

            _compareCts.Cancel();
            SetStatus("正在取消对比…");
        }

        private void OnLocateClicked(object sender, EventArgs e)
        {
            LocateSelectedItem();
        }

        private void OnClearClicked(object sender, EventArgs e)
        {
            Document doc = _currentNewDocument;
            if (doc == null)
            {
                OpenDocumentItem selected = _newCombo.SelectedItem as OpenDocumentItem;
                doc = selected == null ? null : selected.Document;
            }

            if (doc == null)
            {
                SetStatus("请选择新图。");
                return;
            }

            try
            {
                DiffSession.Clear(doc);
                _allDiffItems.Clear();
                _grid.Rows.Clear();
                _currentOldDocument = null;
                _currentNewDocument = null;
                UpdateRegistration(null);
                SetStatus("已清除对比结果和临时高亮。");
            }
            catch (Exception ex)
            {
                SetStatus("清除失败：" + ex.Message);
            }
        }

        private void OnGridCellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0)
            {
                LocateSelectedItem();
            }
        }

        private void OnGridSelectionChanged(object sender, EventArgs e)
        {
            DiffItem item = _grid.SelectedRows.Count > 0 ? _grid.SelectedRows[0].Tag as DiffItem : null;
            if (item == null)
            {
                _details.Text = "选择一行查看完整变化、位移和新旧值。";
                return;
            }
            var lines = new List<string>();
            if (!string.IsNullOrEmpty(item.ScopeName)) lines.Add(item.ScopeName);
            if (!string.IsNullOrEmpty(item.AspectLabel)) lines.Add(item.AspectLabel);
            if (!string.IsNullOrEmpty(item.Remark)) lines.Add(DiffBrowserText.Detail(item.Remark));
            if (item.IsRegion) lines.Add(DiffBrowserText.Summary(item));
            if (item.OldValue == item.NewValue && !string.IsNullOrEmpty(item.OldValue))
                lines.Add("新旧值相同 " + item.OldValue);
            else
            {
                if (!string.IsNullOrEmpty(item.OldValue)) lines.Add("旧值 " + item.OldValue);
                if (!string.IsNullOrEmpty(item.NewValue)) lines.Add("新值 " + item.NewValue);
            }
            _details.Text = string.Join("\n", lines).Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            _details.Select(0, 0);
            _details.ScrollToCaret();
        }

        private void OnFilterChanged(object sender, EventArgs e)
        {
            ApplyFilter();
        }

        private void RefreshDocuments()
        {
            _documents = DiffSession.GetOpenDocuments();
            _oldCombo.Items.Clear();
            _newCombo.Items.Clear();

            foreach (OpenDocumentItem item in _documents)
            {
                _oldCombo.Items.Add(item);
                _newCombo.Items.Add(item);
            }

            Document activeDocument = ZwSoft.ZwCAD.ApplicationServices.Application.DocumentManager.MdiActiveDocument;
            int activeIndex = -1;
            for (int i = 0; i < _documents.Count; i++)
            {
                if (ReferenceEquals(_documents[i].Document, activeDocument))
                {
                    activeIndex = i;
                    break;
                }
            }

            if (_documents.Count > 0)
            {
                _newCombo.SelectedIndex = activeIndex >= 0 ? activeIndex : 0;
            }

            if (_documents.Count > 1)
            {
                int oldIndex = _newCombo.SelectedIndex == 0 ? 1 : 0;
                _oldCombo.SelectedIndex = oldIndex;
            }
            else if (_documents.Count == 1)
            {
                _oldCombo.SelectedIndex = 0;
            }

            SetStatus(_documents.Count < 2 ? "请至少打开两张图纸。" : "已刷新图纸列表。");
        }

        private void BindDiffItems(IList<DiffItem> items)
        {
            _grid.Rows.Clear();
            _grid.Columns["drawingScope"].Visible = items.Any(item => !string.IsNullOrEmpty(item.ScopeName));
            for (int i = 0; i < items.Count; i++)
            {
                DiffItem item = items[i];
                int rowIndex = _grid.Rows.Add(
                    i + 1,
                    DiffBrowserText.Change(item.ChangeType),
                    DiffBrowserText.Kind(item.Kind),
                    item.Layer,
                    item.Handle,
                    DiffBrowserText.Summary(item),
                    item.OldValue,
                    item.NewValue,
                    string.IsNullOrEmpty(item.AspectLabel) ? DiffBrowserText.Detail(item.Remark) : item.AspectLabel,
                    item.ScopeName
                );
                var row = _grid.Rows[rowIndex];
                row.Tag = item;
                row.Cells["oldValue"].ToolTipText = item.OldValue;
                row.Cells["newValue"].ToolTipText = item.NewValue;
                row.Cells["aspects"].ToolTipText = DiffBrowserText.Detail(item.Remark);
                row.Cells["drawingScope"].ToolTipText = item.ScopeName;
            }

            if (_grid.Rows.Count > 0)
            {
                _grid.Rows[0].Selected = true;
            }
            OnGridSelectionChanged(_grid, EventArgs.Empty);
        }

        private void ApplyFilter()
        {
            string selected = _filterCombo.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(selected) || string.Equals(selected, "全部", StringComparison.OrdinalIgnoreCase))
            {
                BindDiffItems(_allDiffItems);
                return;
            }

            List<DiffItem> filtered = new List<DiffItem>();
            foreach (DiffItem item in _allDiffItems)
            {
                if (item == null)
                {
                    continue;
                }

                if ((selected == "文字内容" && item.Aspects.HasFlag(DiffAspect.Text))
                    || (selected == "仅位置" && item.Aspects == DiffAspect.Position)
                    || (selected == "几何覆盖与结构" && (item.Kind == "LINE COVERAGE" || item.Kind == "ARC COVERAGE"))
                    || (selected == "图块" && (item.Kind == "INSERT" || item.Kind == "BLOCK DEFINITION"
                        || item.Kind == "BLOCK REPRESENTATION"))
                    || (selected == "尺寸标注" && (item.Kind == "ROTATEDDIMENSION" || item.Kind == "ALIGNEDDIMENSION"))
                    || (selected == "表格 / BOM" && item.Kind == "TABLE")
                    || (selected == "图框" && item.Kind == "DRAWING PAGE")
                    || string.Equals(DiffBrowserText.Change(item.ChangeType), selected, StringComparison.Ordinal))
                {
                    filtered.Add(item);
                }
            }

            BindDiffItems(filtered);
        }

        private void LocateSelectedItem()
        {
            if (_currentNewDocument == null)
            {
                SetStatus("请先开始对比。");
                return;
            }

            if (_grid.SelectedRows.Count == 0)
            {
                SetStatus("请先选择一条差异。");
                return;
            }

            DiffItem item = _grid.SelectedRows[0].Tag as DiffItem;
            if (item == null)
            {
                SetStatus("所选行没有可定位的差异。");
                return;
            }

            try
            {
                bool oldPage = item.Kind == "DRAWING PAGE" && !item.ExistsInNew && _currentOldDocument != null;
                DiffSession.Focus(oldPage ? _currentOldDocument : _currentNewDocument, item);
                SetStatus(
                    oldPage ? "已定位到旧图中的图框。" : item.ExistsInNew
                        ? (item.IsRegion ? "已定位到新图中的区域。" :
                            "已定位到新图，图元句柄 " + item.Handle + "。")
                        : "已在新图定位删除项对应的区域。"
                );
            }
            catch (Exception ex)
            {
                SetStatus("定位失败：" + ex.Message);
            }
        }

        private void SetCompareUiState(bool isComparing)
        {
            _isComparing = isComparing;
            _compareButton.Enabled = !isComparing;
            _aiCompareButton.Enabled = !isComparing;
            _refreshButton.Enabled = !isComparing;
            _oldCombo.Enabled = !isComparing;
            _newCombo.Enabled = !isComparing;
            _filterCombo.Enabled = !isComparing;
            _registrationMode.Enabled = !isComparing;
            _scaleInput.Enabled = !isComparing;
            _locateButton.Enabled = !isComparing;
            _clearButton.Enabled = !isComparing;
            _exportButton.Enabled = !isComparing;
            _cancelCompareButton.Enabled = isComparing;

            if (isComparing)
            {
                _progressBar.Visible = true;
                _progressBar.Style = ProgressBarStyle.Marquee;
                _progressBar.MarqueeAnimationSpeed = 24;
            }
            else
            {
                _progressBar.MarqueeAnimationSpeed = 0;
                _progressBar.Style = ProgressBarStyle.Blocks;
                _progressBar.Value = 0;
                _progressBar.Visible = false;
            }
        }

        private void OnCompareProgress(DiffProgressInfo progress)
        {
            if (!_isComparing || IsDisposed)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(progress.Stage))
            {
                SetStatus(progress.Stage);
            }

            if (progress.Percent < 0)
            {
                if (_progressBar.Style != ProgressBarStyle.Marquee)
                {
                    _progressBar.Style = ProgressBarStyle.Marquee;
                    _progressBar.MarqueeAnimationSpeed = 24;
                }

                return;
            }

            if (_progressBar.Style != ProgressBarStyle.Blocks)
            {
                _progressBar.MarqueeAnimationSpeed = 0;
                _progressBar.Style = ProgressBarStyle.Blocks;
            }

            int value = Math.Max(0, Math.Min(100, progress.Percent));
            _progressBar.Value = value;
        }

        private void SetStatus(string message)
        {
            if (!IsDisposed)
            {
                _statusLabel.Text = message ?? string.Empty;
            }
        }
    }
}
