using System.Text;

namespace TOfont.Core.Serial;

/// <summary>
/// 简易终端仿真器 — 处理串口控制字符，把原始字节流变成"像终端"的文本：
///   - 0x08 退格：删除光标前一个字符（不跨行）
///   - 回车单独出现（无换行）：光标回到当前行首，后续文本按光标位置覆盖该行（U-Boot 倒计时等）
///   - ANSI 转义 \x1b[...：解析并忽略（清屏/擦除行/光标/颜色），不显示乱码
/// 光标、行状态与未完成的转义/CR 跨数据包保持。
///
/// 增量输出约定：
///   <see cref="Feed"/> 返回 true 表示本次发生"改写历史"（退格/回车覆盖/清屏/裁剪），
///   调用方必须用 <see cref="Text"/> 全量重设 UI；
///   返回 false 表示纯追加，调用方只需 <see cref="TakeAppend"/> 取新增部分追加，
///   避免高频数据流反复全量重设 TextBox。
/// </summary>
public sealed class TerminalEmulator
{
    private const int MaxChars = 50000;
    private readonly StringBuilder _sb = new();

    /// <summary>光标位置（下一个可打印字符写入/覆盖的下标）</summary>
    private int _cursor;

    /// <summary>ANSI 序列可能跨数据包，未完整时暂存</summary>
    private string _pendingEsc = "";

    /// <summary>包尾单独出现的 CR — 等下一包判断是 CRLF 还是单独回车</summary>
    private bool _pendingCr;

    /// <summary>上次已同步到 UI 的字符位置（增量追加的起点）</summary>
    private int _flushed;

    /// <summary>本次 Feed 是否发生改写（需要全量刷新）</summary>
    private bool _dirty;

    /// <summary>当前累积的完整终端文本（上限 50k 字符）。</summary>
    public string Text => _sb.ToString();

    /// <summary>当前光标位置（0 ~ Text.Length）</summary>
    public int Cursor => _cursor;

    public void Clear()
    {
        _sb.Clear();
        _cursor = 0;
        _pendingEsc = "";
        _pendingCr = false;
        _flushed = 0;
        _dirty = false;
    }

    /// <summary>
    /// 输入一段解码后的文本（可能含控制字符），更新内部状态。
    /// </summary>
    /// <returns>true=发生改写需全量刷新；false=纯追加，用 <see cref="TakeAppend"/> 取增量。</returns>
    public bool Feed(string input)
    {
        if (input.Length == 0) return false;

        _dirty = false;

        // 拼接上一个包残留的未完成转义序列
        var data = _pendingEsc + input;
        _pendingEsc = "";
        var i = 0;

        // 上一包以 CR 结尾：本包首字符是 LF 则视为 CRLF，否则执行单独回车
        if (_pendingCr)
        {
            _pendingCr = false;
            if (i < data.Length && data[i] == '\n')
            {
                AppendNewLine();
                i++;
            }
            else
            {
                MoveCursorToLineStart();
            }
        }

        while (i < data.Length)
        {
            var c = data[i];

            // ANSI 转义序列：ESC [ ... 终止字节（0x40~0x7E）
            if (c == '\x1b')
            {
                var j = i + 1;
                if (j >= data.Length) { _pendingEsc = data[i..]; break; }
                if (data[j] == '[')
                {
                    var k = j + 1;
                    while (k < data.Length && !(data[k] >= 0x40 && data[k] <= 0x7E))
                        k++;
                    if (k >= data.Length) { _pendingEsc = data[i..]; break; }
                    // 含终止字节的完整序列，如 "2J"、"K"
                    var seq = data[(i + 2)..(k + 1)];
                    if (seq is "2J" or "3J" or "1J")
                    {
                        // 清屏
                        _sb.Clear();
                        _cursor = 0;
                        _dirty = true;
                    }
                    else if (seq == "K")
                    {
                        // 消除光标到行尾
                        var end = _cursor;
                        while (end < _sb.Length && _sb[end] != '\n')
                            end++;
                        if (end > _cursor)
                        {
                            _sb.Remove(_cursor, end - _cursor);
                            _dirty = true;
                        }
                    }
                    // 其他（光标移动/颜色等）直接忽略
                    i = k + 1;
                }
                else
                {
                    // 非 CSI 的 ESC 序列，忽略
                    i = j + 1;
                }
                continue;
            }

            switch (c)
            {
                case '\r': // 回车：回当前行首；紧跟 LF 视为换行
                    i++;
                    if (i < data.Length)
                    {
                        if (data[i] == '\n')
                        {
                            AppendNewLine();
                            i++;
                        }
                        else
                        {
                            MoveCursorToLineStart();
                        }
                    }
                    else
                    {
                        _pendingCr = true;
                    }
                    break;

                case '\n': // 换行
                    AppendNewLine();
                    i++;
                    break;

                case '\b': // 退格：删光标前一个字符（不跨行）
                    Backspace();
                    i++;
                    break;

                case '\t':
                    WriteAtCursor(' ');
                    WriteAtCursor(' ');
                    WriteAtCursor(' ');
                    WriteAtCursor(' ');
                    i++;
                    break;

                default:
                    if (c >= 0x20 && c != 0x7F) // 可打印（DEL 忽略）
                        WriteAtCursor(c);
                    i++;
                    break;
            }
        }

        // 超过上限时裁剪（保留结尾，终端习惯保留最新）
        if (_sb.Length > MaxChars)
        {
            var remove = _sb.Length - MaxChars;
            _sb.Remove(0, remove);
            _cursor = Math.Max(0, _cursor - remove);
            var nl = _sb.ToString().IndexOf('\n');
            if (nl > 0)
            {
                _sb.Remove(0, nl + 1);
                _cursor = Math.Max(0, _cursor - (nl + 1));
            }
            _dirty = true;
        }

        if (_dirty)
        {
            _flushed = _sb.Length;
            _dirty = false;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 上次 <see cref="Feed"/> 返回 false 后，取本次纯追加的新增文本，并推进同步位置。
    /// </summary>
    public string TakeAppend()
    {
        if (_flushed >= _sb.Length) return "";
        var delta = _sb.ToString(_flushed, _sb.Length - _flushed);
        _flushed = _sb.Length;
        return delta;
    }

    /// <summary>把光标处写成字符：位于末尾则追加，否则覆盖已有字符</summary>
    private void WriteAtCursor(char c)
    {
        if (_cursor == _sb.Length)
        {
            _sb.Append(c);
            _cursor++;
            return;
        }
        _sb[_cursor] = c;
        _cursor++;
        _dirty = true;
    }

    private void Backspace()
    {
        if (_cursor <= 0) return;
        if (_sb[_cursor - 1] == '\n') return; // 行首退格不跨行
        _sb.Remove(_cursor - 1, 1);
        _cursor--;
        _dirty = true;
    }

    /// <summary>换行：光标移到末尾并追加 LF</summary>
    private void AppendNewLine()
    {
        _cursor = _sb.Length;
        _sb.Append('\n');
        _cursor++;
    }

    private void MoveCursorToLineStart()
    {
        var pos = _cursor;
        while (pos > 0 && _sb[pos - 1] != '\n')
            pos--;
        _cursor = pos;
    }
}
