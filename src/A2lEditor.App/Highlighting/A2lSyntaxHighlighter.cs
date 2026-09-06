using A2lEditor.Core.Highlighting;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;

namespace A2lEditor.App.Highlighting;

/// <summary>
/// v0.21 C2-4: 分类计算在后台线程执行（大文本的 Classify 是 O(N)，逐键同步执行会冻 UI）。
/// generation 守卫保证快速输入时只有最新一代结果落地；spans 更新后经 Dispatcher
/// 回到 UI 线程触发 TextView.Redraw()。
/// </summary>
public sealed class A2lSyntaxHighlighter : DocumentColorizingTransformer
{
    private IReadOnlyList<TokenSpan> _spans = Array.Empty<TokenSpan>();
    private int _generation;
    private Task _latestRefresh = Task.CompletedTask;
    private readonly object _landGate = new();   // 评审修复 I-1：check+write 原子化

    /// <summary>MainWindow 注入；新 spans 落地时用于触发重绘（可空——测试环境无需重绘）。</summary>
    internal TextView? AttachedTextView { get; set; }

    internal IReadOnlyList<TokenSpan> SpansForTests => _spans;

    internal Task LatestRefreshForTests => _latestRefresh;

    /// <summary>Schedule classification off the UI thread; returns immediately.</summary>
    public void Refresh(string text)
    {
        var gen = Interlocked.Increment(ref _generation);
        _latestRefresh = Task.Run(() => TokenClassifier.Classify(text))
            .ContinueWith(t =>
            {
                if (!t.IsCompletedSuccessfully) return;   // 故障：保留旧 spans（Classify 内部已 catch）。
                // generation 检查 + 赋值必须原子，否则旧代 continuation 可在两代间隙覆盖新代结果。
                lock (_landGate)
                {
                    if (Volatile.Read(ref _generation) == gen)
                    {
                        _spans = t.Result;
                        var tv = AttachedTextView;
                        tv?.Dispatcher.BeginInvoke(() => tv.Redraw());
                    }
                }
            }, TaskContinuationOptions.ExecuteSynchronously);
    }

    protected override void ColorizeLine(DocumentLine line)
    {
        if (_spans.Count == 0) return;

        int lineStart = line.Offset;
        int lineEnd = line.Offset + line.Length;

        // Binary search for first span with offset >= lineStart
        int lo = 0, hi = _spans.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (_spans[mid].StartOffset + _spans[mid].Length <= lineStart) lo = mid + 1;
            else hi = mid;
        }
        int idx = lo;

        // Iterate spans overlapping this line.
        while (idx < _spans.Count)
        {
            var span = _spans[idx];
            if (span.StartOffset >= lineEnd) break;
            int spanStart = Math.Max(span.StartOffset, lineStart);
            int spanEnd = Math.Min(span.StartOffset + span.Length, lineEnd);
            if (spanEnd > spanStart)
            {
                var brush = TokenCategoryToBrush.ForCategory(span.Category);
                ChangeLinePart(spanStart, spanEnd, visualLine =>
                {
                    visualLine.TextRunProperties.SetForegroundBrush(brush);
                });
            }
            idx++;
        }
    }
}
