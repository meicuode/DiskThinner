using System.Globalization;
using DiskThinner.AI.Evidence;

namespace DiskThinner.AI;

/// <summary>生成的提示词。<see cref="Items"/> 是实际覆盖的位置数（批量超长时会减少）。</summary>
public sealed record PromptResult(string Text, int Items, bool Trimmed)
{
    public int Chars => Text.Length;
}

/// <summary>
/// 套模板生成提示词（docs/phase3-design.md 5.5 节）。模板是嵌入的文本文件，按界面语言选择，没有对应语言时用中文。
/// 超长时按顺序减少明细：去掉子目录的第二层 → 子项减到 6 个 → 程序减到 2 个 → 扩展名减到 5 种 → 命令行工具减到 8 个；
/// 批量时再减少处数，最少 5 处。返回的文本用 \n 换行。
/// </summary>
public static class PromptBuilder
{
    public const int SingleLimit = 6_000;
    public const int BatchLimit = 16_000;
    public const int MinBatchItems = 5;

    /// <summary>裁剪的级数（0 = 不裁剪）。</summary>
    internal const int TrimLevels = 5;

    public const string SingleTemplate = "analyze-directory.v1";
    public const string BatchTemplate = "analyze-batch.v1";

    public static PromptResult Build(EvidenceCard card, int limit = SingleLimit)
    {
        var template = Template(SingleTemplate);
        string text = "";
        for (var level = 0; level <= TrimLevels; level++)
        {
            text = Fill(template, EvidenceJson.Serialize(Trim(card, level)), 1);
            if (text.Length <= limit)
            {
                return new PromptResult(text, 1, level > 0);
            }
        }

        return new PromptResult(text, 1, true);
    }

    public static PromptResult Build(BatchEvidence batch, int limit = BatchLimit)
    {
        var template = Template(BatchTemplate);
        string text = "";
        for (var level = 0; level <= TrimLevels; level++)
        {
            var trimmed = Trim(batch, level);
            text = Fill(template, EvidenceJson.Serialize(trimmed), trimmed.Items.Count);
            if (text.Length <= limit)
            {
                return new PromptResult(text, trimmed.Items.Count, level > 0);
            }
        }

        // 明细减到最少还是太长：从最小的一处开始去掉，最少留 5 处
        var items = Trim(batch, TrimLevels).Items.ToList();
        while (items.Count > MinBatchItems)
        {
            items.RemoveAt(items.Count - 1);
            var smaller = Trim(batch, TrimLevels) with { Items = items };
            text = Fill(template, EvidenceJson.Serialize(smaller), items.Count);
            if (text.Length <= limit)
            {
                break;
            }
        }

        return new PromptResult(text, Math.Min(items.Count, batch.Items.Count), true);
    }

    /// <summary>按级数裁剪一张证据卡（第 5.5 节的顺序，每一级包含前面的所有级）。</summary>
    internal static EvidenceCard Trim(EvidenceCard card, int level)
    {
        if (level >= 1)
        {
            card = card with { Children = card.Children.Select(c => c with { Children = null }).ToList() };
        }

        if (level >= 2 && card.Children.Count > 6)
        {
            var removed = card.Children.Skip(6).ToList();
            var count = (card.OtherChildren?.Count ?? 0) + removed.Count;
            var bytes = (card.OtherChildren?.Bytes ?? 0) + removed.Sum(c => c.Bytes);
            card = card with
            {
                Children = card.Children.Take(6).ToList(),
                OtherChildren = new OtherChildren(count, DiskThinner.Core.ByteSize.Format(bytes)) { Bytes = bytes },
            };
        }

        if (level >= 3 && card.Executables.Count > 2)
        {
            card = card with { Executables = card.Executables.Take(2).ToList() };
        }

        if (level >= 4)
        {
            card = card with { Extensions = EvidenceCollector.TrimExtensions(card.Extensions, 5) };
        }

        if (level >= 5 && card.DevTools is { Count: > 8 } tools)
        {
            card = card with { DevTools = tools.Take(8).ToList() };
        }

        return card;
    }

    internal static BatchEvidence Trim(BatchEvidence batch, int level) => batch with
    {
        Items = batch.Items.Select(i => Trim(i, level)).ToList(),
        DevTools = level >= 5 && batch.DevTools.Count > 8 ? batch.DevTools.Take(8).ToList() : batch.DevTools,
    };

    private static string Fill(string template, string evidence, int count) =>
        template.Replace("{{count}}", count.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{evidence}}", evidence.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);

    /// <summary>读取嵌入的模板：先找界面语言的，没有就用中文。换行统一成 \n（仓库里的文本文件检出后可能是 CRLF）。</summary>
    internal static string Template(string name)
    {
        var culture = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-Hans" : CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        var asm = typeof(PromptBuilder).Assembly;
        using var stream = asm.GetManifestResourceStream($"DiskThinner.AI.Prompts.{name}.{culture}.txt")
            ?? asm.GetManifestResourceStream($"DiskThinner.AI.Prompts.{name}.zh-Hans.txt")
            ?? throw new InvalidOperationException($"missing prompt template {name}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n') + "\n";
    }
}
