using System.Globalization;
using System.Text;

namespace InkReader.Core.Chaptering;

/// <summary>
/// 章号数字解析：阿拉伯数字（含全角）、中文小写与大写数字、〇 / 两 / 廿 / 卅。
/// 解析失败返回 false（例如 第12.5章、第1-2章），调用方保留文本、编号置空。
/// </summary>
public static class ChapterNumerals
{
    public static bool TryParse(string? raw, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        // 归一化：全角数字转半角，同义汉字归一，廿 / 卅 展开
        var sb = new StringBuilder(raw.Length + 2);
        foreach (char c0 in raw.Trim())
        {
            char c = c0;
            if (c >= '０' && c <= '９') { sb.Append((char)('0' + (c - '０'))); continue; }
            if (c is >= '0' and <= '9') { sb.Append(c); continue; }
            switch (c)
            {
                case '〇':
                case '○':
                    sb.Append('零'); continue;
                case '两':
                case '兩':
                    sb.Append('二'); continue;
                case '廿':
                    sb.Append("二十"); continue;
                case '卅':
                    sb.Append("三十"); continue;
                case '萬': sb.Append('万'); continue;
                case '億': sb.Append('亿'); continue;
                case '拾': sb.Append('十'); continue;
                case '佰': sb.Append('百'); continue;
                case '仟': sb.Append('千'); continue;
                case '壹': sb.Append('一'); continue;
                case '贰': sb.Append('二'); continue;
                case '叁': sb.Append('三'); continue;
                case '肆': sb.Append('四'); continue;
                case '伍': sb.Append('五'); continue;
                case '陆': sb.Append('六'); continue;
                case '柒': sb.Append('七'); continue;
                case '捌': sb.Append('八'); continue;
                case '玖': sb.Append('九'); continue;
            }
            if (IsChineseDigit(c) || IsChineseUnit(c)) { sb.Append(c); continue; }
            return false;
        }

        string s = sb.ToString();
        if (s.Length == 0) return false;

        if (s.All(char.IsAsciiDigit))
            return int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value);

        bool hasUnit = false;
        foreach (char c in s)
            if (IsChineseUnit(c)) { hasUnit = true; break; }

        long result = 0;
        if (!hasUnit)
        {
            // 逐位法：一〇二 → 102，二〇二四 → 2024
            foreach (char c in s)
            {
                int digit = c is >= '0' and <= '9' ? c - '0' : ChineseDigit(c);
                if (digit < 0) return false;
                result = result * 10 + digit;
                if (result > int.MaxValue) return false;
            }
            value = (int)result;
            return true;
        }

        // 位值法：十、百、千逐级累加，万、亿进位
        long total = 0, section = 0, num = 0;
        bool sawAny = false;
        foreach (char c in s)
        {
            if (c is >= '0' and <= '9')
            {
                num = num * 10 + (c - '0');
                sawAny = true;
                continue;
            }
            int d = ChineseDigit(c);
            if (d >= 0) { num = d; sawAny = true; continue; }

            long unit = ChineseUnit(c);
            if (unit == 0) return false;
            sawAny = true;
            if (unit >= 10000)
            {
                total += (section + num) * unit;
                section = 0;
                num = 0;
            }
            else
            {
                section += (num == 0 ? 1 : num) * unit;
                num = 0;
            }
            if (total > int.MaxValue * 2L) return false;
        }

        result = total + section + num;
        if (!sawAny || result > int.MaxValue) return false;
        value = (int)result;
        return true;
    }

    private static bool IsChineseDigit(char c) => ChineseDigit(c) >= 0;

    private static int ChineseDigit(char c) => c switch
    {
        '零' => 0,
        '一' => 1,
        '二' => 2,
        '三' => 3,
        '四' => 4,
        '五' => 5,
        '六' => 6,
        '七' => 7,
        '八' => 8,
        '九' => 9,
        _ => -1,
    };

    private static bool IsChineseUnit(char c) => ChineseUnit(c) > 0;

    private static long ChineseUnit(char c) => c switch
    {
        '十' => 10,
        '百' => 100,
        '千' => 1000,
        '万' => 10000,
        '亿' => 100000000,
        _ => 0,
    };
}
