using System.Collections.Generic;
using System.Text;

namespace PluginManager.Core;

/// <summary>
/// 收藏夹 / 常驻条目的名称显示规则（纯逻辑，便于单元测试）：
/// 条目宽度固定为 8 个汉字宽；名称放不下时——英文名改用首字母缩写并以 "." 分隔
/// （如 AutoRetainer → A.R、auto_retainer_plus → A.R.P、RotationSolverReborn → R.S.R），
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
    /// 英文名缩写并用 "." 连接：按非字母数字分隔成词，并识别驼峰/连续大写缩写——
    /// 普通单词取首字母（Auto → A、Retainer → R、Dalamud → D），连续大写字母视为一个缩写词整体保留
    /// （EdgeTTS → E.TTS、EdgeTTS.Dalamud → E.TTS.D、HTTPRequest → HTTP.R）；
    /// 全小写单词取首字母大写（vnavmesh → V）。没有任何字母数字时原样返回。
    /// </summary>
    public static string AbbreviateEnglish(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;

        var tokens = new List<string>();
        var word = new StringBuilder();

        void FlushWord()
        {
            if (word.Length == 0)
                return;

            ExtractTokens(word.ToString(), tokens);
            word.Clear();
        }

        for (var index = 0; index < name.Length; index++)
        {
            var ch = name[index];

            // 英文所有格 "'s" / "’s" 不作为独立的词参与缩写（Rikuduo's Gadget → R.G，而不是 R.S.G）。
            if ((ch == '\'' || ch == '\u2019') && index + 1 < name.Length && (name[index + 1] == 's' || name[index + 1] == 'S'))
            {
                var afterPossessive = index + 2 >= name.Length ? (char)0 : name[index + 2];
                if (afterPossessive == 0 || !(afterPossessive >= 'a' && afterPossessive <= 'z'))
                {
                    FlushWord();
                    index++;
                    continue;
                }
            }

            if (char.IsAsciiLetterOrDigit(ch))
                word.Append(ch);
            else
                FlushWord();
        }

        FlushWord();

        if (tokens.Count == 0)
            return name;

        return string.Join(".", tokens);
    }

    /// <summary>
    /// 从一个英文单词中提取缩写片段：连续大写字母作为一个整体（如 TTS、HTTP），
    /// 普通首字母大写的单词只取首字母，全小写单词取首字母大写；数字不参与缩写。
    /// </summary>
    private static void ExtractTokens(string singleWord, List<string> tokens)
    {
        var index = 0;
        while (index < singleWord.Length)
        {
            var ch = singleWord[index];
            if (ch >= 'A' && ch <= 'Z')
            {
                var start = index;
                while (index < singleWord.Length && singleWord[index] >= 'A' && singleWord[index] <= 'Z')
                    index++;

                // 连续大写后面紧跟小写时，最后一个大写字母属于下一个驼峰词（HTTPRequest → HTTP + R）。
                if (index - start > 1 && index < singleWord.Length && singleWord[index] >= 'a' && singleWord[index] <= 'z')
                    index--;

                tokens.Add(singleWord.Substring(start, index - start));

                // 单个大写字母开头的普通单词：吃掉后面连续的小写字母（Edge → E）。
                if (index - start == 1)
                {
                    while (index < singleWord.Length && singleWord[index] >= 'a' && singleWord[index] <= 'z')
                        index++;
                }
            }
            else if (ch >= 'a' && ch <= 'z')
            {
                tokens.Add(char.ToUpperInvariant(ch).ToString());
                while (index < singleWord.Length && singleWord[index] >= 'a' && singleWord[index] <= 'z')
                    index++;
            }
            else
            {
                // 数字：跳过，不进入缩写。
                index++;
            }
        }
    }
}
