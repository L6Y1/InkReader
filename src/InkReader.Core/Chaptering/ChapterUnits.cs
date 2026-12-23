namespace InkReader.Core.Chaptering;

/// <summary>章节结构单位：章 / 回 / 节 / 话 / 篇 / 集是章节条目，卷 / 部是分组单位。</summary>
public enum ChapterUnit
{
    Zhang,
    Hui,
    Jie,
    Hua,
    Pian,
    Ji,
    Juan,
    Bu,
}

/// <summary>单位字符 ↔ ChapterUnit 的换算（目录规则捕获组 `unit` / `vol_unit` 解析使用）。</summary>
public static class ChapterUnits
{
    public static bool TryParse(char unit, out ChapterUnit result)
    {
        switch (unit)
        {
            case '章': result = ChapterUnit.Zhang; return true;
            case '回': result = ChapterUnit.Hui; return true;
            case '节': result = ChapterUnit.Jie; return true;
            case '话': result = ChapterUnit.Hua; return true;
            case '篇': result = ChapterUnit.Pian; return true;
            case '集': result = ChapterUnit.Ji; return true;
            case '卷': result = ChapterUnit.Juan; return true;
            case '部': result = ChapterUnit.Bu; return true;
            default: result = default; return false;
        }
    }

    public static bool IsVolume(ChapterUnit unit) => unit is ChapterUnit.Juan or ChapterUnit.Bu;
}
