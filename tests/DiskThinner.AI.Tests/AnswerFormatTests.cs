using System.Text.Json;
using DiskThinner.Rules;

namespace DiskThinner.AI.Tests;

public class AnswerFormatTests
{
    [Fact]
    public void FieldsMatchRecord()
    {
        using var doc = JsonDocument.Parse(AnswerFormat.Serialize(new AiAnswer()));
        Assert.Equal(AnswerFormat.Fields, doc.RootElement.EnumerateObject().Select(p => p.Name));
    }

    /// <summary>决策点 F4：AI 不能给出"安全"，最低是"需重新下载"。</summary>
    [Fact]
    public void RiskHasNoSafeLevel()
    {
        Assert.DoesNotContain("safe", AnswerFormat.RiskValues);
        Assert.All(AnswerFormat.RiskValues, v => Assert.True(AnswerFormat.ToRisk(v) >= Risk.Low));
    }

    [Theory]
    [InlineData("redownload", Risk.Low)]
    [InlineData(" History ", Risk.Medium)]
    [InlineData("user_data", Risk.High)]
    [InlineData("program", Risk.Never)]
    [InlineData("unknown", Risk.Never)]
    [InlineData("safe", Risk.Never)]
    [InlineData("", Risk.Never)]
    [InlineData(null, Risk.Never)]
    public void RiskMapping(string? value, Risk expected)
    {
        Assert.Equal(expected, AnswerFormat.ToRisk(value));
    }

    [Fact]
    public void ParsesTypicalAnswer()
    {
        const string json = """
            {
              "path": "%LOCALAPPDATA%\\ms-playwright",
              "owner": "Playwright",
              "vendor": "Microsoft",
              "purpose": "Playwright 下载的浏览器",
              "risk": "redownload",
              "confidence": "high",
              "suggestion": "删除旧版 chromium-1140",
              "delete": [{ "path": "%LOCALAPPDATA%\\ms-playwright\\chromium-1140", "reason": "旧版本" }],
              "commands": ["npx playwright install"],
              "close_first": [],
              "relocate": "设置 PLAYWRIGHT_BROWSERS_PATH",
              "basis": ["目录名和默认位置一致"],
              "check_before_delete": ["确认没有正在运行的测试"],
              "extra": "AI 多写的字段会被忽略",
            }
            """;
        var answer = AnswerFormat.Parse(json);
        Assert.NotNull(answer);
        Assert.Equal("Playwright", answer.Owner);
        Assert.Equal(Risk.Low, AnswerFormat.ToRisk(answer.Risk));
        Assert.Equal(@"%LOCALAPPDATA%\ms-playwright\chromium-1140", Assert.Single(answer.Delete!).Path);
        Assert.Empty(answer.CloseFirst!);
    }

    [Fact]
    public void BadJsonGivesNull()
    {
        Assert.Null(AnswerFormat.Parse("这不是 JSON"));
        Assert.Null(AnswerFormat.Parse("""{ "risk": 3 }"""));
    }
}
