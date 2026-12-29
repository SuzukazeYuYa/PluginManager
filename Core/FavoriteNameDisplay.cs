using System.Collections.Generic;
using System.Text;

namespace PluginManager.Core;

/// <summary>
/// 收藏夹条目的名称显示规则（纯逻辑，便于单元测试）：
/// 条目宽度固定为 8 个汉字宽；名称放不下时——英文名改用首字母缩写（如 AutoRetainer → AR、auto_retainer_plus → ARP），
/// 非英文（含中文等）由界面按宽度省略截断。
/// </summary>
public static class FavoriteNameDisplay
{
    /// <summary>收藏夹名称栏固定的全角汉字宽度（8 个汉字）。</summary>
    public const int MaxFullWidthCharacters = 8;

    /// <summary>是否英文名：非空且全部为 ASCII 字符（字母、数字、空格与常见标点）。</summary>
    public static bool IsEnglishName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        foreach (var ch in name)
        {
            if (ch > 0x7F)
                return false;
        }

        return true;
    }

    /// <summary>
    /// 英文名取首字母缩写：按非字母数字分隔成多个词时取每个词的首字母；
    /// 单个词（如驼峰命名 AutoRetainer）取其中的大写字母；都不足两个字母时退回单词首字母（大写）。
    /// 没有任何字母数字时原样返回。
    /// </summary>
    public static string AbbreviateEnglish(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;

        var words = new List<string>();
        var builder = new StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                builder.Append(ch);
            }
            else if (builder.Length > 0)
            {
                words.Add(builder.ToString());
                builder.Clear();
            }
        }

        if (builder.Length > 0)
            words.Add(builder.ToString());

        if (words.Count == 0)
            return name;

        if (words.Count >= 2)
        {
            var initials = new StringBuilder();
            foreach (var word in words)
                initials.Append(char.ToUpperInvariant(word[0]));
            return initials.ToString();
        }

        var single = words[0];
        var caps = new StringBuilder();
        foreach (var ch in single)
        {
            if (ch >= 'A' && ch <= 'Z')
                caps.Append(ch);
        }

        if (caps.Length >= 2)
            return caps.ToString();

        return single.Substring(0, 1).ToUpperInvariant();
    }
}
