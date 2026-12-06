using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace YesAlready.Utils;

/// <summary>
/// 是/否規則「是條件式」的數字擷取與比較（純函式，不碰遊戲狀態）。
/// 數字一律從<b>確認框的文字</b>抽；範本有捕獲群組就取第一組，否則取整段比中的文字；
/// 抽不到數字＝條件不成立（這條規則不按，讓後面的規則接手）。
/// </summary>
internal static class ConditionalNumberRules
{
    /// <summary>從 <paramref name="dialogText"/> 抽出條件數字；範本無效、沒比中或比中的不是整數時回 <see langword="null"/>。</summary>
    /// <remarks>接受千分位逗號（範本寫成 <c>[\d,]+</c> 時「1,234」讀成 1234）。</remarks>
    public static int? Extract(Regex? template, string? dialogText)
    {
        if (template == null || string.IsNullOrEmpty(dialogText)) return null;

        var match = template.Match(dialogText);
        if (!match.Success) return null;

        var value = match.Groups.Count > 1 && match.Groups[1].Success ? match.Groups[1].Value : match.Value;
        return int.TryParse(value, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    public static bool Compare(int value, ComparisonType comparison, int threshold) => comparison switch
    {
        ComparisonType.LessThan => value < threshold,
        ComparisonType.GreaterThan => value > threshold,
        ComparisonType.LessThanOrEqual => value <= threshold,
        ComparisonType.GreaterThanOrEqual => value >= threshold,
        ComparisonType.Equal => value == threshold,
        _ => throw new ArgumentOutOfRangeException(nameof(comparison), comparison, null),
    };
}
