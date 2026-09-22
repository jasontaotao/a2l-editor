using System;

namespace A2lEditor.Core.Layout;

/// <summary>
/// S1-T21: 解码/编码失败（spec §4.8"绝不返回 0/假值"的异常化出口）。
/// Cause 用 §5.3-6 的包侧归因枚举，界面/记录文件直接落这个值。
/// </summary>
public sealed class DecodeException : Exception
{
    public DecodeException(MissingCause cause, string message) : base(message) => Cause = cause;

    public MissingCause Cause { get; }
}
