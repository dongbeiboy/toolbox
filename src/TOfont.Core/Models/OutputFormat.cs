namespace TOfont.Core.Models;

/// <summary>
/// 输出格式配置
/// </summary>
public class OutputFormat
{
    public string Prefix { get; set; } = "unsigned char";
    public string Suffix { get; set; } = ";";
    public string Comment { get; set; } = "//";
    public bool UseHex { get; set; } = true;
    // 模板按字面量替换：{{data}} 替换后得到单层花括号 { ... }
    public string LineTemplate { get; set; } = "{prefix} {name}[] = {{data}}{suffix}";
    public int BytesPerLine { get; set; } = 16;
}
