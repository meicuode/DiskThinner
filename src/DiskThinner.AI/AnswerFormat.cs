using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using DiskThinner.Rules;

namespace DiskThinner.AI;

/// <summary>
/// AI 回答里那段 JSON 的格式（docs/phase3-design.md 5.5、5.6 节）。提示词模板里的格式示例和这里一致（测试检查）；
/// 以后接口返回的、用户粘贴回来的回答都按这个格式解析和校验。
/// </summary>
public sealed record AiAnswer
{
    public string? Path { get; init; }

    public string? Owner { get; init; }

    public string? Vendor { get; init; }

    public string? Purpose { get; init; }

    public string? Risk { get; init; }

    public string? Confidence { get; init; }

    public string? Suggestion { get; init; }

    public IReadOnlyList<AiDeleteItem>? Delete { get; init; }

    public IReadOnlyList<string>? Commands { get; init; }

    public IReadOnlyList<string>? CloseFirst { get; init; }

    public string? Relocate { get; init; }

    public IReadOnlyList<string>? Basis { get; init; }

    public IReadOnlyList<string>? CheckBeforeDelete { get; init; }
}

public sealed record AiDeleteItem(string? Path, string? Reason);

public static class AnswerFormat
{
    /// <summary>JSON 里的字段名，按模板里的顺序。</summary>
    public static readonly IReadOnlyList<string> Fields =
        ["path", "owner", "vendor", "purpose", "risk", "confidence", "suggestion", "delete", "commands", "close_first", "relocate", "basis", "check_before_delete"];

    /// <summary>风险的五档。没有"安全"：AI 给出的风险最低是"需重新下载"（决策点 F4）。</summary>
    public static readonly IReadOnlyList<string> RiskValues = ["redownload", "history", "user_data", "program", "unknown"];

    public static readonly IReadOnlyList<string> ConfidenceValues = ["high", "medium", "low"];

    /// <summary>AI 的风险对应到 DiskThinner 的风险等级（5.6 节）；缺失和不认识的值按"不能删"处理。</summary>
    public static Risk ToRisk(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "redownload" => Risk.Low,
        "history" => Risk.Medium,
        "user_data" => Risk.High,
        _ => Risk.Never,
    };

    private static readonly AnswerJsonContext Context = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    });

    /// <summary>解析一段回答 JSON；格式不对时返回 null。</summary>
    public static AiAnswer? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, Context.AiAnswer);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string Serialize(AiAnswer answer) => JsonSerializer.Serialize(answer, Context.AiAnswer);
}

[JsonSerializable(typeof(AiAnswer))]
internal sealed partial class AnswerJsonContext : JsonSerializerContext;
