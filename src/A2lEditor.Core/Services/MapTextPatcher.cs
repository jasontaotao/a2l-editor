using System.Text.RegularExpressions;
using A2lEditor.Core.Model;

namespace A2lEditor.Core.Services;

/// <summary>
/// S1-T25-fix3：MAP 地址应用的外科手术式文本补丁。
/// 背景（用户验收实踩）：ApplyAddresses 走语义 emit 时 Writer 会对全文件重排
/// （实测真机样本 34,748/35,844 行 diff，且 `ASAP2_VERSION 1 40` 被降级为 `1 31`）——
/// "改一个地址、整文件重写"直接违反 §4.8 保真。补丁思路：被编辑对象的 SourceText
/// 仍在原文件行位上，只需在对象 SourceLines 行区间内替换 ECU_ADDRESS token 行的
/// 地址字段，其余行逐字节不动。
/// 返回 null 表示任一更新无法安全落位（对象区间内找不到 ECU_ADDRESS 行），
/// 调用方应回退语义 emit 路径（绝不静默半途而废）。
/// </summary>
public static class MapTextPatcher
{
    // ECU_ADDRESS 行：行首缩进 + 关键字 + 地址 token + 行尾。地址 token 原样整体替换，
    // 不改写进制/大小写风格之外的内容（新地址统一 0x + 大写十六进制，与真机一致）。
    private static readonly Regex EcuAddressLine = new(
        @"^(\s*ECU_ADDRESS\s+)(\S+)(.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string? TryPatch(A2lDocument doc, IReadOnlyList<MapAddressUpdate>? updates)
    {
        if (updates is null || updates.Count == 0) return null;

        var lines = doc.RawText.Split('\n').ToList();

        // 按行号降序打补丁，避免前面的替换使后面的行号失效。
        foreach (var update in updates.OrderByDescending(u => u.SourceLines.Start))
        {
            bool patched = false;
            int start = Math.Max(0, update.SourceLines.Start - 1);
            int end = Math.Min(lines.Count - 1, update.SourceLines.End - 1);
            var replacement = "0x" + update.NewAddress.ToString("X");
            for (int i = start; i <= end; i++)
            {
                var m = EcuAddressLine.Match(lines[i]);
                if (!m.Success) continue;
                lines[i] = m.Groups[1].Value + replacement + m.Groups[3].Value;
                patched = true;
                break;
            }
            if (!patched) return null;   // 无法安全落位 → 整体回退，不做部分补丁
        }

        return string.Join('\n', lines);
    }
}
