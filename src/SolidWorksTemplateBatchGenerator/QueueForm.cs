using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace SolidWorksTemplateBatchGenerator;

/// <summary>高速批量生成队列。生成逻辑由 FastQueue 提供，本窗体只负责队列、进度和控制。</summary>
internal sealed class QueueForm : Form
{
    private readonly TextBox _inputText = new();
    private readonly TextBox _outputText = new();
    private readonly ListView _queueView = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _status = new();
    private readonly Label _stats = new();
    private readonly TextBox _log = new();
    private readonly Button _start = new();
    private readonly Button _pause = new();
    private readonly Button _cancel = new();
    private readonly CheckBox _fast = new() { Text = "复用母件", Checked = true, AutoSize = true };
    private readonly CheckBox _quiet = new() { Text = "减少界面刷新", Checked = true, AutoSize = true };
    private readonly CheckBox _retry = new() { Text = "失败时重开重试", Checked = true, AutoSize = true };
    private TableLayoutPanel? _pathPanel;
    private FlowLayoutPanel? _actionPanel;
    private readonly QueueControl _control = new();
    private readonly List<QueueJob> _jobs = new();
    private readonly Dictionary<string, string> _jobRelativeOutputs = new(StringComparer.OrdinalIgnoreCase);
    private Thread? _worker;
    private bool _autoStart;
    private int _logLines;

    public QueueForm(string? input = null, string? output = null, bool autoStart = false)
    {
        Text = "高速批量生成队列";
        Width = 1160;
        Height = 760;
        MinimumSize = new Size(900, 600);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point, 134);
        _autoStart = autoStart;
        BuildUi();
        if (!string.IsNullOrWhiteSpace(input)) _inputText.Text = input;
        if (!string.IsNullOrWhiteSpace(output)) _outputText.Text = output;
        Shown += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_inputText.Text)) ScanInput();
            if (_autoStart && _jobs.Count > 0) BeginQueue();
        };
        FormClosing += (_, e) =>
        {
            if (_worker != null && _worker.IsAlive) { _control.StopRequested = true; e.Cancel = true; }
        };
    }

    private void BuildUi()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 5 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 255));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildPathPanel(), 0, 0);
        root.Controls.Add(BuildActionPanel(), 0, 1);
        root.Controls.Add(BuildQueuePanel(), 0, 2);
        root.Controls.Add(BuildProgressPanel(), 0, 3);
        root.Controls.Add(BuildLogPanel(), 0, 4);
        Controls.Add(root);
    }

    private Control BuildPathPanel()
    {
        var p = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 4 };
        _pathPanel = p;
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82)); p.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112)); p.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 165));
        p.Controls.Add(new Label { Text = "扫描目录", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 6, 0) }, 0, 0);
        _inputText.Dock = DockStyle.Fill; p.Controls.Add(_inputText, 1, 0);
        var scan = new Button { Text = "选择并扫描", Dock = DockStyle.Fill }; scan.Click += (_, _) => BrowseAndScan(); p.Controls.Add(scan, 2, 0);
        p.Controls.Add(new Label { Text = "同名 .csv 自动配对", AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left }, 3, 0);
        p.Controls.Add(new Label { Text = "输出根目录", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 7, 6, 0) }, 0, 1);
        _outputText.Dock = DockStyle.Fill;
        _outputText.Leave += (_, _) => { if (!IsRunning && Path.IsPathRooted(_outputText.Text.Trim())) TryRebase(); };
        p.Controls.Add(_outputText, 1, 1);
        var output = new Button { Text = "浏览", Dock = DockStyle.Fill }; output.Click += (_, _) => BrowseOutput(); p.Controls.Add(output, 2, 1);
        p.Controls.Add(new Label { Text = "默认：源目录\\生成件", AutoSize = true, ForeColor = Color.DimGray, Anchor = AnchorStyles.Left }, 3, 1);
        return p;
    }

    private Control BuildActionPanel()
    {
        var p = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Padding = new Padding(0, 6, 0, 6) };
        _actionPanel = p;
        var add = new Button { Text = "添加母模型…", AutoSize = true }; add.Click += (_, _) => AddMasters(); p.Controls.Add(add);
        var clear = new Button { Text = "清空队列", AutoSize = true }; clear.Click += (_, _) => ClearQueue(); p.Controls.Add(clear);
        _start.Text = "开始高速生成"; _start.AutoSize = true; _start.BackColor = Color.FromArgb(30, 105, 190); _start.ForeColor = Color.White; _start.FlatStyle = FlatStyle.Flat; _start.Click += (_, _) => BeginQueue(); p.Controls.Add(_start);
        _pause.Text = "暂停"; _pause.AutoSize = true; _pause.Enabled = false; _pause.Click += (_, _) => TogglePause(); p.Controls.Add(_pause);
        _cancel.Text = "取消（完成当前行）"; _cancel.AutoSize = true; _cancel.Enabled = false; _cancel.Click += (_, _) => { _control.StopRequested = true; _cancel.Enabled = false; AddLog("已请求取消，将在当前行结束后停止。"); }; p.Controls.Add(_cancel);
        p.Controls.Add(_fast); p.Controls.Add(_quiet); p.Controls.Add(_retry);
        return p;
    }

    private Control BuildQueuePanel()
    {
        var group = new GroupBox { Text = "母件队列  ·  悬停查看完整路径", Dock = DockStyle.Fill, Padding = new Padding(8) };
        _queueView.Dock = DockStyle.Fill; _queueView.View = View.Details; _queueView.FullRowSelect = true; _queueView.GridLines = true; _queueView.HideSelection = false;
        _queueView.ShowItemToolTips=true;
        _queueView.Columns.Add("序号", 55); _queueView.Columns.Add("母模型", 280); _queueView.Columns.Add("规格进度", 105); _queueView.Columns.Add("数据表", 270); _queueView.Columns.Add("输出子目录", 340);
        group.Controls.Add(_queueView); return group;
    }

    private Control BuildProgressPanel()
    {
        var p = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 3 };
        _progress.Dock = DockStyle.Fill; _progress.Minimum = 0; p.Controls.Add(_progress, 0, 0);
        _status.Text = "等待添加模板"; _status.AutoSize = true; p.Controls.Add(_status, 0, 1);
        _stats.Text = "总计 0 | 成功 0 | 失败 0 | 跳过 0"; _stats.AutoSize = true; _stats.ForeColor = Color.FromArgb(45, 72, 138); p.Controls.Add(_stats, 0, 2);
        return p;
    }

    private Control BuildLogPanel()
    {
        var group = new GroupBox { Text = "运行日志", Dock = DockStyle.Fill, Padding = new Padding(8) };
        _log.Dock = DockStyle.Fill; _log.Multiline = true; _log.ReadOnly = true; _log.ScrollBars = ScrollBars.Vertical; _log.BackColor = Color.White; group.Controls.Add(_log); return group;
    }

    private void BrowseAndScan() { using var d = new FolderBrowserDialog { Description = "选择母模型扫描目录" }; if (d.ShowDialog(this) == DialogResult.OK) { _inputText.Text = d.SelectedPath; ScanInput(); } }
    private void BrowseOutput() { using var d = new FolderBrowserDialog { Description = "选择输出根目录" }; if (d.ShowDialog(this) == DialogResult.OK) { _outputText.Text = d.SelectedPath; TryRebase(); } }

    private void ScanInput()
    {
        if (!Directory.Exists(_inputText.Text.Trim())) { AddLog("目录不存在：" + _inputText.Text); return; }
        var root = Path.GetFullPath(_inputText.Text.Trim());
        if (string.IsNullOrWhiteSpace(_outputText.Text)) _outputText.Text = Path.Combine(root, "生成件");
        var found = new List<QueueJob>();
        foreach (var file in EnumerateTemplates(root))
        {
            if (IsIgnored(file, root)) continue;
            var csv = Path.ChangeExtension(file, ".csv");
            if (!File.Exists(csv)) continue;
            found.Add(CreateJob(file, csv, root, _outputText.Text));
        }
        _jobs.Clear(); _jobRelativeOutputs.Clear();
        foreach (var job in found.OrderBy(j => j.TemplatePath, StringComparer.OrdinalIgnoreCase)) { _jobs.Add(job); _jobRelativeOutputs[job.TemplatePath] = GetOutputRelative(job.TemplatePath, root); }
        RefreshQueue();
        AddLog("扫描完成：找到 " + _jobs.Count + " 个母模型/CSV 配对。");
    }

    private void AddMasters()
    {
        using var d = new OpenFileDialog { Filter = "SolidWorks 零件 (*.sldprt)|*.sldprt", Multiselect = true, Title = "选择一个或多个母模型" };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        if (string.IsNullOrWhiteSpace(_outputText.Text)) _outputText.Text = Path.Combine(Path.GetDirectoryName(d.FileNames[0]) ?? Environment.CurrentDirectory, "生成件");
        foreach (var file in d.FileNames)
        {
            var csv = Path.ChangeExtension(file, ".csv");
            if (!File.Exists(csv)) { AddLog("未找到同名 CSV，已跳过：" + Path.GetFileName(file)); continue; }
            if (_jobs.Any(j => string.Equals(j.TemplatePath, file, StringComparison.OrdinalIgnoreCase))) continue;
            var job = CreateJob(file, csv, Path.GetDirectoryName(file) ?? Environment.CurrentDirectory, _outputText.Text);
            _jobs.Add(job); _jobRelativeOutputs[job.TemplatePath] = Path.GetFileNameWithoutExtension(file);
        }
        RefreshQueue();
    }

    private static IEnumerable<string> EnumerateTemplates(string root)
    {
        var pending = new Stack<string>(); pending.Push(root);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            IEnumerable<string> files; IEnumerable<string> dirs;
            try { files = Directory.GetFiles(dir, "*.sldprt"); dirs = Directory.GetDirectories(dir); }
            catch (UnauthorizedAccessException) { continue; }
            catch (IOException) { continue; }
            foreach (var file in files) if (!Path.GetFileName(file).StartsWith("~")) yield return file;
            foreach (var child in dirs)
            {
                var name = Path.GetFileName(child);
                if (name.StartsWith(".swgen-") || (File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue;
                if (!name.Equals("生成件", StringComparison.OrdinalIgnoreCase) && !name.Equals("_logs", StringComparison.OrdinalIgnoreCase) && !name.Equals("temp", StringComparison.OrdinalIgnoreCase) && !name.Equals("locks", StringComparison.OrdinalIgnoreCase)) pending.Push(child);
            }
        }
    }

    private static QueueJob CreateJob(string template, string csv, string sourceRoot, string outputRoot)
    {
        var relative = Path.GetDirectoryName(Path.GetFullPath(template).Substring(Path.GetFullPath(sourceRoot).TrimEnd(Path.DirectorySeparatorChar).Length).TrimStart(Path.DirectorySeparatorChar)) ?? string.Empty;
        return new QueueJob(template, csv, Path.Combine(Path.GetFullPath(outputRoot), relative, Path.GetFileNameWithoutExtension(template)));
    }

    private static bool IsIgnored(string file, string root)
    {
        var relative = Path.GetFullPath(file).Substring(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length).TrimStart(Path.DirectorySeparatorChar);
        return relative.Split(Path.DirectorySeparatorChar).Any(x => x.Equals("生成件", StringComparison.OrdinalIgnoreCase) || x.Equals("_logs", StringComparison.OrdinalIgnoreCase) || x.Equals("temp", StringComparison.OrdinalIgnoreCase) || x.Equals("locks", StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshQueue()
    {
        _queueView.BeginUpdate(); _queueView.Items.Clear();
        for (var i = 0; i < _jobs.Count; i++)
        {
            var j = _jobs[i];
            var item = new ListViewItem((i + 1).ToString());
            item.SubItems.Add(Path.GetFileNameWithoutExtension(j.TemplatePath));
            item.SubItems.Add("待处理");
            item.SubItems.Add(Path.GetFileName(j.CsvPath));
            item.SubItems.Add(_jobRelativeOutputs[j.TemplatePath]);
            item.ToolTipText = string.Join(Environment.NewLine,j.TemplatePath,j.CsvPath,j.OutputDirectory);
            _queueView.Items.Add(item);
        }
        _queueView.EndUpdate(); _status.Text = "队列就绪：" + _jobs.Count + " 个模板"; _progress.Value = 0; _progress.Maximum = Math.Max(1, _jobs.Count);
    }
    private void ClearQueue() { if (IsRunning) return; _jobs.Clear(); _jobRelativeOutputs.Clear(); RefreshQueue(); AddLog("队列已清空。"); }

    private void BeginQueue()
    {
        if (_worker != null && _worker.IsAlive) return;
        if (_jobs.Count == 0) { AddLog("队列为空，请先扫描或添加母模型。"); return; }
        _control.PauseRequested = false; _control.StopRequested = false; _control.Fast = _fast.Checked; _control.Retry = _retry.Checked; _control.Quiet = _quiet.Checked;
        if (!TryRebase()) return;
        _control.LogDirectory = Path.Combine(Path.GetFullPath(_outputText.Text.Trim()), "_logs");
        SetRunning(true); AddLog("开始批量生成，共 " + _jobs.Count + " 个母件。已有文件保留，新增零件逐行校验。");
        var jobs = _jobs.ToArray();
        _worker = new Thread(() =>
        {
            try { FastQueue.Run(jobs, _control, OnUpdate); }
            catch (Exception ex)
            {
                AddLog("队列异常：" + ex.Message);
                if (!IsDisposed) BeginInvoke(new Action(() => { _status.Text = "队列异常：" + ex.Message; SetRunning(false); }));
            }
        }) { IsBackground = true, Name = "FastQueue-STA" };
        _worker.SetApartmentState(ApartmentState.STA); _worker.Start();
    }

    private void TogglePause()
    {
        _control.PauseRequested = !_control.PauseRequested; _pause.Text = _control.PauseRequested ? "继续" : "暂停"; AddLog(_control.PauseRequested ? "已请求暂停。" : "已请求继续。");
    }

    private void OnUpdate(QueueUpdate u)
    {
        if (IsDisposed) return;
        BeginInvoke(new Action(() =>
        {
            var total = u.Total > 0 ? u.Total : _jobs.Count;
            var completed = Math.Min(total, Math.Max(0, u.Success + u.Failed + u.Skipped));
            _progress.Maximum = Math.Max(1, total); _progress.Value = completed;
            var eta = u.SecondsPerPart > 0 ? " | 速度 " + u.SecondsPerPart.ToString("0.0") + " 秒/件 | 预计剩余 " + FormatDuration(u.SecondsPerPart * Math.Max(0, total - completed)) : string.Empty;
            var free = u.FreeGB > 0 ? " | 可用空间 " + u.FreeGB.ToString("0.0") + " GB" : string.Empty;
            var template = u.Index >= 0 && u.Index < _jobs.Count ? Path.GetFileName(_jobs[u.Index].TemplatePath) : string.Empty;
            _status.Text = "母件 " + (u.Index + 1) + "/" + _jobs.Count + "  " + template + (u.CurrentTotal > 0 ? "   " + u.CurrentDone + "/" + u.CurrentTotal : string.Empty) + "   " + (u.State=="running" ? "生成中" : u.Message);
            _stats.Text = "总计 " + total + " | 成功 " + u.Success + " | 失败 " + u.Failed + " | 跳过 " + u.Skipped + " | 剩余 " + (total-completed) + eta + free;
            if (!string.IsNullOrWhiteSpace(u.Message)) AddLog(u.Message!);
            if (u.Index >= 0 && u.Index < _queueView.Items.Count) {
                var item = _queueView.Items[u.Index];
                if (item.SubItems[2].Text=="待处理") item.EnsureVisible();
                if (u.CurrentTotal > 0)
                {
                    item.SubItems[2].Text = u.CurrentDone + " / " + u.CurrentTotal;
                    item.BackColor = u.CurrentDone == u.CurrentTotal ? SystemColors.Window : Color.AliceBlue;
                }
            }
            if (u.State == "done" || u.State == "stopped" || u.State == "failed") SetRunning(false);
        }));
    }

    private bool IsRunning => _worker != null && _worker.IsAlive;
    private void SetRunning(bool running)
    {
        _pause.Text="暂停";
        if (_pathPanel != null) _pathPanel.Enabled = !running;
        if (_actionPanel != null)
            foreach (Control control in _actionPanel.Controls)
                if (control != _pause && control != _cancel) control.Enabled = !running;
        _start.Enabled = !running; _pause.Enabled = running; _cancel.Enabled = running;
        _inputText.Enabled = !running; _outputText.Enabled = !running; _fast.Enabled = !running; _quiet.Enabled = !running; _retry.Enabled = !running;
    }
    private void AddLog(string message)
    {
        if (InvokeRequired) { BeginInvoke(new Action<string>(AddLog), message); return; }
        if (_logLines >= 300) { _log.Select(0, Math.Min(3000, _log.TextLength)); _log.SelectedText = string.Empty; _logLines--; }
        _log.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + message + Environment.NewLine); _logLines++;
    }
    private bool TryRebase()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_outputText.Text) || !Path.IsPathRooted(_outputText.Text.Trim()))
                throw new ArgumentException("请选择绝对输出路径。");
            RebaseOutputs();
            return true;
        }
        catch (Exception ex) { AddLog("输出路径无效  " + ex.Message); return false; }
    }
    private void RebaseOutputs()
    {
        if (string.IsNullOrWhiteSpace(_outputText.Text)) return;
        for (var i = 0; i < _jobs.Count; i++) { var old = _jobs[i]; var rel = _jobRelativeOutputs.TryGetValue(old.TemplatePath, out var value) ? value : Path.GetFileNameWithoutExtension(old.TemplatePath); _jobs[i] = new QueueJob(old.TemplatePath, old.CsvPath, Path.Combine(Path.GetFullPath(_outputText.Text), rel)); }
        RefreshQueue();
    }
    private static string GetOutputRelative(string template, string root)
    {
        var rel = Path.GetFullPath(template).Substring(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length).TrimStart(Path.DirectorySeparatorChar);
        var dir = Path.GetDirectoryName(rel) ?? string.Empty;
        return Path.Combine(dir, Path.GetFileNameWithoutExtension(template));
    }
    private static string FormatDuration(double seconds) { var t = TimeSpan.FromSeconds(Math.Max(0, seconds)); return t.TotalHours >= 1 ? ((int)t.TotalHours).ToString("00") + ":" + t.ToString(@"mm\:ss") : t.ToString(@"m\:ss"); }
}
