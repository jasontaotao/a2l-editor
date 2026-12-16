using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using A2lEditor.Core.Model;
using A2lEditor.Core.Parsing;
using A2lEditor.Core.Validation;

namespace A2lEditor.Core.Skeleton;

// ELF（.symtab + 可选 .debug_info/.debug_abbrev）→ A2L 骨架文档（spec §4.4 / §6 D1–D4）。
internal static class A2lFromElfService
{
    private const string DefaultCompuMethodName = "CM_DEFAULT";

    private const uint TagVariable = 0x34;
    private const uint AttrName = 0x03;
    private const uint FormString = 0x08;

    public static A2lDocument Generate(string elfPath, string? moduleName, string comment,
        bool symtabOnly, string? filter, string? addressRange)
    {
        // 先校验过滤参数，非法正则/区间在碰 ELF 之前就抛 ArgumentException（CLI exit 2）。
        var range = addressRange is null ? ((ulong Lo, ulong Hi)?)null : ParseAddressRange(addressRange);
        var nameFilter = filter is null ? null : new Regex(filter);
        var objects = new List<ElfObject>();
        foreach (var obj in ElfObjectCollector.Collect(elfPath))
        {
            if (nameFilter is not null && !nameFilter.IsMatch(obj.Name))
                continue;
            if (range is { } r && (obj.Address < r.Lo || obj.Address > r.Hi))
                continue;
            objects.Add(obj);
        }
        if (objects.Count == 0)
            throw new InvalidOperationException(
                $"No A2L-generatable objects in '{elfPath}' after filtering.");

        var measurements = new List<A2lMeasurement>();
        var characteristics = new List<A2lCharacteristic>();

        // symtabOnly=true 时不读 DWARF（也不调用 LoadDebugInfo）；无 .debug_info 自动退化。
        var info = symtabOnly ? null : ElfObjectCollector.LoadDebugInfo(elfPath);
        if (info is { Length: > 0 })
        {
            var abbrev = ElfObjectCollector.LoadDebugAbbrev(elfPath);
            var units = abbrev is { Length: > 0 }
                ? ElfDwarfReader.ReadDebugInfo(info, abbrev)
                : (IReadOnlyList<DwarfUnit>)Array.Empty<DwarfUnit>();
            var variables = MapDwarfVariables(units, info);
            foreach (var obj in objects)
            {
                if (variables.TryGetValue(obj.Name, out var target))
                {
                    // 传全部 unit：ref_addr 可跨 CU 指向另一 CU 的类型（真实 IAR ELF 实测）。
                    var resolved = DwarfTypeResolver.Resolve(units, target.Unit, target.Die, info);
                    // 指针（含经 typedef/const/volatile/数组透传的）首版不生成对象。
                    if (resolved.IsPointer)
                        continue;
                    if (resolved.ArrayLength is int length && length > 0)
                        measurements.Add(NewArrayMeasurement(obj, resolved.DataType, length));
                    else
                        characteristics.Add(NewScalarCharacteristic(obj, resolved.DataType));
                }
                else
                {
                    // 找不到对应变量 DIE：无类型证据，按 symtab-only 口径退化为 MEASUREMENT。
                    measurements.Add(NewSymtabMeasurement(obj));
                }
            }
        }
        else
        {
            foreach (var obj in objects)
                measurements.Add(NewSymtabMeasurement(obj));
        }

        if (measurements.Count == 0 && characteristics.Count == 0)
            throw new InvalidOperationException(
                $"No A2L-generatable objects in '{elfPath}' after filtering (all objects were pointers).");

        var compuMethods = new[]
        {
            new A2lCompuMethod(
                DefaultCompuMethodName, DefaultCompuMethodName, "LINEAR", "%.2", "",
                // 恒等线性换算 phys = raw（spec §4.4 / D2）：emit 为 COEFFS_LINEAR 1 0。
                new CoeffsLinearConversion(1.0, 0.0),
                new LineRange(0, 0)),
        };
        var recordLayouts = BuildRecordLayouts(measurements, characteristics);

        var defaultName = Path.GetFileNameWithoutExtension(elfPath);
        var name = string.IsNullOrEmpty(moduleName) ? defaultName : moduleName!;
        var module = new A2lModule(
            name, comment,
            measurements, characteristics,
            Array.Empty<A2lAxisPts>(),
            compuMethods, recordLayouts,
            Array.Empty<A2lGroup>(),
            null,
            Array.Empty<A2lAxisDescr>(),
            Array.Empty<A2lUserRights>(),
            Array.Empty<A2lVersionInfo>(),
            Array.Empty<A2lAxisPtsX>(),
            new LineRange(0, 0));

        var doc = new A2lDocument(
            A2lVersion.V1_31, name, name, $"Generated from ELF: {elfPath}",
            null, new[] { module }, "", 0);

        var errors = new A2lValidator().Validate(doc)
            .Where(e => e.Severity == ErrorSeverity.Error)
            .ToList();
        if (errors.Count > 0)
            throw new InvalidOperationException(
                "Generated A2L failed validation: " + string.Join("; ", errors.Select(e => e.Message)));
        return doc;
    }

    // 返回默认模式（symtabOnly=false）会退化为 symtab-only 的原因；DWARF 可正常读取时返回 null。
    // 与 Generate 的 DWARF 分支使用同一组判据：.debug_info / .debug_abbrev 缺失或为空即降级。
    public static string? GetDwarfFallbackReason(string elfPath)
    {
        var info = ElfObjectCollector.LoadDebugInfo(elfPath);
        if (info is not { Length: > 0 })
            return "no .debug_info";
        if (info.Length < 11)
            return "no usable .debug_info";
        if (ElfObjectCollector.LoadDebugAbbrev(elfPath) is not { Length: > 0 })
            return "no .debug_abbrev";
        return null;
    }

    // 默认模式是否会在生成时退化为 symtab-only（CLI 用它决定是否打印提示）。
    public static bool WillFallBack(string elfPath) => GetDwarfFallbackReason(elfPath) is not null;

    private static A2lMeasurement NewSymtabMeasurement(ElfObject obj) => new(
        obj.Name, "", DataTypeFromSize(obj.Size), DefaultCompuMethodName,
        "0", "0", "0", "0", obj.Address, new LineRange(0, 0),
        EcuAddressText: FormatAddress(obj.Address));

    private static A2lMeasurement NewArrayMeasurement(ElfObject obj, A2lDataType dataType, int length) => new(
        obj.Name, "", dataType, DefaultCompuMethodName,
        "0", "0", "0", "0", obj.Address, new LineRange(0, 0),
        EcuAddressText: FormatAddress(obj.Address),
        // A2lMeasurement 模型没有强类型 MatrixDim；真机 MEASUREMENT 里的 MATRIX_DIM 由
        // 解析器收入 BodyTail、Writer 原样 emit，这里沿用同一承载槽位（不改公开模型）。
        BodyTail: "MATRIX_DIM " + length);

    private static A2lCharacteristic NewScalarCharacteristic(ElfObject obj, A2lDataType dataType) => new(
        obj.Name, "", "VALUE", "Scalar_" + dataType, obj.Address,
        "0", "0", null, DefaultCompuMethodName, new LineRange(0, 0),
        EcuAddressText: FormatAddress(obj.Address));

    private static A2lDataType DataTypeFromSize(uint size) => size switch
    {
        1 => A2lDataType.UBYTE,
        2 => A2lDataType.UWORD,
        4 => A2lDataType.ULONG,
        _ => A2lDataType.SLONG,
    };

    private static string FormatAddress(ulong address) => "0x" + address.ToString("X");

    private static List<A2lRecordLayout> BuildRecordLayouts(
        IReadOnlyList<A2lMeasurement> measurements, IReadOnlyList<A2lCharacteristic> characteristics)
    {
        var layoutNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in measurements)
            layoutNames.Add("Scalar_" + m.DataType);
        foreach (var c in characteristics)
            layoutNames.Add(c.RecordLayout);

        var layouts = new List<A2lRecordLayout>();
        foreach (var layoutName in layoutNames.OrderBy(x => x, StringComparer.Ordinal))
        {
            var typeToken = layoutName.StartsWith("Scalar_", StringComparison.Ordinal)
                ? layoutName["Scalar_".Length..]
                : "UBYTE";
            layouts.Add(new A2lRecordLayout(
                layoutName,
                new[] { new RecordLayoutEntry("FNC_VALUES", 1, typeToken, "COLUMN_DIR", "DIRECT", null, null) },
                new LineRange(0, 0)));
        }
        return layouts;
    }

    // DWARF 变量 DIE 按名字建索引：symtab 提供地址/size，DWARF 只当类型字典。
    // 同名时取最浅层 DIE（局部变量深度更大，不覆盖全局/静态变量）。
    private static Dictionary<string, (DwarfUnit Unit, DwarfDie Die)> MapDwarfVariables(
        IReadOnlyList<DwarfUnit> units, byte[] info)
    {
        var map = new Dictionary<string, (DwarfUnit Unit, DwarfDie Die)>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            foreach (var die in unit.Dies)
            {
                if (die.Tag != TagVariable)
                    continue;
                var name = ReadDieName(die, info);
                if (string.IsNullOrEmpty(name))
                    continue;
                if (map.TryGetValue(name, out var existing) && existing.Die.Depth <= die.Depth)
                    continue;
                map[name] = (unit, die);
            }
        }
        return map;
    }

    // DW_AT_name 只认 DW_FORM_string(0x08)（Value = info 内绝对字节偏移）；strp 等首版退化。
    private static string? ReadDieName(DwarfDie die, byte[] info)
    {
        foreach (var (attr, form, value) in die.Attrs)
        {
            if (attr != AttrName)
                continue;
            if (form != FormString)
                return null;
            if (value < 0 || value >= info.Length)
                return null;
            var start = (int)value;
            var end = start;
            while (end < info.Length && info[end] != 0)
                end++;
            return end > start ? Encoding.UTF8.GetString(info, start, end - start) : null;
        }
        return null;
    }

    private static (ulong Lo, ulong Hi) ParseAddressRange(string addressRange)
    {
        var parts = addressRange.Split('-');
        if (parts.Length != 2)
            throw new ArgumentException(
                $"Invalid address range '{addressRange}': expected 'lo-hi' (decimal or 0x-prefixed hex).",
                nameof(addressRange));
        var lo = ParseBound(parts[0].Trim(), addressRange);
        var hi = ParseBound(parts[1].Trim(), addressRange);
        if (lo > hi)
            throw new ArgumentException(
                $"Invalid address range '{addressRange}': lower bound exceeds upper bound.",
                nameof(addressRange));
        return (lo, hi);
    }

    private static ulong ParseBound(string text, string addressRange)
    {
        ulong value;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (!ulong.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
                throw new ArgumentException(
                    $"Invalid address range '{addressRange}': '{text}' is not a valid hex address.",
                    nameof(addressRange));
            return value;
        }
        if (!ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
            throw new ArgumentException(
                $"Invalid address range '{addressRange}': '{text}' is not a valid decimal address.",
                nameof(addressRange));
        return value;
    }
}
