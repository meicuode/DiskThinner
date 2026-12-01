using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DiskThinner.AI.Evidence;

/// <summary>
/// 证据卡（docs/phase3-design.md 5.1、5.3 节）：一个目录的统计信息，写进提示词。字段名是英文 snake_case，值里的说明跟随界面语言。
/// 所有字符串在收集时已经脱敏（<see cref="Redactor"/>）。批量时每处的 <see cref="Format"/>、<see cref="Os"/>、<see cref="DevTools"/> 为空，
/// 只在外层写一次。
/// </summary>
public sealed record EvidenceCard
{
    public string? Format { get; init; }

    public string? Os { get; init; }

    public required string Path { get; init; }

    /// <summary>扫描后被删掉了：扫描树里还有，磁盘上已经没有。</summary>
    public string? Note { get; init; }

    public required string Size { get; init; }

    public required long SizeBytes { get; init; }

    public required int Files { get; init; }

    public required int Dirs { get; init; }

    public string? Created { get; init; }

    public string? LastWrite { get; init; }

    public int? LastWriteDaysAgo { get; init; }

    public IReadOnlyList<ChildEvidence> Children { get; init; } = [];

    public OtherChildren? OtherChildren { get; init; }

    /// <summary>按占用的扩展名分布（比例，两位小数），最后一项是 other。</summary>
    public IReadOnlyDictionary<string, double> Extensions { get; init; } = new Dictionary<string, double>();

    public IReadOnlyList<ExecutableEvidence> Executables { get; init; } = [];

    public OwnerGuess? OwnerGuess { get; init; }

    public IReadOnlyList<string> InstalledMatches { get; init; } = [];

    public IReadOnlyList<string>? DevTools { get; init; }

    public IReadOnlyList<RuleInside> RulesInside { get; init; } = [];

    public IReadOnlyList<ProtectedInside> ProtectedInside { get; init; } = [];

    public required string Monitoring { get; init; }

    public IReadOnlyList<string> Writers { get; init; } = [];

    public IReadOnlyList<string> OpenBy { get; init; } = [];

    /// <summary>占用查询失败（Restart Manager 不可用）。</summary>
    public bool? OpenByUnavailable { get; init; }

    /// <summary>子树太大，只统计了前面一部分节点。</summary>
    public bool? Truncated { get; init; }

    /// <summary>超时，有些信息没来得及收集。</summary>
    public bool? Partial { get; init; }
}

public sealed record ChildEvidence
{
    public required string Name { get; init; }

    /// <summary>dir 或 file。</summary>
    public required string Type { get; init; }

    public required string Size { get; init; }

    public int? Files { get; init; }

    public string? LastWrite { get; init; }

    public IReadOnlyList<ChildEvidence>? Children { get; init; }

    /// <summary>占用（字节），只在裁剪时用，不写进提示词。</summary>
    [JsonIgnore]
    public long Bytes { get; init; }
}

public sealed record OtherChildren(int Count, string Size)
{
    [JsonIgnore]
    public long Bytes { get; init; }
}

public sealed record ExecutableEvidence
{
    /// <summary>相对于被分析目录的路径。</summary>
    public required string Path { get; init; }

    public string? Product { get; init; }

    public string? Company { get; init; }

    public string? Description { get; init; }

    public string? Version { get; init; }

    public string? Signer { get; init; }

    public bool? SignatureValid { get; init; }
}

public sealed record OwnerGuess(string Name, string? Vendor, string Source, IReadOnlyList<string> Basis);

public sealed record RuleInside(string Path, string Rule, string Kind, string Risk, string Size);

public sealed record ProtectedInside(string Path, string Reason);

/// <summary>批量提示词的证据：本机信息只写一次，每处一张证据卡。</summary>
public sealed record BatchEvidence
{
    public required string Format { get; init; }

    public required string Os { get; init; }

    public IReadOnlyList<string> DevTools { get; init; } = [];

    public required IReadOnlyList<EvidenceCard> Items { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower, WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EvidenceCard))]
[JsonSerializable(typeof(BatchEvidence))]
internal sealed partial class EvidenceJsonContext : JsonSerializerContext;

public static class EvidenceJson
{
    // 中文不转义：只用来显示和复制，不嵌进网页
    private static readonly EvidenceJsonContext Context = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static string Serialize(EvidenceCard card) => JsonSerializer.Serialize(card, Context.EvidenceCard);

    public static string Serialize(BatchEvidence batch) => JsonSerializer.Serialize(batch, Context.BatchEvidence);
}
