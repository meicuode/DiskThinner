namespace DiskThinner.App.Shell;

/// <summary>
/// 应用图标（Resources/DiskThinner.ico，由 tools/icon/make-icon.ps1 生成，嵌入资源）。主窗口和所有对话框都用它，
/// 不显示 WinForms 的默认图标。图标里有 16 到 256 的各个尺寸，标题栏和 Alt+Tab 按 DPI 选合适的一张。
/// </summary>
internal static class AppIcon
{
    private static readonly Lazy<Icon?> Loaded = new(Load);

    public static Icon? Current => Loaded.Value;

    /// <summary>给窗口设上应用图标；资源读不出来时保持默认图标（不影响使用）。</summary>
    public static void Apply(Form form)
    {
        if (Current is { } icon)
        {
            form.Icon = icon;
        }
    }

    private static Icon? Load()
    {
        try
        {
            using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("DiskThinner.App.ico");
            return stream is null ? null : new Icon(stream);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException)
        {
            return null;
        }
    }
}
