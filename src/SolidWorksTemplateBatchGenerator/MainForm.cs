using System;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SolidWorksTemplateBatchGenerator;

internal sealed class MainForm : Form
{
    private readonly SolidWorksTemplateGenerator _generator = new();

    private readonly TextBox _templatePathTextBox = new();
    private readonly TextBox _csvPathTextBox = new();
    private readonly TextBox _outputDirectoryTextBox = new();
    private readonly TextBox _fileNamePatternTextBox = new();
    private readonly CheckBox _keepSolidWorksVisibleCheckBox = new();
    private readonly ComboBox _solidWorksVersionComboBox = new();
    private readonly Button _inspectTemplateButton = new();
    private readonly Button _loadCsvButton = new();
    private readonly Button _generateButton = new();
    private readonly Button _queueButton = new();
    private readonly Label _summaryLabel = new();
    private readonly ListView _dimensionListView = new();
    private readonly DataGridView _csvPreviewGrid = new();
    private readonly TextBox _logTextBox = new();

    private CsvBatchData? _batchData;
    private System.Collections.Generic.IReadOnlyList<TemplateDimensionInfo> _templateDimensions = Array.Empty<TemplateDimensionInfo>();
    private System.Collections.Generic.IReadOnlyList<SolidWorksInstallationInfo> _installations = Array.Empty<SolidWorksInstallationInfo>();

    public MainForm()
    {
        Text = "SolidWorks 模板批量出件工具";
        Width = 1380;
        Height = 880;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);

        BuildUi();
        LoadInstalledVersions();
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12)
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 320F));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 180F));

        root.Controls.Add(BuildTopPanel(), 0, 0);
        root.Controls.Add(BuildDimensionPanel(), 0, 1);
        root.Controls.Add(BuildPreviewPanel(), 0, 2);
        root.Controls.Add(BuildLogPanel(), 0, 3);

        Controls.Add(root);
    }

    private Control BuildTopPanel()
    {
        var panel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            ColumnCount = 4,
            AutoSize = true
        };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120F));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 130F));

        panel.Controls.Add(new Label
        {
            Text = "SolidWorks版本",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 8, 0)
        }, 0, 0);

        _solidWorksVersionComboBox.Dock = DockStyle.Fill;
        _solidWorksVersionComboBox.DropDownStyle = ComboBoxStyle.DropDownList;
        _solidWorksVersionComboBox.SelectedIndexChanged += (_, _) => PersistSelectedVersion();
        panel.Controls.Add(_solidWorksVersionComboBox, 1, 0);

        _queueButton.Text = "高速批量生成";
        _queueButton.Dock = DockStyle.Fill;
        _queueButton.BackColor = Color.FromArgb(30, 105, 190);
        _queueButton.ForeColor = Color.White;
        _queueButton.FlatStyle = FlatStyle.Flat;
        _queueButton.Font = new Font(Font, FontStyle.Bold);
        _queueButton.Margin = new Padding(4, 0, 0, 0);
        _queueButton.FlatAppearance.BorderSize = 0;
        _queueButton.Click += (_, _) => { using var queue = new QueueForm(); queue.ShowDialog(this); };
        panel.Controls.Add(_queueButton, 3, 0);

        AddPathRow(panel, 1, "母模型文件", _templatePathTextBox, BrowseTemplate);
        AddPathRow(panel, 2, "数据表 CSV", _csvPathTextBox, BrowseCsv);
        AddPathRow(panel, 3, "输出文件夹", _outputDirectoryTextBox, BrowseOutputDirectory);

        panel.Controls.Add(new Label
        {
            Text = "文件名模板",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 10, 8, 0)
        }, 0, 4);

        _fileNamePatternTextBox.Dock = DockStyle.Fill;
        _fileNamePatternTextBox.Text = "{ConfigName}";
        panel.Controls.Add(_fileNamePatternTextBox, 1, 4);

        _keepSolidWorksVisibleCheckBox.Text = "生成时保持 SolidWorks 可见";
        _keepSolidWorksVisibleCheckBox.Checked = true;
        _keepSolidWorksVisibleCheckBox.AutoSize = true;
        _keepSolidWorksVisibleCheckBox.Anchor = AnchorStyles.Left;
        panel.Controls.Add(_keepSolidWorksVisibleCheckBox, 2, 4);

        _inspectTemplateButton.Text = "抓取尺寸";
        _inspectTemplateButton.Dock = DockStyle.Fill;
        _inspectTemplateButton.Click += async (_, _) => await InspectTemplateAsync();
        panel.Controls.Add(_inspectTemplateButton, 2, 1);

        _loadCsvButton.Text = "加载数据";
        _loadCsvButton.Dock = DockStyle.Fill;
        _loadCsvButton.Click += (_, _) => LoadCsv();
        panel.Controls.Add(_loadCsvButton, 2, 2);

        _generateButton.Text = "一键生成";
        _generateButton.Dock = DockStyle.Fill;
        _generateButton.Click += async (_, _) => await GenerateAsync();
        panel.Controls.Add(_generateButton, 3, 4);

        var hintLabel = new Label
        {
            Text = "模板里尺寸名建议和 CSV 列名一致，例如 D0_Bore、D3_FlangeOutside、D5_BoltCircle。",
            AutoSize = true,
            ForeColor = Color.DimGray,
            Margin = new Padding(0, 6, 0, 0)
        };
        panel.Controls.Add(hintLabel, 1, 5);
        panel.SetColumnSpan(hintLabel, 3);

        _summaryLabel.Text = "还没有加载母模型和数据表。";
        _summaryLabel.AutoSize = true;
        _summaryLabel.ForeColor = Color.FromArgb(45, 72, 138);
        _summaryLabel.Margin = new Padding(0, 8, 0, 0);
        panel.Controls.Add(_summaryLabel, 1, 6);
        panel.SetColumnSpan(_summaryLabel, 3);

        return panel;
    }

    private Control BuildDimensionPanel()
    {
        var group = new GroupBox
        {
            Text = "母模型尺寸",
            Dock = DockStyle.Fill,
            Padding = new Padding(10)
        };

        _dimensionListView.Dock = DockStyle.Fill;
        _dimensionListView.View = View.Details;
        _dimensionListView.FullRowSelect = true;
        _dimensionListView.GridLines = true;
        _dimensionListView.Columns.Add("短名称", 180);
        _dimensionListView.Columns.Add("完整名称", 460);
        _dimensionListView.Columns.Add("当前值", 120);
        _dimensionListView.Columns.Add("单位", 70);
        _dimensionListView.Columns.Add("CSV匹配", 120);

        group.Controls.Add(_dimensionListView);
        return group;
    }

    private Control BuildPreviewPanel()
    {
        var group = new GroupBox
        {
            Text = "数据表预览",
            Dock = DockStyle.Fill,
            Padding = new Padding(10)
        };

        _csvPreviewGrid.Dock = DockStyle.Fill;
        _csvPreviewGrid.ReadOnly = true;
        _csvPreviewGrid.AllowUserToAddRows = false;
        _csvPreviewGrid.AllowUserToDeleteRows = false;
        _csvPreviewGrid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.DisplayedCells;
        _csvPreviewGrid.RowHeadersVisible = false;

        group.Controls.Add(_csvPreviewGrid);
        return group;
    }

    private Control BuildLogPanel()
    {
        var group = new GroupBox
        {
            Text = "运行日志 / 报错",
            Dock = DockStyle.Fill,
            Padding = new Padding(10)
        };

        _logTextBox.Dock = DockStyle.Fill;
        _logTextBox.Multiline = true;
        _logTextBox.ReadOnly = true;
        _logTextBox.ScrollBars = ScrollBars.Vertical;
        _logTextBox.BackColor = Color.White;

        group.Controls.Add(_logTextBox);
        return group;
    }

    private void AddPathRow(TableLayoutPanel panel, int rowIndex, string labelText, TextBox textBox, EventHandler browseHandler)
    {
        panel.Controls.Add(new Label
        {
            Text = labelText,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 10, 8, 0)
        }, 0, rowIndex);

        textBox.Dock = DockStyle.Fill;
        panel.Controls.Add(textBox, 1, rowIndex);

        var browseButton = new Button
        {
            Text = "浏览",
            Dock = DockStyle.Fill
        };
        browseButton.Click += browseHandler;
        panel.Controls.Add(browseButton, 3, rowIndex);
    }

    private void BrowseTemplate(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "SolidWorks 零件 (*.sldprt)|*.sldprt|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _templatePathTextBox.Text = dialog.FileName;
        }
    }

    private void BrowseCsv(object? sender, EventArgs e)
    {
        using var dialog = new OpenFileDialog
        {
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _csvPathTextBox.Text = dialog.FileName;
        }
    }

    private void BrowseOutputDirectory(object? sender, EventArgs e)
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = "选择批量生成文件的输出目录"
        };

        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _outputDirectoryTextBox.Text = dialog.SelectedPath;
        }
    }

    private async Task InspectTemplateAsync()
    {
        try
        {
            SetBusy(true);
            AppendLog("开始抓取母模型尺寸...");

            _templateDimensions = await Task.Run(
                () => _generator.InspectTemplate(_templatePathTextBox.Text.Trim(), _keepSolidWorksVisibleCheckBox.Checked));

            BindDimensions();
            UpdateSummary();
            AppendLog("已抓取尺寸 " + _templateDimensions.Count + " 个。");
        }
        catch (Exception ex)
        {
            AppendLog("抓取失败: " + ex.Message);
            MessageBox.Show(this, ex.Message, "抓取尺寸失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void LoadCsv()
    {
        try
        {
            _batchData = CsvBatchReader.Load(_csvPathTextBox.Text.Trim());
            BindPreview();
            BindDimensions();
            UpdateSummary();
            AppendLog("已加载数据表，共 " + _batchData.Rows.Count + " 行。");
        }
        catch (Exception ex)
        {
            AppendLog("加载数据表失败: " + ex.Message);
            MessageBox.Show(this, ex.Message, "加载数据表失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private async Task GenerateAsync()
    {
        try
        {
            if (_batchData == null)
            {
                throw new InvalidOperationException("请先加载数据表。");
            }

            if (_templateDimensions.Count == 0)
            {
                throw new InvalidOperationException("请先抓取母模型尺寸。");
            }

            if (string.IsNullOrWhiteSpace(_outputDirectoryTextBox.Text))
            {
                throw new InvalidOperationException("请先选择输出文件夹。");
            }

            SetBusy(true);
            AppendLog("开始批量生成...");

            var options = new GenerationOptions
            {
                TemplatePath = _templatePathTextBox.Text.Trim(),
                OutputDirectory = _outputDirectoryTextBox.Text.Trim(),
                FileNamePattern = _fileNamePatternTextBox.Text.Trim(),
                KeepSolidWorksVisible = _keepSolidWorksVisibleCheckBox.Checked,
                SelectedInstallation = _solidWorksVersionComboBox.SelectedItem as SolidWorksInstallationInfo
            };

            var summary = await Task.Run(
                () => _generator.Generate(options, _batchData, _templateDimensions, AppendLog));

            AppendLog("生成结束。成功 " + summary.SuccessCount + " 个，失败 " + summary.FailureCount + " 个。");
            MessageBox.Show(
                this,
                "生成结束。" + Environment.NewLine + "成功: " + summary.SuccessCount + Environment.NewLine + "失败: " + summary.FailureCount,
                "批量生成完成",
                MessageBoxButtons.OK,
                summary.FailureCount == 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            AppendLog("生成失败: " + ex.Message);
            MessageBox.Show(this, ex.Message, "批量生成失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void BindDimensions()
    {
        _dimensionListView.BeginUpdate();
        _dimensionListView.Items.Clear();

        var headers = _batchData?.Headers ?? Array.Empty<string>();
        foreach (var dimension in _templateDimensions)
        {
            var matched = headers.Any(header =>
                string.Equals(header, dimension.ShortName, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(header, dimension.FullName, StringComparison.OrdinalIgnoreCase));

            var item = new ListViewItem(dimension.ShortName);
            item.SubItems.Add(dimension.FullName);
            item.SubItems.Add(dimension.CurrentDisplayValue.ToString("0.###"));
            item.SubItems.Add(dimension.UnitLabel);
            item.SubItems.Add(matched ? "已匹配" : "未匹配");
            item.ForeColor = matched ? Color.FromArgb(32, 96, 48) : Color.Firebrick;
            _dimensionListView.Items.Add(item);
        }

        _dimensionListView.EndUpdate();
    }

    private void BindPreview()
    {
        if (_batchData == null)
        {
            _csvPreviewGrid.DataSource = null;
            return;
        }

        var table = new DataTable();
        foreach (var header in _batchData.Headers)
        {
            table.Columns.Add(header);
        }

        foreach (var row in _batchData.Rows.Take(30))
        {
            var dataRow = table.NewRow();
            foreach (var header in _batchData.Headers)
            {
                dataRow[header] = row.TryGetValue(header, out var value) ? value : string.Empty;
            }

            table.Rows.Add(dataRow);
        }

        _csvPreviewGrid.DataSource = table;
    }

    private void UpdateSummary()
    {
        var headerCount = _batchData?.Headers.Count ?? 0;
        var rowCount = _batchData?.Rows.Count ?? 0;
        var matchedCount = _templateDimensions.Count == 0 || _batchData == null
            ? 0
            : _templateDimensions.Count(dimension =>
                _batchData.Headers.Any(header =>
                    string.Equals(header, dimension.ShortName, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(header, dimension.FullName, StringComparison.OrdinalIgnoreCase)));

        _summaryLabel.Text =
            "已选版本: " + ((_solidWorksVersionComboBox.SelectedItem as SolidWorksInstallationInfo)?.ToString() ?? "未指定") +
            " | " +
            "已抓取尺寸: " + _templateDimensions.Count +
            " 个 | 数据表列: " + headerCount +
            " 列 | 数据行: " + rowCount +
            " 行 | 可直接匹配: " + matchedCount + " 个";
    }

    private void AppendLog(string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(new Action<string>(AppendLog), message);
            return;
        }

        _logTextBox.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine);
    }

    private void SetBusy(bool isBusy)
    {
        _solidWorksVersionComboBox.Enabled = !isBusy;
        _inspectTemplateButton.Enabled = !isBusy;
        _loadCsvButton.Enabled = !isBusy;
        _generateButton.Enabled = !isBusy;
        _queueButton.Enabled = !isBusy;
        Cursor = isBusy ? Cursors.WaitCursor : Cursors.Default;
    }

    private void LoadInstalledVersions()
    {
        _installations = SolidWorksVersionCatalog.Discover();
        _solidWorksVersionComboBox.Items.Clear();
        foreach (var installation in _installations)
        {
            _solidWorksVersionComboBox.Items.Add(installation);
        }

        var preferredKey = AppSettingsStore.LoadPreferredVersionKey();
        var preferred = _installations.FirstOrDefault(item =>
            string.Equals(item.PersistedKey, preferredKey, StringComparison.OrdinalIgnoreCase));

        _solidWorksVersionComboBox.SelectedItem = preferred ?? _installations.FirstOrDefault();
        UpdateSummary();
    }

    private void PersistSelectedVersion()
    {
        if (_solidWorksVersionComboBox.SelectedItem is SolidWorksInstallationInfo installation)
        {
            AppSettingsStore.SavePreferredVersionKey(installation.PersistedKey);
        }

        UpdateSummary();
    }
}
