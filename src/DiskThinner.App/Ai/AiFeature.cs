using DiskThinner.AI;
using DiskThinner.AI.Evidence;
using DiskThinner.Core;

// 只在 DiskThinnerAi=true 时编译（见 DiskThinner.App.csproj）。切掉 AI 时删除整个 Ai 文件夹。
namespace DiskThinner.App
{
    internal static partial class OptionalAi
    {
        static partial void CreateCore(ref IOptionalAi? ai) => ai = new Ai.AiFeature();
    }
}

namespace DiskThinner.App.Ai
{
    /// <summary>AI 模块在主程序里的实现：把界面接到 DiskThinner.AI 上。</summary>
    internal sealed class AiFeature : IOptionalAi
    {
        public IReadOnlyList<(string Label, string Text, string Hint)> SettingsRows => AiModule.SettingsRows();

        public AiPromptDialog CreatePromptDialog(AiPromptRequest request)
        {
            var dialog = new PromptDialog(request, Title(request), (r, ct) => Generate(r, ct));
            return new AiPromptDialog(dialog, dialog.Ready, () => dialog.Generated);
        }

        private static string Title(AiPromptRequest r)
        {
            var redactor = Redactor.ForSystem();
            if (r.Nodes.Count == 1)
            {
                return L.F("AI 分析提示词 · {0}", redactor.Text(r.Tree.GetPath(r.Nodes[0])));
            }

            var total = r.Nodes.Sum(n => r.Tree[n].AllocSize);
            return L.F("AI 分析提示词 · {0} 个未识别的位置（共 {1}）", r.Nodes.Count, ByteSize.Format(total));
        }

        /// <summary>在后台线程上收集证据、套模板（docs/phase3-design.md 4.3 节）。</summary>
        internal static PromptResult Generate(AiPromptRequest r, CancellationToken ct)
        {
            var single = r.Nodes.Count == 1;
            var sources = new EvidenceSources
            {
                Tree = r.Tree,
                Classification = r.Classification,
                Owners = r.Owners,
                Redactor = Redactor.ForSystem(),
                Budget = TimeSpan.FromSeconds(single ? 5 : 15),
                Monitor = r.Writes is null ? null : (path, isDir) => MonitorFactsFor(r.Writes, path, isDir),
                OpenBy = files => DiskThinner.Cleanup.RestartManager.WhoLocks(files).Select(h => h.Name).ToList(),
            };
            return single
                ? PromptBuilder.Build(EvidenceCollector.Collect(sources, r.Nodes[0], cancellationToken: ct))
                : PromptBuilder.Build(EvidenceCollector.CollectBatch(sources, r.Nodes, cancellationToken: ct));
        }

        /// <summary>和空间浏览详情里的 ETW 证据同样的文字：第一句写覆盖范围，其余是写入者。</summary>
        private static MonitorFacts? MonitorFactsFor(DiskThinner.Monitor.WriteIndex writes, string path, bool isDir)
        {
            var lines = Monitor.MonitorEvidence.For(writes, path, isDir);
            return lines.Count == 0 ? null : new MonitorFacts(lines[0], [.. lines.Skip(1)]);
        }
    }
}
