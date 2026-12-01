using System.Globalization;
using DiskThinner.Core;
using DiskThinner.Inventory;
using DiskThinner.Rules;
using DiskThinner.Scanner;

namespace DiskThinner.AI.Evidence;

/// <summary>写入监控看到的情况（由主程序从 monitor.db 的汇总里给出，AI 模块不引用 Monitor）。</summary>
public sealed record MonitorFacts(string Coverage, IReadOnlyList<string> Writers);

/// <summary>
/// 收集证据要用到的数据和可替换的读取函数（测试里换成假的，不读真实文件）。
/// 扫描树在扫描结束后只读，可以在后台线程上读。
/// </summary>
public sealed record EvidenceSources
{
    public required NodeTree Tree { get; init; }

    public required Classification Classification { get; init; }

    /// <summary>归属推断；没有时不写 owner_guess。</summary>
    public OwnerMap? Owners { get; init; }

    /// <summary>已装软件；为空时用 <see cref="Owners"/> 里的。</summary>
    public InventorySnapshot? Inventory { get; init; }

    public required Redactor Redactor { get; init; }

    /// <summary>"Windows 11 25H2"。</summary>
    public string Os { get; init; } = SystemInfo.OsDescription();

    public DateTime NowUtc { get; init; } = DateTime.UtcNow;

    public Func<string, ExeIdentity?> ReadIdentity { get; init; } = ExeIdentityReader.Read;

    public Func<string, SignatureInfo> ReadSignature { get; init; } = ExeIdentityReader.ReadSignature;

    /// <summary>目录的创建时间（UTC）；读不了时返回 null。扫描树里没有创建时间。</summary>
    public Func<string, DateTime?> ReadCreated { get; init; } = DefaultCreated;

    public Func<string, bool> Exists { get; init; } = p => Directory.Exists(p) || File.Exists(p);

    /// <summary>写入监控（路径、是否目录）；为 null 或返回 null 时写"未开启写入监控"。</summary>
    public Func<string, bool, MonitorFacts?>? Monitor { get; init; }

    /// <summary>这些文件现在被哪些程序打开；返回 null 表示查不了。为 null 时不查。</summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<string>?>? OpenBy { get; init; }

    /// <summary>子树最多统计多少个节点（5.3 节）。</summary>
    public int MaxNodes { get; init; } = 2_000_000;

    /// <summary>
    /// 收集的时间预算（第 6 节：单个 5 秒、批量 15 秒）。超出后跳过签名检查和占用查询，证据卡标上 partial。为 null 时不限。
    /// </summary>
    public TimeSpan? Budget { get; init; }

    private static DateTime? DefaultCreated(string path)
    {
        try
        {
            var t = Directory.Exists(path) ? Directory.GetCreationTimeUtc(path) : File.GetCreationTimeUtc(path);
            return t.Year > 1601 ? t : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}

/// <summary>每一项最多写多少（5.3 节）。批量时每处的明细少一些。</summary>
public sealed record EvidenceLimits
{
    public int Children { get; init; } = 12;

    /// <summary>前几个子目录再带一层。</summary>
    public int ExpandedChildren { get; init; } = 6;

    public int GrandChildren { get; init; } = 4;

    public int Extensions { get; init; } = 8;

    public int Executables { get; init; } = 5;

    public int OwnerBasis { get; init; } = 4;

    public int InstalledMatches { get; init; } = 5;

    public int DevTools { get; init; } = 15;

    public int RulesInside { get; init; } = 5;

    public int ProtectedInside { get; init; } = 5;

    public int Writers { get; init; } = 3;

    public int OpenBy { get; init; } = 5;

    /// <summary>查占用的最大文件数（Restart Manager 一次最多登记 200 个）。</summary>
    public int OpenByFiles { get; init; } = 64;

    public static readonly EvidenceLimits Single = new();

    public static readonly EvidenceLimits Batch = new() { Children = 6, ExpandedChildren = 0, Extensions = 5, Executables = 2 };
}

/// <summary>从扫描树、规则、归属、已装软件、签名、写入监控、占用收集一个目录的证据（5.3 节）。不读任何文件内容。</summary>
public static class EvidenceCollector
{
    private const string Other = "other";
    private const string NoExtension = "(none)";

    /// <summary>单个目录：带本机信息（format、os、dev_tools）。</summary>
    public static EvidenceCard Collect(EvidenceSources s, int node, EvidenceLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= EvidenceLimits.Single;
        var card = CollectItem(s, node, limits, new Clock(s.Budget), cancellationToken);
        return card with { Format = AiModule.EvidenceFormat, Os = s.Os, DevTools = DevTools(s, limits.DevTools) };
    }

    /// <summary>批量：本机信息只写一次，每处用批量的上限。</summary>
    public static BatchEvidence CollectBatch(EvidenceSources s, IReadOnlyList<int> nodes, EvidenceLimits? limits = null, CancellationToken cancellationToken = default)
    {
        limits ??= EvidenceLimits.Batch;
        var items = new List<EvidenceCard>(nodes.Count);
        var clock = new Clock(s.Budget);
        foreach (var n in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            items.Add(CollectItem(s, n, limits, clock, cancellationToken));
        }

        return new BatchEvidence { Format = AiModule.EvidenceFormat, Os = s.Os, DevTools = DevTools(s, limits.DevTools), Items = items };
    }

    /// <summary>本机的命令行工具和 npm 全局包（帮助 AI 判断是不是某个开发工具下载的东西）。</summary>
    public static IReadOnlyList<string> DevTools(EvidenceSources s, int max)
    {
        var inventory = s.Inventory ?? s.Owners?.Inventory ?? InventorySnapshot.Empty;
        return inventory.Apps
            .Where(a => a.Source is AppSource.CommandLine or AppSource.Npm)
            .DistinctBy(a => AppNames.Key(a.Name))
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .Select(a => s.Redactor.Text(a.Version is { Length: > 0 } v ? $"{a.Name} {v}" : a.Name))
            .ToList();
    }

    /// <summary>时间预算：超出后跳过慢的步骤（签名、占用）。</summary>
    private sealed class Clock(TimeSpan? budget)
    {
        private readonly System.Diagnostics.Stopwatch _watch = System.Diagnostics.Stopwatch.StartNew();

        public bool Over => budget is { } b && _watch.Elapsed >= b;
    }

    private static EvidenceCard CollectItem(EvidenceSources s, int n, EvidenceLimits limits, Clock clock, CancellationToken ct)
    {
        var partial = false;
        var tree = s.Tree;
        var r = s.Redactor;
        ref var node = ref tree[n];
        var fullPath = tree.GetPath(n);
        var isDir = node.IsDirectory;

        // ---- 遍历子树：扩展名、最大的 exe、规则认识的子位置、受保护的子位置、最大的文件 ----
        var walk = Walk(s, n, limits, ct);

        var lastWrite = node.LastWriteUtc > 0 ? DateTime.FromFileTimeUtc(node.LastWriteUtc) : (DateTime?)null;
        var created = s.ReadCreated(fullPath);
        var gone = !s.Exists(fullPath);

        // ---- 直接子项 ----
        var (children, others) = Children(s, n, limits);

        // ---- 程序的身份和签名 ----
        var executables = new List<ExecutableEvidence>();
        foreach (var exe in walk.Executables)
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Over)
            {
                partial = true;
                break;
            }

            var path = tree.GetPath(exe);
            var id = s.ReadIdentity(path);
            var sig = s.ReadSignature(path);
            executables.Add(new ExecutableEvidence
            {
                Path = r.Text(Relative(fullPath, path)),
                Product = Redact(r, id?.Product),
                Company = Redact(r, id?.Company),
                Description = Redact(r, id?.Description),
                Version = Redact(r, id?.Version),
                Signer = Redact(r, sig.Signer),
                SignatureValid = sig.Signer is null ? null : sig.Valid,
            });
        }

        // ---- 写入监控、占用 ----
        var monitor = s.Monitor?.Invoke(fullPath, isDir);
        IReadOnlyList<string>? openBy = [];
        if (s.OpenBy is { } query && walk.LargestFiles.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            if (clock.Over)
            {
                partial = true;
            }
            else
            {
                openBy = query(walk.LargestFiles.Select(tree.GetPath).ToList());
            }
        }

        return new EvidenceCard
        {
            Path = r.Text(fullPath),
            Note = gone ? L.T("扫描时存在，现在已不存在") : null,
            Size = ByteSize.Format(node.AllocSize),
            SizeBytes = node.AllocSize,
            Files = node.FileCount,
            Dirs = node.DirCount,
            Created = created is { } cr ? Date(cr) : null,
            LastWrite = lastWrite is { } lw ? Date(lw) : null,
            LastWriteDaysAgo = lastWrite is { } t ? Math.Max(0, (int)(s.NowUtc - t).TotalDays) : null,
            Children = children,
            OtherChildren = others,
            Extensions = walk.Extensions,
            Executables = executables,
            OwnerGuess = OwnerGuessFor(s, n, limits),
            InstalledMatches = InstalledMatches(s, n, limits),
            RulesInside = walk.Rules,
            ProtectedInside = walk.Protected,
            Monitoring = r.Text(monitor?.Coverage ?? L.T("未开启写入监控")),
            Writers = (monitor?.Writers ?? []).Take(limits.Writers).Select(r.Text).ToList(),
            OpenBy = (openBy ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Take(limits.OpenBy).Select(r.Text).ToList(),
            OpenByUnavailable = openBy is null ? true : null,
            Truncated = walk.Truncated ? true : null,
            Partial = partial ? true : null,
        };
    }

    private sealed record WalkResult(
        Dictionary<string, double> Extensions,
        List<int> Executables,
        List<RuleInside> Rules,
        List<ProtectedInside> Protected,
        List<int> LargestFiles,
        bool Truncated);

    private static WalkResult Walk(EvidenceSources s, int n, EvidenceLimits limits, CancellationToken ct)
    {
        var tree = s.Tree;
        var c = s.Classification;
        var basePath = tree.GetPath(n);
        var byExt = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        long fileBytes = 0;
        var exes = new TopN(limits.Executables);
        var largest = new TopN(limits.OpenByFiles);
        var rules = new List<(int Node, long Bytes)>();
        var protectedNodes = new List<(int Node, long Bytes)>();
        var visited = 0;
        var truncated = false;

        var stack = new Stack<int>();
        stack.Push(n);
        while (stack.Count > 0)
        {
            var x = stack.Pop();
            if (++visited > s.MaxNodes)
            {
                truncated = true;
                break;
            }

            if ((visited & 0xFFFF) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            ref var item = ref tree[x];
            if (x != n)
            {
                if (c.IsRoot(x))
                {
                    rules.Add((x, item.AllocSize));
                }

                // 受保护的位置只记最上面的一级（父节点不受同一项保护）
                if (c.ProtectionOf(x) is { Level: not ProtectionLevel.None } p && !ReferenceEquals(c.ProtectionOf(item.Parent), p))
                {
                    protectedNodes.Add((x, item.AllocSize));
                }
            }

            if (!item.IsDirectory)
            {
                var name = tree.GetName(x);
                var dot = name.LastIndexOf('.');
                var ext = dot > 0 && name.Length - dot <= 12 ? name[dot..].ToString().ToLowerInvariant() : NoExtension;
                byExt[ext] = byExt.GetValueOrDefault(ext) + item.AllocSize;
                fileBytes += item.AllocSize;
                largest.Add(x, item.AllocSize);
                if (ext == ".exe")
                {
                    exes.Add(x, item.AllocSize);
                }

                continue;
            }

            for (var child = item.FirstChild; child >= 0; child = tree[child].NextSibling)
            {
                stack.Push(child);
            }
        }

        var extensions = Ratios(byExt, fileBytes, limits.Extensions);
        var ruleList = rules.OrderByDescending(r => r.Bytes).Take(limits.RulesInside).Select(r =>
        {
            var rule = c.RuleOf(r.Node)!;
            return new RuleInside(s.Redactor.Text(Relative(basePath, tree.GetPath(r.Node))), rule.Id, Names.Code(rule.Kind), RiskCode(rule.Risk), ByteSize.Format(r.Bytes));
        }).ToList();
        var protList = protectedNodes.OrderByDescending(p => p.Bytes).Take(limits.ProtectedInside)
            .Select(p => new ProtectedInside(s.Redactor.Text(Relative(basePath, tree.GetPath(p.Node))), s.Redactor.Text(c.ProtectionOf(p.Node)!.Reason)))
            .ToList();
        return new WalkResult(extensions, exes.Items(), ruleList, protList, largest.Items(), truncated);
    }

    /// <summary>按占用排序的扩展名比例，取前 <paramref name="max"/> 种，其余合并成 other。比例保留两位小数。</summary>
    internal static Dictionary<string, double> Ratios(Dictionary<string, long> byExt, long total, int max)
    {
        var result = new Dictionary<string, double>();
        if (total <= 0)
        {
            return result;
        }

        var sorted = byExt.OrderByDescending(e => e.Value).ThenBy(e => e.Key, StringComparer.Ordinal).ToList();
        long listed = 0;
        foreach (var (ext, bytes) in sorted.Take(max))
        {
            var ratio = Math.Round((double)bytes / total, 2);
            if (ratio <= 0)
            {
                break;
            }

            result[ext] = ratio;
            listed += bytes;
        }

        if (listed < total)
        {
            result[Other] = Math.Round((double)(total - listed) / total, 2);
        }

        return result;
    }

    /// <summary>把扩展名分布减到 <paramref name="max"/> 种（超长时用），去掉的并入 other。</summary>
    internal static IReadOnlyDictionary<string, double> TrimExtensions(IReadOnlyDictionary<string, double> extensions, int max)
    {
        var named = extensions.Where(e => e.Key != Other).ToList();
        if (named.Count <= max)
        {
            return extensions;
        }

        var result = new Dictionary<string, double>();
        foreach (var (k, v) in named.Take(max))
        {
            result[k] = v;
        }

        result[Other] = Math.Round(1 - result.Values.Sum(), 2);
        return result;
    }

    private static (List<ChildEvidence> Children, OtherChildren? Others) Children(EvidenceSources s, int n, EvidenceLimits limits)
    {
        var tree = s.Tree;
        if (!tree[n].IsDirectory)
        {
            return ([], null);
        }

        var all = tree.Children(n).OrderByDescending(x => tree[x].AllocSize).ToList();
        var list = new List<ChildEvidence>();
        foreach (var x in all.Take(limits.Children))
        {
            var expand = tree[x].IsDirectory && list.Count(ch => ch.Type == "dir") < limits.ExpandedChildren;
            list.Add(Child(s, x, expand ? limits.GrandChildren : 0));
        }

        var rest = all.Skip(limits.Children).ToList();
        var restBytes = rest.Sum(x => tree[x].AllocSize);
        return (list, rest.Count == 0 ? null : new OtherChildren(rest.Count, ByteSize.Format(restBytes)) { Bytes = restBytes });
    }

    private static ChildEvidence Child(EvidenceSources s, int x, int grandChildren)
    {
        var tree = s.Tree;
        ref var item = ref tree[x];
        var isDir = item.IsDirectory;
        return new ChildEvidence
        {
            Name = s.Redactor.Text(tree.GetNameString(x)),
            Type = isDir ? "dir" : "file",
            Size = ByteSize.Format(item.AllocSize),
            Bytes = item.AllocSize,
            Files = isDir ? item.FileCount : null,
            LastWrite = item.LastWriteUtc > 0 ? Date(DateTime.FromFileTimeUtc(item.LastWriteUtc)) : null,
            Children = isDir && grandChildren > 0 && item.FirstChild >= 0
                ? tree.Children(x).OrderByDescending(y => tree[y].AllocSize).Take(grandChildren).Select(y => Child(s, y, 0) with { Files = null, LastWrite = null }).ToList()
                : null,
        };
    }

    private static OwnerGuess? OwnerGuessFor(EvidenceSources s, int n, EvidenceLimits limits)
    {
        if (s.Owners?.Resolve(n) is not { } resolved)
        {
            return null;
        }

        var o = resolved.Owner;
        var source = o.Source switch
        {
            OwnerSource.Rule => "rule",
            OwnerSource.Observed => "observed",
            _ => "inferred",
        };
        var basis = o.Evidence.Take(limits.OwnerBasis).Select(e => s.Redactor.Text(L.F("{0}：{1}", e.KindText, e.Text))).ToList();
        if (resolved.Root != n)
        {
            basis.Insert(0, s.Redactor.Text(L.F("按上级目录 {0} 判断", s.Tree.GetNameString(resolved.Root))));
        }

        return new OwnerGuess(s.Redactor.Text(o.Several ? o.Display : o.Name), Redact(s.Redactor, o.Vendor), source, basis);
    }

    /// <summary>已装软件里名称或安装位置和这个目录、它的子目录对得上的（5.3 节）。</summary>
    private static IReadOnlyList<string> InstalledMatches(EvidenceSources s, int n, EvidenceLimits limits)
    {
        var inventory = s.Inventory ?? s.Owners?.Inventory ?? InventorySnapshot.Empty;
        if (inventory.Apps.Count == 0)
        {
            return [];
        }

        var tree = s.Tree;
        var path = tree.GetPath(n).TrimEnd('\\');
        var keys = tree.Children(n).OrderByDescending(x => tree[x].AllocSize).Take(limits.Children)
            .Select(x => AppNames.Key(tree.GetName(x)))
            .Prepend(AppNames.Key(tree.GetName(n)))
            .Where(k => k.Length >= 3 && !OwnerMap.IsGenericName(k))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        bool Matches(InstalledApp a)
        {
            if (a.InstallLocation is { Length: > 3 } loc)
            {
                var l = loc.TrimEnd('\\');
                if (IsUnder(l, path) || IsUnder(path, l))
                {
                    return true;
                }
            }

            var key = AppNames.Key(a.Name);
            if (key.Length < 3 || OwnerMap.IsGenericName(key))
            {
                return false;
            }

            return keys.Any(k => k == key || (key.Length >= 5 && k.Contains(key, StringComparison.Ordinal)) || (k.Length >= 5 && key.Contains(k, StringComparison.Ordinal)));
        }

        return inventory.Apps.Where(Matches)
            .DistinctBy(a => (AppNames.Key(a.Name), a.Source))
            .Take(limits.InstalledMatches)
            .Select(a => s.Redactor.Text((a.Version is { Length: > 0 } v ? $"{a.Name} {v}" : a.Name) + L.F("（{0}）", a.SourceText)))
            .ToList();
    }

    private static bool IsUnder(string path, string dir) =>
        path.Length >= dir.Length && path.StartsWith(dir, StringComparison.OrdinalIgnoreCase) && (path.Length == dir.Length || path[dir.Length] == '\\');

    /// <summary>AI 能理解的风险名，和回答格式的五档对应（Safe 也写出来，这是规则的风险，不是 AI 的）。</summary>
    private static string RiskCode(Risk risk) => risk switch
    {
        Risk.Safe => "regenerates",
        Risk.Low => "redownload",
        Risk.Medium => "history",
        Risk.High => "user_data",
        Risk.Guide => "system_tool",
        _ => "never",
    };

    private static string Relative(string basePath, string path)
    {
        var b = basePath.TrimEnd('\\');
        return path.Length > b.Length + 1 && path.StartsWith(b, StringComparison.OrdinalIgnoreCase) ? path[(b.Length + 1)..] : path;
    }

    private static string? Redact(Redactor r, string? text) => text is null ? null : r.Text(text);

    private static string Date(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>按大小保留最大的 N 个节点。</summary>
    private sealed class TopN(int max)
    {
        private readonly List<(int Node, long Bytes)> _items = [];

        public void Add(int node, long bytes)
        {
            if (max <= 0)
            {
                return;
            }

            if (_items.Count < max)
            {
                _items.Add((node, bytes));
                return;
            }

            var min = 0;
            for (var i = 1; i < _items.Count; i++)
            {
                if (_items[i].Bytes < _items[min].Bytes)
                {
                    min = i;
                }
            }

            if (bytes > _items[min].Bytes)
            {
                _items[min] = (node, bytes);
            }
        }

        public List<int> Items() => _items.OrderByDescending(i => i.Bytes).ThenBy(i => i.Node).Select(i => i.Node).ToList();
    }
}

/// <summary>系统版本（写进证据卡的 os 字段）。</summary>
public static class SystemInfo
{
    public static string OsDescription()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            var build = int.TryParse(key?.GetValue("CurrentBuildNumber") as string, out var b) ? b : Environment.OSVersion.Version.Build;
            var display = key?.GetValue("DisplayVersion") as string;
            var name = build >= 22000 ? "Windows 11" : "Windows 10";
            return display is { Length: > 0 } ? $"{name} {display}" : $"{name} ({build})";
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException)
        {
            return Environment.OSVersion.VersionString;
        }
    }
}
