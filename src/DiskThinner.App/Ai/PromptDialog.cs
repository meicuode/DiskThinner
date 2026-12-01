using System.Runtime.InteropServices;
using DiskThinner.AI;
using DiskThinner.App.Controls;
using DiskThinner.App.Shell;
using DiskThinner.Core;

namespace DiskThinner.App.Ai;

/// <summary>
/// "AI 分析提示词"对话框（原型 .p-dlg-prompt，docs/phase3-design.md FR-3、5.2 节）。打开后在后台收集信息、生成提示词，
/// 关闭就取消。文本框可以直接删改，"复制提示词"复制的是改过的内容；"恢复原文"撤回编辑。DiskThinner 不发送任何东西。
/// </summary>
internal sealed class PromptDialog : Form
{
    private readonly TextBox _text = new()
    {
        Multiline = true,
        ScrollBars = ScrollBars.Vertical,
        WordWrap = true,
        AcceptsReturn = true,
        AcceptsTab = false,
        Dock = DockStyle.Fill,
        Font = Theme.Mono,
        BackColor = Theme.Card,
        BorderStyle = BorderStyle.FixedSingle,
        ReadOnly = true,
        AccessibleName = L.T("提示词"),
    };

    private readonly Label _status = Ui.Label(L.T("正在收集信息…"), Theme.Small, Theme.Muted);
    private readonly Button _copy = Ui.Button(L.T("复制提示词"), primary: true);
    private readonly Button _restore = Ui.Button(L.T("恢复原文"));
    private readonly Button _close = Ui.Button(L.T("关闭"));
    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly System.Windows.Forms.Timer _copiedTimer = new() { Interval = 2000 };
    private readonly AiPromptRequest _request;
    private readonly Func<AiPromptRequest, CancellationToken, PromptResult> _generate;
    private PromptResult? _result;
    private string _original = "";
    private bool _disposed;

    public PromptDialog(AiPromptRequest request, string title, Func<AiPromptRequest, CancellationToken, PromptResult> generate)
    {
        _request = request;
        _generate = generate;
        SuspendLayout();
        Text = L.T("AI 分析提示词");
        Font = Theme.Ui;
        AppIcon.Apply(this);
        BackColor = Theme.Card;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(760, 560);
        MinimumSize = new Size(520, 360);
        CancelButton = _close;

        var head = new FlowLayoutPanel { Dock = DockStyle.Top, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(20, 16, 20, 8), BackColor = Theme.Card };
        var titleLabel = Ui.Label(title, Theme.Title);
        titleLabel.MaximumSize = new Size(720, 0);
        var intro = Ui.Label(L.T("复制后粘贴到任意 AI 对话里（DeepSeek、通义千问、Kimi、豆包、ChatGPT、Claude 等）。DiskThinner 不会联网发送。目录名里可能有项目名、公司名，复制前请看一遍，可以直接删改。"), Theme.Ui, Theme.Text);
        intro.MaximumSize = new Size(720, 0);
        intro.Margin = new Padding(0, 8, 0, 0);
        head.Controls.AddRange([titleLabel, intro]);

        var body = new Panel { Dock = DockStyle.Fill, Padding = new Padding(20, 4, 20, 12), BackColor = Theme.Card };
        body.Controls.Add(_text);

        var footer = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(20, 10, 20, 12), BackColor = Theme.Surface, WrapContents = false };
        _copy.Enabled = false;
        _restore.Enabled = false;
        foreach (var b in new[] { _copy, _close, _restore })
        {
            b.Margin = new Padding(8, 0, 0, 0);
        }

        // 底部一行：左边字数和说明，右边按钮
        footer.Controls.AddRange([_copy, _close, _restore]);
        footer.Dock = DockStyle.None;
        footer.Padding = new Padding(0, 10, 20, 12);
        _status.AutoSize = true;
        _status.Margin = new Padding(0, 16, 0, 0);
        var footerRow = new TableLayoutPanel { Dock = DockStyle.Bottom, ColumnCount = 2, AutoSize = true, BackColor = Theme.Surface, Padding = new Padding(20, 0, 0, 0) };
        footerRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footerRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footerRow.Controls.Add(_status, 0, 0);
        footerRow.Controls.Add(footer, 1, 0);

        Controls.Add(body);
        Controls.Add(head);
        Controls.Add(footerRow);

        _copy.Click += (_, _) => Copy();
        _restore.Click += (_, _) =>
        {
            _text.Text = _original;
            _text.SelectionStart = 0;
        };
        _close.Click += (_, _) => Close();
        _text.TextChanged += (_, _) =>
        {
            if (_result is not null)
            {
                _restore.Enabled = !string.Equals(_text.Text, _original, StringComparison.Ordinal);
                UpdateStatus();
            }
        };
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            _copy.Text = L.T("复制提示词");
            UpdateStatus();
        };
        ResumeLayout(false);
        PerformLayout();
    }

    /// <summary>提示词生成完（或失败）时完成。</summary>
    public Task Ready => _ready.Task;

    /// <summary>生成的提示词（编辑前，\r\n 换行）。</summary>
    public string Generated => _original;

    internal TextBox Editor => _text;

    /// <summary>复制用的剪贴板（测试里换掉）。用字段不用属性：窗体的属性要声明设计器序列化方式（WFO1000）。</summary>
    internal Action<string> SetClipboard = text => Clipboard.SetText(text);

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            var token = _cts.Token;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = await Task.Run(() => _generate(_request, token), token);
            watch.Stop();
            if (IsDisposed)
            {
                return;
            }

            _result = result;
            _original = result.Text.Replace("\n", "\r\n", StringComparison.Ordinal);
            _text.ReadOnly = false;
            _text.Text = _original;
            _text.SelectionStart = 0;
            _copy.Enabled = true;
            UpdateStatus();
            AppLog.Write($"生成了 AI 分析提示词：{result.Items} 处，{result.Chars} 字，{watch.ElapsedMilliseconds} 毫秒"); // 只记处数、字数和用时，不记内容
            _copy.Focus();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            if (!IsDisposed)
            {
                _status.Text = L.F("生成失败：{0}", ex.Message);
                AppLog.Write("生成 AI 分析提示词失败：" + ex.GetType().Name + " " + ex.Message);
            }
        }
        finally
        {
            _ready.TrySetResult();
        }
    }

    private void UpdateStatus()
    {
        if (_result is not { } r)
        {
            return;
        }

        var chars = _text.Text.Replace("\r\n", "\n", StringComparison.Ordinal).Length;
        var parts = new List<string> { L.F("{0} 字", chars.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)), L.T("用户名已替换"), L.T("不含文件内容") };
        if (_request.Nodes.Count > 1 && r.Items < _request.Nodes.Count)
        {
            parts.Insert(0, L.F("太长，只放了最大的 {0} 处", r.Items));
        }

        _status.Text = string.Join(" · ", parts);
    }

    private void Copy()
    {
        var text = _text.Text;
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                SetClipboard(text);
                break;
            }
            catch (ExternalException) when (attempt < 2)
            {
                Thread.Sleep(100); // 剪贴板被别的程序占着，稍等再试
            }
            catch (ExternalException)
            {
                MessageBox.Show(this, L.T("复制失败，剪贴板被别的程序占用。请在文本框里全选后按 Ctrl+C。"), Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
        }

        // 焦点在按钮上，按钮文字变成"已复制"，读屏软件能读到
        _copy.Text = L.T("已复制");
        _status.Text = L.T("已复制到剪贴板");
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        if (!_disposed)
        {
            _cts.Cancel();
        }

        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        // 可能释放两次（非模态显示时 Close 已经释放过一次，外面的 using 又释放一次），只做一次
        if (disposing && !_disposed)
        {
            _disposed = true;
            _cts.Cancel();
            _cts.Dispose();
            _copiedTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}
