using System.Text.Json;
using DiskThinner.AI.Evidence;
using DiskThinner.Inventory;
using DiskThinner.Rules;
using DiskThinner.Scanner;

namespace DiskThinner.AI.Tests;

public class EvidenceTests
{
    private const string Tool = @"Users\demo\AppData\Local\tool";
    private static readonly long Written = new DateTime(2026, 9, 2, 12, 0, 0, DateTimeKind.Utc).ToFileTimeUtc();

    private static readonly (string Path, long Size)[] Files =
    [
        ($@"{Tool}\v2\app.exe", 300),
        ($@"{Tool}\v2\lib.dll", 200),
        ($@"{Tool}\cache\a.bin", 400),
        ($@"{Tool}\v1\app.exe", 100),
        ($@"{Tool}\v1\lib.dll", 100),
        ($@"{Tool}\demo-notes\DESKTOP-7Q2.log", 50),
        ($@"{Tool}\keys\id", 10),
        ($@"{Tool}\readme", 5),
        (@"Users\demo\AppData\Local\other\x.bin", 70),
    ];

    private static NodeTree Build(params (string Path, long Size)[] files)
    {
        var tree = new NodeTree(64);
        tree.Root = tree.Add(-1, @"C:\", NodeFlags.Directory, 0, 0, 0);
        var dirs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [""] = tree.Root };
        int Dir(string path)
        {
            if (dirs.TryGetValue(path, out var existing))
            {
                return existing;
            }

            var slash = path.LastIndexOf('\\');
            var index = tree.Add(Dir(slash < 0 ? "" : path[..slash]), slash < 0 ? path : path.AsSpan(slash + 1), NodeFlags.Directory, 0, 0, 0);
            dirs[path] = index;
            return index;
        }

        foreach (var (path, size) in files)
        {
            var slash = path.LastIndexOf('\\');
            tree.Add(Dir(path[..slash]), path.AsSpan(slash + 1), NodeFlags.None, size, size, Written);
        }

        tree.Finalize();
        return tree;
    }

    private static readonly LocationRule CacheRule = new()
    {
        Id = "test.tool.cache",
        Mode = MatchMode.Dir,
        Pattern = @"%LOCALAPPDATA%\tool\cache",
        Kind = Kind.Cache,
        Risk = Risk.Safe,
        Tier = Tier.Reviewed,
        Purpose = "测试缓存",
        Impact = "会自动重建",
    };

    private static InventorySnapshot Inventory() => new(
    [
        new InstalledApp { Name = "Tool", Source = AppSource.Registry, Version = "2.0", InstallLocation = @"C:\Users\demo\AppData\Local\tool" },
        new InstalledApp { Name = "uv", Source = AppSource.CommandLine, Version = "0.5.4" },
        new InstalledApp { Name = "@playwright/test", Source = AppSource.Npm, Version = "1.48.0" },
        new InstalledApp { Name = "Unrelated Editor", Source = AppSource.Registry, InstallLocation = @"C:\Program Files\Editor" },
    ], TimeSpan.Zero, []);

    internal static (EvidenceSources Sources, int Node) Setup(Func<EvidenceSources, EvidenceSources>? change = null)
    {
        var tree = Build(Files);
        var engine = new RuleEngine(new RuleSet([], [CacheRule]), PathContext.Default,
            [new ProtectionEntry(@"%LOCALAPPDATA%\tool\keys", ProtectionLevel.Hard, "测试密钥")]);
        var sources = new EvidenceSources
        {
            Tree = tree,
            Classification = engine.Classify(tree),
            Inventory = Inventory(),
            Redactor = new Redactor(RedactorTests.Context()),
            Os = "Windows 11 25H2",
            NowUtc = new DateTime(2026, 10, 19, 12, 0, 0, DateTimeKind.Utc),
            ReadIdentity = p => p.EndsWith(@"v2\app.exe", StringComparison.OrdinalIgnoreCase)
                ? new ExeIdentity(p, "Tool", "Demo Corp", "Tool for DESKTOP-7Q2", "2.0.1")
                : null,
            ReadSignature = p => p.EndsWith(@"v2\app.exe", StringComparison.OrdinalIgnoreCase) ? new SignatureInfo("CN=Demo Corp", true, 0) : SignatureInfo.None,
            ReadCreated = _ => new DateTime(2026, 3, 2, 12, 0, 0, DateTimeKind.Utc),
            Exists = _ => true,
            Monitor = (path, _) => new MonitorFacts("近 30 天常驻监控共 26 天", [@"node.exe ← C:\Users\demo\bin\tool.exe：新建 120 个文件"]),
            OpenBy = files => [@"Code.exe（demo）"],
        };
        return (change is null ? sources : change(sources), tree.FindPath(@"C:\" + Tool));
    }

    [Fact]
    public void BasicFacts()
    {
        var (s, n) = Setup();
        var card = EvidenceCollector.Collect(s, n);

        Assert.Equal(AiModule.EvidenceFormat, card.Format);
        Assert.Equal("Windows 11 25H2", card.Os);
        Assert.Equal(@"%LOCALAPPDATA%\tool", card.Path);
        Assert.Equal(1165, card.SizeBytes);
        Assert.Equal(8, card.Files);
        Assert.Equal("2026-03-02", card.Created);
        Assert.Equal("2026-09-02", card.LastWrite);
        Assert.Equal(47, card.LastWriteDaysAgo);
        Assert.Null(card.Note);
        Assert.Null(card.Truncated);
        Assert.Equal("近 30 天常驻监控共 26 天", card.Monitoring);
        Assert.Equal([@"node.exe ← %USERPROFILE%\bin\tool.exe：新建 120 个文件"], card.Writers);
        Assert.Equal(["Code.exe（<user>）"], card.OpenBy);
    }

    [Fact]
    public void ChildrenSortedWithSecondLevelAndRemainder()
    {
        var (s, n) = Setup();
        var card = EvidenceCollector.Collect(s, n);
        Assert.Equal(["v2", "cache", "v1", "<user>-notes", "keys", "readme"], card.Children.Select(c => c.Name));
        Assert.Equal("dir", card.Children[0].Type);
        Assert.Equal(["app.exe", "lib.dll"], card.Children[0].Children!.Select(c => c.Name));
        Assert.Equal("file", card.Children[^1].Type);
        Assert.Null(card.Children[^1].Children);
        Assert.Null(card.OtherChildren);

        var small = EvidenceCollector.Collect(s, n, EvidenceLimits.Single with { Children = 2, ExpandedChildren = 0 });
        Assert.Equal(2, small.Children.Count);
        Assert.All(small.Children, c => Assert.Null(c.Children));
        Assert.Equal(4, small.OtherChildren!.Count);
        Assert.Equal(265, small.OtherChildren.Bytes);
    }

    [Fact]
    public void ExtensionRatiosAddUpToOne()
    {
        var (s, n) = Setup();
        var card = EvidenceCollector.Collect(s, n);
        Assert.Equal([".bin", ".exe", ".dll", ".log", "(none)"], card.Extensions.Keys);
        Assert.InRange(card.Extensions.Values.Sum(), 0.97, 1.03);

        var two = EvidenceCollector.Collect(s, n, EvidenceLimits.Single with { Extensions = 2 });
        Assert.Equal([".bin", ".exe", "other"], two.Extensions.Keys);
        Assert.Equal(0.31, two.Extensions["other"], 2); // 365 / 1165

        var trimmed = EvidenceCollector.TrimExtensions(card.Extensions, 3);
        Assert.Equal([".bin", ".exe", ".dll", "other"], trimmed.Keys);
        Assert.InRange(trimmed.Values.Sum(), 0.99, 1.01);
    }

    [Fact]
    public void ExecutablesLargestFirstWithIdentity()
    {
        var (s, n) = Setup();
        var card = EvidenceCollector.Collect(s, n);
        Assert.Equal([@"v2\app.exe", @"v1\app.exe"], card.Executables.Select(e => e.Path));
        var main = card.Executables[0];
        Assert.Equal("Tool", main.Product);
        Assert.Equal("<user> Corp", main.Company);
        Assert.Equal("Tool for <computer>", main.Description);
        Assert.Equal("CN=<user> Corp", main.Signer);
        Assert.True(main.SignatureValid);
        Assert.Null(card.Executables[1].Signer);
        Assert.Null(card.Executables[1].SignatureValid);
    }

    [Fact]
    public void RulesAndProtectionInside()
    {
        var (s, n) = Setup();
        var card = EvidenceCollector.Collect(s, n);
        var rule = Assert.Single(card.RulesInside);
        Assert.Equal(("cache", "test.tool.cache", "cache", "regenerates"), (rule.Path, rule.Rule, rule.Kind, rule.Risk));
        var prot = Assert.Single(card.ProtectedInside);
        Assert.Equal(("keys", "测试密钥"), (prot.Path, prot.Reason));
    }

    [Fact]
    public void InstalledMatchesAndDevTools()
    {
        var (s, n) = Setup();
        var card = EvidenceCollector.Collect(s, n);
        Assert.Equal(["Tool 2.0（已装软件）"], card.InstalledMatches);
        Assert.Equal(["@playwright/test 1.48.0", "uv 0.5.4"], card.DevTools);
    }

    /// <summary>第 7 节：证据卡里没有当前用户名和计算机名，任何字段都不行。</summary>
    [Fact]
    public void NoPersonalInformationInJson()
    {
        var (s, n) = Setup();
        var json = EvidenceJson.Serialize(EvidenceCollector.Collect(s, n));
        Assert.DoesNotContain("demo", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DESKTOP-7Q2", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("<user>", json, StringComparison.Ordinal);

        // 字段名是 snake_case，空值不写，中文不转义
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty("last_write_days_ago", out _));
        Assert.False(doc.RootElement.TryGetProperty("note", out _));
        Assert.Contains("近 30 天", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"bytes\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void TruncatedAndGone()
    {
        var (s, n) = Setup(x => x with { MaxNodes = 3, Exists = _ => false });
        var card = EvidenceCollector.Collect(s, n);
        Assert.True(card.Truncated);
        Assert.NotNull(card.Note);
    }

    /// <summary>第 6 节：超出时间预算时跳过签名和占用，标上 partial，其余照常。</summary>
    [Fact]
    public void OverBudgetSkipsSlowSteps()
    {
        var (s, n) = Setup(x => x with { Budget = TimeSpan.Zero });
        var card = EvidenceCollector.Collect(s, n);
        Assert.True(card.Partial);
        Assert.Empty(card.Executables);
        Assert.Empty(card.OpenBy);
        Assert.Equal(1165, card.SizeBytes);
        Assert.NotEmpty(card.Children);
    }

    [Fact]
    public void MissingMonitorAndUnavailableOpenBy()
    {
        var (s, n) = Setup(x => x with { Monitor = null, OpenBy = _ => null });
        var card = EvidenceCollector.Collect(s, n);
        Assert.Equal("未开启写入监控", card.Monitoring);
        Assert.Empty(card.Writers);
        Assert.True(card.OpenByUnavailable);
    }

    [Fact]
    public void BatchWritesMachineInfoOnce()
    {
        var (s, n) = Setup();
        var other = s.Tree.FindPath(@"C:\Users\demo\AppData\Local\other");
        var batch = EvidenceCollector.CollectBatch(s, [n, other]);
        Assert.Equal(2, batch.Items.Count);
        Assert.All(batch.Items, i => Assert.Null(i.Format));
        Assert.All(batch.Items, i => Assert.Null(i.DevTools));
        Assert.All(batch.Items, i => Assert.True(i.Executables.Count <= EvidenceLimits.Batch.Executables));
        Assert.All(batch.Items[0].Children, c => Assert.Null(c.Children));

        var json = EvidenceJson.Serialize(batch);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"dev_tools\""));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "\"format\""));
        Assert.DoesNotContain("demo", json, StringComparison.OrdinalIgnoreCase);
    }
}
