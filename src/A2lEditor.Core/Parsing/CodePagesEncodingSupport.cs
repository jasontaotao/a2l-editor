using System.Text;

namespace A2lEditor.Core.Parsing;

/// <summary>
/// v0.21 B5: 注册 CodePages 编码提供程序，使 GB18030/GBK 等 East-Asian
/// 编码在 .NET Core 上可解析（默认没有）。加载与写回两侧都需调用。
/// </summary>
internal static class CodePagesEncodingSupport
{
    private static bool _registered;

    internal static void EnsureRegistered()
    {
        if (_registered) return;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _registered = true;
    }
}
