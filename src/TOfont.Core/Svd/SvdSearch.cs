namespace TOfont.Core.Svd;

public enum SvdSearchKind
{
    Peripheral,
    Register,
    Field,
}

/// <summary>全局搜索命中项。</summary>
public sealed class SvdSearchResult
{
    public SvdSearchKind Kind { get; init; }
    public SvdPeripheral Peripheral { get; init; } = null!;
    public SvdRegister? Register { get; init; }
    public SvdField? Field { get; init; }
    public string Name { get; init; } = "";
    public string? Description { get; init; }
    public ulong? Address { get; init; }

    public string KindText => Kind switch
    {
        SvdSearchKind.Peripheral => "外设",
        SvdSearchKind.Register => "寄存器",
        _ => "位域",
    };
}

/// <summary>搜索结果集合（Items 可能被 limit 截断，TotalCount 为全部命中数）。</summary>
public sealed class SvdSearchResponse
{
    public string Query { get; init; } = "";
    public IReadOnlyList<SvdSearchResult> Items { get; init; } = [];
    public int TotalCount { get; init; }
    public int Limit { get; init; }

    public bool IsTruncated => TotalCount > Items.Count;
}

/// <summary>
/// 全局搜索：不区分大小写匹配外设/寄存器/位域的名称、描述与地址。
/// 地址同时匹配外设基址与寄存器绝对地址（0xXXXXXXXX 与 8 位十六进制形式）。
/// </summary>
public static class SvdSearch
{
    public const int DefaultLimit = 200;

    public static SvdSearchResponse Search(SvdDevice? device, string? query, int limit = DefaultLimit)
    {
        var q = query?.Trim() ?? "";
        if (device is null || q.Length == 0 || limit <= 0)
            return new SvdSearchResponse { Query = q, Items = [], TotalCount = 0, Limit = Math.Max(limit, 0) };

        var items = new List<SvdSearchResult>();
        var total = 0;

        void Add(SvdSearchResult result)
        {
            total++;
            if (items.Count < limit)
                items.Add(result);
        }

        foreach (var p in device.Peripherals)
        {
            if (Matches(p.Name, p.Description, p.BaseAddress, q))
            {
                Add(new SvdSearchResult
                {
                    Kind = SvdSearchKind.Peripheral,
                    Peripheral = p,
                    Name = p.Name,
                    Description = p.Description,
                    Address = p.BaseAddress,
                });
            }

            foreach (var reg in p.Registers)
            {
                var regAddress = reg.AbsoluteAddress;
                if (Matches(reg.Name, reg.Description, regAddress, q))
                {
                    Add(new SvdSearchResult
                    {
                        Kind = SvdSearchKind.Register,
                        Peripheral = p,
                        Register = reg,
                        Name = reg.Name,
                        Description = reg.Description,
                        Address = regAddress,
                    });
                }

                foreach (var field in reg.Fields)
                {
                    if (Matches(field.Name, field.Description, regAddress, q))
                    {
                        Add(new SvdSearchResult
                        {
                            Kind = SvdSearchKind.Field,
                            Peripheral = p,
                            Register = reg,
                            Field = field,
                            Name = field.Name,
                            Description = field.Description ?? field.Name,
                            Address = regAddress,
                        });
                    }
                }
            }
        }

        return new SvdSearchResponse
        {
            Query = q,
            Items = items,
            TotalCount = total,
            Limit = limit,
        };
    }

    private static bool Matches(string name, string? description, ulong address, string query)
    {
        if (name.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (!string.IsNullOrEmpty(description) &&
            description.Contains(query, StringComparison.OrdinalIgnoreCase)) return true;
        if (MatchesAddress(address, query)) return true;
        return false;
    }

    private static bool MatchesAddress(ulong address, string query)
    {
        // 仅当查询看起来像地址时匹配，避免普通文本误命中十六进制数字
        var q = query.Trim();
        var hasPrefix = q.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var hex = hasPrefix ? q[2..] : q;
        if (hex.Length == 0) return false;
        // 不带 0x 前缀时要求至少 4 位十六进制数字，避免把 "add" 之类的普通名称误当成地址片段
        if (!hasPrefix && hex.Length < 4) return false;
        foreach (var c in hex)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }

        var full8 = address.ToString("X8");
        var shortHex = address.ToString("X");
        var prefixed = "0x" + full8;
        return prefixed.Contains(q, StringComparison.OrdinalIgnoreCase)
            || full8.Contains(hex, StringComparison.OrdinalIgnoreCase)
            || shortHex.Contains(hex, StringComparison.OrdinalIgnoreCase);
    }
}
