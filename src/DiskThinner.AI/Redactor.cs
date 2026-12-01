using System.Text.RegularExpressions;

namespace DiskThinner.AI;

/// <summary>脱敏时要替换的本机信息（docs/phase3-design.md 5.4 节）。测试里用假的，不读真实环境。</summary>
public sealed record RedactionContext
{
    /// <summary>当前用户的目录，例如 C:\Users\demo。</summary>
    public required string Profile { get; init; }

    public required string LocalAppData { get; init; }

    public required string RoamingAppData { get; init; }

    /// <summary>所有用户目录的上一级，例如 C:\Users。</summary>
    public required string ProfilesRoot { get; init; }

    public required string UserName { get; init; }

    public required string MachineName { get; init; }

    /// <summary>别的要当作用户名替换的字符串（显示名、域账户名等）。</summary>
    public IReadOnlyList<string> OtherNames { get; init; } = [];

    public static RedactionContext FromSystem()
    {
        static string F(Environment.SpecialFolder f) => Environment.GetFolderPath(f).TrimEnd('\\');
        var profile = F(Environment.SpecialFolder.UserProfile);
        return new RedactionContext
        {
            Profile = profile,
            LocalAppData = F(Environment.SpecialFolder.LocalApplicationData),
            RoamingAppData = F(Environment.SpecialFolder.ApplicationData),
            ProfilesRoot = Path.GetDirectoryName(profile) ?? @"C:\Users",
            UserName = Environment.UserName,
            MachineName = Environment.MachineName,
            OtherNames = Path.GetFileName(profile) is { Length: > 0 } dir && !string.Equals(dir, Environment.UserName, StringComparison.OrdinalIgnoreCase) ? [dir] : [],
        };
    }
}

/// <summary>
/// 脱敏（5.4 节，不能关闭）：证据卡里的每个字符串在写进提示词之前都经过 <see cref="Text"/>。
/// 顺序：当前用户的目录换成路径令牌 → 其他用户的个人目录编号 → 用户名、计算机名 → 邮箱、账户 SID。
/// 同一个 Redactor 实例里，其他用户的编号固定（一段提示词用一个实例）。
/// </summary>
public sealed partial class Redactor
{
    private static readonly HashSet<string> SharedProfiles = new(StringComparer.OrdinalIgnoreCase) { "Public", "Default", "Default User", "All Users", "<user>" };

    private readonly (string Prefix, string Token)[] _prefixes;
    private readonly Regex _otherUsers;
    private readonly (Regex Pattern, string Replacement)[] _names;
    private readonly Dictionary<string, string> _others = new(StringComparer.OrdinalIgnoreCase);

    public Redactor(RedactionContext context)
    {
        Context = context;
        var profile = context.Profile.TrimEnd('\\');
        _prefixes = new (string, string)[]
            {
                (context.LocalAppData.TrimEnd('\\'), "%LOCALAPPDATA%"),
                (context.RoamingAppData.TrimEnd('\\'), "%APPDATA%"),
                (profile + @"\AppData\LocalLow", "%LOCALLOW%"),
                (profile, "%USERPROFILE%"),
            }
            .Where(p => p.Item1.Length > 3)
            .OrderByDescending(p => p.Item1.Length)
            .ToArray();
        _otherUsers = new Regex(Regex.Escape(context.ProfilesRoot.TrimEnd('\\')) + @"\\([^\\/:*?""<>|\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        var names = new List<(Regex, string)>();
        foreach (var (name, replacement) in context.OtherNames.Select(n => (n, "<user>")).Prepend((context.UserName, "<user>")).Append((context.MachineName, "<computer>"))
                     .Where(n => !string.IsNullOrWhiteSpace(n.Item1)).DistinctBy(n => n.Item1.ToUpperInvariant()).OrderByDescending(n => n.Item1.Length))
        {
            var escaped = Regex.Escape(name.Trim());
            // 3 个字符以上按子串替换；更短的只在整个路径段（或整个词）相等时替换，免得把普通单词弄坏
            var pattern = name.Trim().Length >= 3 ? escaped : $@"(?<![\p{{L}}\p{{N}}_]){escaped}(?![\p{{L}}\p{{N}}_])";
            names.Add((new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), replacement));
        }

        _names = names.ToArray();
    }

    public RedactionContext Context { get; }

    public static Redactor ForSystem() => new(RedactionContext.FromSystem());

    public string Text(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        // 1. 当前用户的目录（出现在句子中间也替换）
        foreach (var (prefix, token) in _prefixes)
        {
            text = ReplacePathPrefix(text, prefix, token);
        }

        // 2. 其他用户的个人目录
        text = _otherUsers.Replace(text, m =>
        {
            var user = m.Groups[1].Value;
            if (SharedProfiles.Contains(user))
            {
                return m.Value;
            }

            if (!_others.TryGetValue(user, out var label))
            {
                label = $"<user{_others.Count + 2}>";
                _others[user] = label;
            }

            return m.Value[..(m.Groups[1].Index - m.Index)] + label;
        });

        // 3. 用户名、计算机名。先把已经换上的令牌藏起来，免得用户名（比如 user）把 %USERPROFILE% 也换坏
        var hidden = new List<string>();
        text = Placeholder().Replace(text, m =>
        {
            hidden.Add(m.Value);
            return $"\u0001{hidden.Count - 1}\u0002";
        });
        foreach (var (pattern, replacement) in _names)
        {
            text = pattern.Replace(text, replacement);
        }

        text = Hidden().Replace(text, m => hidden[int.Parse(m.Groups[1].ValueSpan, System.Globalization.CultureInfo.InvariantCulture)]);

        // 4. 邮箱、账户 SID
        text = Email().Replace(text, "<email>");
        text = Sid().Replace(text, "<sid>");
        return text;
    }

    /// <summary>把 <paramref name="prefix"/> 开头、后面是路径分隔符或结尾的部分换成令牌，不区分大小写。</summary>
    private static string ReplacePathPrefix(string text, string prefix, string token)
    {
        var start = 0;
        while (start < text.Length)
        {
            var i = text.IndexOf(prefix, start, StringComparison.OrdinalIgnoreCase);
            if (i < 0)
            {
                break;
            }

            var end = i + prefix.Length;
            if (end == text.Length || text[end] is '\\' or '/' or '"' or ' ' or ')' or '）' or ',' or '，' or ';' or '；' or '\'')
            {
                text = string.Concat(text.AsSpan(0, i), token, text.AsSpan(end));
                start = i + token.Length;
            }
            else
            {
                start = end;
            }
        }

        return text;
    }

    [GeneratedRegex(@"%(USERPROFILE|LOCALAPPDATA|APPDATA|LOCALLOW)%|<user\d*>|<computer>", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();

    [GeneratedRegex("\u0001(\\d+)\u0002", RegexOptions.CultureInvariant)]
    private static partial Regex Hidden();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Email();

    [GeneratedRegex(@"S-1-5-21(-\d+){3,4}", RegexOptions.CultureInvariant)]
    private static partial Regex Sid();
}
