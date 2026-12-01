using System.Text.Json;
using System.Text.RegularExpressions;
using DiskThinner.AI.Evidence;

namespace DiskThinner.AI.Tests;

public partial class PromptBuilderTests
{
    [GeneratedRegex("```json\\n(.*?)\\n```", RegexOptions.Singleline)]
    private static partial Regex JsonBlock();

    private static List<string> Blocks(string text) => JsonBlock().Matches(text).Select(m => m.Groups[1].Value).ToList();

    /// <summary>模板里的回答格式和 AnswerFormat 一致：字段名、风险和置信度的取值（5.6 节）。</summary>
    [Theory]
    [InlineData(PromptBuilder.SingleTemplate, false)]
    [InlineData(PromptBuilder.BatchTemplate, true)]
    public void TemplateAnswerFormatMatches(string name, bool array)
    {
        var template = PromptBuilder.Template(name);
        Assert.Contains("{{evidence}}", template, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(Blocks(template)[0]);
        var example = array ? doc.RootElement[0] : doc.RootElement;
        Assert.Equal(AnswerFormat.Fields, example.EnumerateObject().Select(p => p.Name));
        Assert.Equal(AnswerFormat.RiskValues, example.GetProperty("risk").GetString()!.Split(" | "));
        Assert.Equal(AnswerFormat.ConfidenceValues, example.GetProperty("confidence").GetString()!.Split(" | "));
        foreach (var risk in AnswerFormat.RiskValues)
        {
            Assert.Contains($"   - {risk}：", template, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("\r", template, StringComparison.Ordinal);
    }

    [Fact]
    public void SinglePromptCarriesEvidence()
    {
        var (s, n) = EvidenceTests.Setup();
        var card = EvidenceCollector.Collect(s, n);
        var result = PromptBuilder.Build(card);

        Assert.False(result.Trimmed);
        Assert.Equal(1, result.Items);
        Assert.InRange(result.Chars, 1, PromptBuilder.SingleLimit);
        Assert.DoesNotContain("{{", result.Text, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(Blocks(result.Text)[^1]);
        Assert.Equal(@"%LOCALAPPDATA%\tool", doc.RootElement.GetProperty("path").GetString());
        Assert.DoesNotContain("demo", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    private static EvidenceCard BigCard() => new()
    {
        Format = AiModule.EvidenceFormat,
        Os = "Windows 11 25H2",
        Path = @"%LOCALAPPDATA%\big",
        Size = "10 GB",
        SizeBytes = 10_000,
        Files = 100,
        Dirs = 20,
        Children = Enumerable.Range(0, 12).Select(i => new ChildEvidence
        {
            Name = $"child-{i:00}",
            Type = "dir",
            Size = $"{100 - i} MB",
            Bytes = 100 - i,
            Children = Enumerable.Range(0, 4).Select(j => new ChildEvidence { Name = $"grand-{i}-{j}", Type = "file", Size = "1 MB", Bytes = 1 }).ToList(),
        }).ToList(),
        OtherChildren = new OtherChildren(3, "30 B") { Bytes = 30 },
        Extensions = new Dictionary<string, double> { [".a"] = 0.3, [".b"] = 0.2, [".c"] = 0.1, [".d"] = 0.1, [".e"] = 0.1, [".f"] = 0.05, [".g"] = 0.05, [".h"] = 0.05, ["other"] = 0.05 },
        Executables = Enumerable.Range(0, 5).Select(i => new ExecutableEvidence { Path = $@"bin\tool{i}.exe", Product = "Tool" }).ToList(),
        DevTools = Enumerable.Range(0, 15).Select(i => $"tool{i:00} 1.0").ToList(),
        Monitoring = "未开启写入监控",
    };

    [Fact]
    public void TrimLevelsInOrder()
    {
        var card = BigCard();
        var l1 = PromptBuilder.Trim(card, 1);
        Assert.Equal(12, l1.Children.Count);
        Assert.All(l1.Children, c => Assert.Null(c.Children));

        var l2 = PromptBuilder.Trim(card, 2);
        Assert.Equal(6, l2.Children.Count);
        Assert.Equal(3 + 6, l2.OtherChildren!.Count);
        Assert.Equal(30 + (94 + 93 + 92 + 91 + 90 + 89), l2.OtherChildren.Bytes);
        Assert.Equal(5, l2.Executables.Count);

        var l3 = PromptBuilder.Trim(card, 3);
        Assert.Equal(2, l3.Executables.Count);
        Assert.Equal(9, l3.Extensions.Count);

        var l4 = PromptBuilder.Trim(card, 4);
        Assert.Equal([".a", ".b", ".c", ".d", ".e", "other"], l4.Extensions.Keys);
        Assert.Equal(15, l4.DevTools!.Count);

        Assert.Equal(8, PromptBuilder.Trim(card, 5).DevTools!.Count);
    }

    /// <summary>超长时只裁剪到刚好放得下的那一级，不多裁。</summary>
    [Fact]
    public void BuildTrimsOnlyAsMuchAsNeeded()
    {
        var card = BigCard();
        var full = PromptBuilder.Build(card, int.MaxValue);
        Assert.False(full.Trimmed);

        var level2 = PromptBuilder.Build(PromptBuilder.Trim(card, 2), int.MaxValue).Text;
        var result = PromptBuilder.Build(card, level2.Length);
        Assert.True(result.Trimmed);
        Assert.Equal(level2, result.Text);

        var tiny = PromptBuilder.Build(card, 100);
        Assert.True(tiny.Trimmed);
        Assert.Equal(PromptBuilder.Build(PromptBuilder.Trim(card, 5), int.MaxValue).Text, tiny.Text);
    }

    [Fact]
    public void BatchWritesCountAndKeepsAtLeastFive()
    {
        var items = Enumerable.Range(0, 7).Select(i => BigCard() with { Format = null, Os = null, DevTools = null, Path = $@"%LOCALAPPDATA%\big{i}" }).ToList();
        var batch = new BatchEvidence { Format = AiModule.EvidenceFormat, Os = "Windows 11 25H2", DevTools = BigCard().DevTools!, Items = items };

        var full = PromptBuilder.Build(batch, int.MaxValue);
        Assert.Equal(7, full.Items);
        Assert.Contains(" 7 个占用较大", full.Text, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(full.Text, "\"dev_tools\""));
        using (var doc = JsonDocument.Parse(Blocks(full.Text)[^1]))
        {
            Assert.Equal(7, doc.RootElement.GetProperty("items").GetArrayLength());
        }

        var small = PromptBuilder.Build(batch, 100);
        Assert.True(small.Trimmed);
        Assert.Equal(PromptBuilder.MinBatchItems, small.Items);
        Assert.Contains($" {PromptBuilder.MinBatchItems} 个占用较大", small.Text, StringComparison.Ordinal);
        using var trimmed = JsonDocument.Parse(Blocks(small.Text)[^1]);
        Assert.Equal(PromptBuilder.MinBatchItems, trimmed.RootElement.GetProperty("items").GetArrayLength());
    }
}
