using System;

namespace PluginManager.Core;

/// <summary>
/// 快捷操作页情景模式按钮的名称显示规则（纯逻辑，便于单元测试）：
/// 按钮统一按 6 个汉字宽排版；名称不超过 6 个字符完整显示，超过 6 个字符只显示前 4 个字符加 "..."。
/// </summary>
public static class ScenarioNameDisplay
{
    /// <summary>统一宽度基准：6 个汉字宽（满 6 个字符时完整显示）。</summary>
    public const int MaxCharacters = 6;

    /// <summary>超过上限时保留的字符数（其余以 "..." 代替）。</summary>
    public const int KeepCharacters = 4;

    public const string Ellipsis = "...";

    /// <summary>把情景名称格式化为按钮显示文本：≤6 个字符原样返回；&gt;6 个字符返回前 4 个字符 + "..."。</summary>
    public static string Format(string? name)
    {
        var text = name ?? string.Empty;
        if (text.Length <= MaxCharacters)
            return text;

        return text.Substring(0, Math.Min(KeepCharacters, text.Length)) + Ellipsis;
    }
}
