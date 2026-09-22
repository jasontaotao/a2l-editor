namespace A2lEditor.Core.IfData;

/// <summary>
/// 字段名 + 出问题的行 + 为什么读不下去。消费方（编辑器错误窗 / host 提示手填）要用。
/// spec §4.8：读不到就留空并指到行，绝不拿默认值凑。
/// </summary>
public sealed record XcpMissingField(string Field, int Line, string Reason);
