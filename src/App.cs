using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--transcribe")
        {
            try
            {
                var engine = Transcription.FindEngine();
                Transcription.ProcessFile(engine, Path.GetFullPath(args[1]), Path.GetFullPath(args[2]),
                    null, CancellationToken.None);
                return 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(Path.Combine(args[2], "error.txt"), ex.ToString());
                return 1;
            }
        }

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var form = new TranscriptionForm())
        {
            if (args.Length == 2 && args[0] == "--preview")
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new Point(-20000, -20000);
                form.Show();
                Application.DoEvents();
                using (var bitmap = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bitmap, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
                    bitmap.Save(args[1], ImageFormat.Png);
                }
                return 0;
            }
            form.AddFiles(args);
            Application.Run(form);
        }
        return 0;
    }
}

internal sealed class TranscriptionForm : Form
{
    private sealed class Job
    {
        internal string Path;
        internal ListViewItem Item;
        internal Transcription.Output Output;
        internal string Error;
    }

    private static readonly Color Ink = Color.FromArgb(24, 36, 50);
    private static readonly Color Muted = Color.FromArgb(83, 99, 117);
    private static readonly Color Accent = Color.FromArgb(14, 91, 104);
    private static readonly Color Canvas = Color.FromArgb(241, 246, 248);
    private static readonly string[] Extensions = {
        "mp4", "mkv", "mov", "avi", "webm", "ts", "m4v", "wmv",
        "mp3", "m4a", "wav", "aac", "flac", "ogg", "opus", "wma"
    };

    private readonly ListView files = new ListView();
    private readonly Label empty;
    private readonly Label summary;
    private readonly Label status;
    private readonly ProgressBar bar = new ProgressBar();
    private readonly TextBox output = new TextBox();
    private readonly Button add, remove, choose, start, stop;
    private CancellationTokenSource running;
    private bool closeWhenStopped;

    internal TranscriptionForm()
    {
        Text = "本地转录";
        Font = new Font("Microsoft YaHei UI", 10F);
        ForeColor = Ink;
        BackColor = Canvas;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(870, 590);
        MinimumSize = new Size(720, 520);
        StartPosition = FormStartPosition.CenterScreen;

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6,
            Padding = new Padding(28, 20, 28, 20), Margin = Padding.Empty };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (int height in new[] { 83, 52, -1, 68, 53, 47 })
            root.RowStyles.Add(height < 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        Controls.Add(root);

        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        heading.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        heading.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var title = LabelFor("本地转录", Ink, 26F, FontStyle.Bold);
        heading.Controls.Add(title, 0, 0);
        heading.Controls.Add(LabelFor("在这台电脑上将录音和视频转成中文字幕与带时间戳的文本", Muted), 0, 1);
        root.Controls.Add(heading, 0, 0);

        var actions = Row(FlowDirection.LeftToRight);
        add = ButtonFor("添加音视频", 128, true);
        remove = ButtonFor("移除所选", 112);
        summary = LabelFor("0 个文件", Muted);
        summary.AutoSize = true;
        summary.Dock = DockStyle.None;
        summary.Margin = new Padding(12, 10, 0, 0);
        actions.Controls.AddRange(new Control[] { add, remove, summary });
        root.Controls.Add(actions, 0, 1);

        var listPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0, 0, 0, 7) };
        files.Dock = DockStyle.Fill;
        files.View = View.Details;
        files.FullRowSelect = true;
        files.HideSelection = false;
        files.GridLines = false;
        files.ShowItemToolTips = true;
        files.Columns.Add("文件", 620);
        files.Columns.Add("状态", 160);
        empty = LabelFor("将音频或视频拖到这里", Muted, 13F);
        empty.TextAlign = ContentAlignment.MiddleCenter;
        empty.BackColor = Color.White;
        var emptyPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(12), Margin = Padding.Empty };
        emptyPanel.Controls.Add(empty);
        listPanel.Controls.Add(files);
        listPanel.Controls.Add(emptyPanel);
        root.Controls.Add(listPanel, 0, 2);
        files.SizeChanged += (sender, e) => files.Columns[0].Width = Math.Max(220, files.ClientSize.Width - 181);

        var location = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Margin = Padding.Empty };
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 94));
        location.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 129));
        location.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        location.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        var locationLabel = LabelFor("字幕保存到", Muted, 9F, FontStyle.Bold);
        location.Controls.Add(locationLabel, 0, 0);
        location.SetColumnSpan(locationLabel, 3);
        output.Text = Transcription.DefaultOutput;
        output.ReadOnly = true;
        output.BackColor = Color.White;
        output.ForeColor = Ink;
        output.Dock = DockStyle.Fill;
        output.Margin = new Padding(0, 7, 10, 0);
        location.Controls.Add(output, 0, 1);
        choose = ButtonFor("更改", 86);
        var open = ButtonFor("打开输出目录", 129);
        open.Margin = Padding.Empty;
        location.Controls.Add(choose, 1, 1);
        location.Controls.Add(open, 2, 1);
        root.Controls.Add(location, 0, 3);

        var progress = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        progress.RowStyles.Add(new RowStyle(SizeType.Absolute, 31));
        progress.RowStyles.Add(new RowStyle(SizeType.Absolute, 10));
        status = LabelFor("选择文件后开始转录", Muted, 9F);
        status.AutoEllipsis = true;
        progress.Controls.Add(status, 0, 0);
        bar.Dock = DockStyle.Fill;
        bar.Margin = Padding.Empty;
        progress.Controls.Add(bar, 0, 1);
        root.Controls.Add(progress, 0, 4);

        var controls = Row(FlowDirection.RightToLeft);
        controls.Padding = new Padding(0, 5, 0, 0);
        start = ButtonFor("开始转录", 130, true);
        stop = ButtonFor("停止", 90);
        start.Margin = new Padding(7, 0, 0, 0);
        stop.Margin = new Padding(7, 0, 0, 0);
        controls.Controls.AddRange(new Control[] { start, stop });
        root.Controls.Add(controls, 0, 5);

        foreach (Control target in new Control[] { this, files, emptyPanel, empty })
        {
            target.AllowDrop = true;
            target.DragEnter += (sender, e) => e.Effect = running == null && e.Data.GetDataPresent(DataFormats.FileDrop)
                ? DragDropEffects.Copy : DragDropEffects.None;
            target.DragDrop += (sender, e) => { if (running == null) AddFiles((string[])e.Data.GetData(DataFormats.FileDrop)); };
        }
        add.Click += (sender, e) => SelectInputs();
        remove.Click += (sender, e) =>
        {
            foreach (ListViewItem item in files.SelectedItems.Cast<ListViewItem>().ToArray()) files.Items.Remove(item);
            RefreshButtons();
        };
        choose.Click += (sender, e) => SelectOutput();
        open.Click += (sender, e) => OpenFolder(output.Text);
        start.Click += async (sender, e) => await StartQueue();
        stop.Click += (sender, e) => RequestStop();
        files.SelectedIndexChanged += (sender, e) => RefreshButtons();
        files.DoubleClick += (sender, e) => OpenSelected();
        FormClosing += (sender, e) =>
        {
            if (running == null) return;
            closeWhenStopped = true;
            e.Cancel = true;
            RequestStop();
        };
        RefreshButtons();
    }

    private Label LabelFor(string text, Color color, float size = 10F, FontStyle style = FontStyle.Regular)
    {
        return new Label { Text = text, ForeColor = color, Dock = DockStyle.Fill, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font.FontFamily, size, style) };
    }

    private static FlowLayoutPanel Row(FlowDirection direction)
    {
        return new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty,
            WrapContents = false, FlowDirection = direction };
    }

    private Button ButtonFor(string text, int width, bool primary = false)
    {
        var button = new Button { Text = text, Width = width, Height = 38, Margin = new Padding(0, 0, 8, 0),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? Accent : Color.White,
            ForeColor = primary ? Color.White : Ink, UseVisualStyleBackColor = false };
        button.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(188, 205, 216);
        button.EnabledChanged += (sender, e) =>
        {
            button.BackColor = !button.Enabled ? Color.FromArgb(226, 233, 237) : primary ? Accent : Color.White;
        };
        return button;
    }

    private void SelectInputs()
    {
        using (var picker = new OpenFileDialog { Title = "选择音频或视频", Multiselect = true,
            Filter = "音频和视频|" + string.Join(";", Extensions.Select(x => "*." + x)) + "|所有文件|*.*" })
        {
            if (picker.ShowDialog(this) == DialogResult.OK) AddFiles(picker.FileNames);
        }
    }

    internal void AddFiles(IEnumerable<string> paths)
    {
        int rejected = 0;
        var existing = new HashSet<string>(files.Items.Cast<ListViewItem>().Select(x => ((Job)x.Tag).Path),
            StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (!File.Exists(path) || !Extensions.Contains(Path.GetExtension(path).TrimStart('.'), StringComparer.OrdinalIgnoreCase))
            {
                rejected++;
                continue;
            }
            string absolute = Path.GetFullPath(path);
            if (!existing.Add(absolute)) continue;
            var item = new ListViewItem(new[] { Path.GetFileName(path), "待转录" }) { ToolTipText = absolute };
            item.Tag = new Job { Path = absolute, Item = item };
            files.Items.Add(item);
        }
        if (rejected > 0) status.Text = "有 " + rejected + " 个项目不是支持的音视频文件";
        else if (files.Items.Count > 0) status.Text = "就绪";
        RefreshButtons();
    }

    private void SelectOutput()
    {
        using (var picker = new FolderBrowserDialog { Description = "选择字幕保存目录", ShowNewFolderButton = true,
            SelectedPath = Directory.Exists(output.Text) ? output.Text : Transcription.AppFolder })
        {
            if (picker.ShowDialog(this) == DialogResult.OK) output.Text = picker.SelectedPath;
        }
    }

    private void OpenFolder(string path)
    {
        try { Directory.CreateDirectory(path); Process.Start(path); }
        catch (Exception ex) { ShowMessage(ex.Message); }
    }

    private void OpenSelected()
    {
        if (files.SelectedItems.Count != 1) return;
        var job = (Job)files.SelectedItems[0].Tag;
        if (job.Error != null) ShowMessage(job.Error);
        else if (job.Output != null)
        {
            try { Process.Start(Path.ChangeExtension(job.Output.Srt, ".txt")); }
            catch (Exception ex) { ShowMessage(ex.Message); }
        }
    }

    private void ShowMessage(string text)
    {
        MessageBox.Show(this, text, "本地转录", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void RefreshButtons()
    {
        bool idle = running == null;
        add.Enabled = choose.Enabled = idle;
        remove.Enabled = idle && files.SelectedItems.Count > 0;
        start.Enabled = idle && files.Items.Cast<ListViewItem>().Any(x => ((Job)x.Tag).Output == null);
        stop.Enabled = !idle && !running.IsCancellationRequested;
        empty.Parent.Visible = files.Items.Count == 0;
        summary.Text = files.Items.Count + " 个文件";
    }

    private void RequestStop()
    {
        if (running == null || running.IsCancellationRequested) return;
        running.Cancel();
        status.Text = "正在停止";
        RefreshButtons();
    }

    private async Task StartQueue()
    {
        if (running != null) return;
        var jobs = files.Items.Cast<ListViewItem>().Select(x => (Job)x.Tag).Where(x => x.Output == null).ToArray();
        if (jobs.Length == 0) return;
        string outputFolder = output.Text;
        running = new CancellationTokenSource();
        var cancel = running.Token;
        RefreshButtons();
        bar.Style = ProgressBarStyle.Marquee;
        status.Text = "正在检查转录引擎";
        int completed = 0, failed = 0;
        try
        {
            string engine = await Task.Run(() => Transcription.FindEngine(), cancel);
            for (int i = 0; i < jobs.Length; i++)
            {
                cancel.ThrowIfCancellationRequested();
                Job job = jobs[i];
                int index = i + 1;
                job.Error = null;
                job.Item.ToolTipText = job.Path;
                job.Item.SubItems[1].Text = "转录中";
                job.Item.EnsureVisible();
                bar.Style = ProgressBarStyle.Marquee;
                status.Text = "正在读取第 " + index + " / " + jobs.Length + " 个文件";
                var observer = new Progress<Transcription.Status>(info =>
                {
                    if (cancel.IsCancellationRequested || job.Item.SubItems[1].Text != "转录中") return;
                    bar.Style = info.Duration > 0 ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
                    if (info.Duration > 0) bar.Value = Math.Min(99, (int)(100 * info.Position / info.Duration));
                    status.Text = string.Format("第 {0} / {1} 个文件    {2}{3}{4}", index, jobs.Length,
                        Transcription.FormatTime(info.Position, false),
                        info.Duration > 0 ? " / " + Transcription.FormatTime(info.Duration, false) : "",
                        string.IsNullOrEmpty(info.Speed) || info.Speed == "N/A" ? "" : "    " + info.Speed);
                });
                try
                {
                    job.Output = await Task.Run(() => Transcription.ProcessFile(engine, job.Path, outputFolder, observer, cancel), cancel);
                    job.Item.SubItems[1].Text = "完成 · " + job.Output.Count + " 条";
                    job.Item.ToolTipText = job.Output.Srt;
                    completed++;
                }
                catch (OperationCanceledException)
                {
                    job.Item.SubItems[1].Text = "已停止";
                    throw;
                }
                catch (Exception ex)
                {
                    job.Error = ex.Message;
                    job.Item.SubItems[1].Text = "失败 · 双击查看";
                    job.Item.ToolTipText = ex.Message;
                    failed++;
                }
            }
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = completed == jobs.Length ? 100 : 0;
            status.Text = "完成 " + completed + " 个" + (failed > 0 ? "，失败 " + failed + " 个（双击文件看原因）" : "，已保存 SRT 和 TXT");
        }
        catch (OperationCanceledException)
        {
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = 0;
            status.Text = "已停止，成功导出 " + completed + " 个文件";
        }
        catch (Exception ex)
        {
            bar.Style = ProgressBarStyle.Continuous;
            bar.Value = 0;
            status.Text = "无法开始转录";
            if (!closeWhenStopped) ShowMessage(ex.Message);
        }
        finally
        {
            running.Dispose();
            running = null;
            RefreshButtons();
            if (closeWhenStopped) Close();
        }
    }
}
