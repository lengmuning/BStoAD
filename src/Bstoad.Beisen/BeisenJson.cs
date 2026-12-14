using System.Text.Json;

namespace Bstoad.Beisen;

internal static class BeisenJson
{
    /// <summary>
    /// 北森业务是否成功：HTTP 2xx 且响应信封 code 为 200（或没有 code 字段）。
    /// 北森参数 / 权限异常常返回 HTTP 200 + code "417"、data 为 null——不能当作「没有数据」，
    /// 否则全量会少拉人，离职差集把这些人当离职禁用。
    /// </summary>
    public static bool IsBusinessSuccess(int httpStatus, string body)
    {
        if (httpStatus < 200 || httpStatus >= 300) return false;
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return true;
            foreach (var key in new[] { "code", "Code" })
                if (root.TryGetProperty(key, out var code))
                    return code.ValueKind == JsonValueKind.Null || code.ToString() == "200";
            return true;
        }
        catch (JsonException)
        {
            return false; // 非 JSON：无法确认成功
        }
    }

    /// <summary>
    /// 每个分片 / 每一页都必须带有数据数组。data:[] 表示这段时间确实没有数据，正常；
    /// data:null、{}、没有 data 字段都不能当作「没有数据」：全量时某一个分片这样返回，
    /// 少掉的人数可能低于拉取量哨兵和差集熔断的阈值，那些人会被当成离职禁用。
    /// </summary>
    public static void EnsureDataArray(string api, string body)
    {
        bool ok;
        try
        {
            using var doc = JsonDocument.Parse(body);
            ok = LocateArray(doc.RootElement).ValueKind == JsonValueKind.Array || IsDeclaredEmpty(doc.RootElement);
        }
        catch (JsonException)
        {
            ok = false;
        }
        if (!ok)
            throw new InvalidOperationException($"{api} 响应缺少数据数组（data 为 null 或缺失），本轮中止以免少拉人：{Truncate(body, 800)}");
    }

    /// <summary>
    /// 北森明确声明「这段时间没有数据」：total 为 0 且 data 为 null 或缺失。
    /// 生产实测（2026-12-14）空时间分片的真实响应：
    /// {"scrollId":"","isLastData":true,"total":0,"data":null,"code":"200","message":null}。
    /// 只认 total=0 这个明确声明；没有 total、或 total&gt;0 却没有数据，仍按异常处理。
    /// </summary>
    private static bool IsDeclaredEmpty(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return false;
        foreach (var dataKey in new[] { "data", "Data" })
            if (root.TryGetProperty(dataKey, out var d) && d.ValueKind != JsonValueKind.Null)
                return false; // data 存在但既不是数组也不是 null（如对象）：不算声明为空
        foreach (var key in new[] { "total", "Total" })
            if (root.TryGetProperty(key, out var t))
                return t.ValueKind switch
                {
                    JsonValueKind.Number => t.TryGetInt64(out var n) && n == 0,
                    JsonValueKind.String => t.GetString()?.Trim() == "0",
                    _ => false,
                };
        return false;
    }

    /// <summary>不成功时抛异常（带 HTTP 状态与截断的响应），让本轮同步失败而不是带着残缺数据继续。</summary>
    public static void EnsureBusinessSuccess(string api, int httpStatus, string body)
    {
        if (!IsBusinessSuccess(httpStatus, body))
            throw new InvalidOperationException($"{api} HTTP {httpStatus}: {Truncate(body, 800)}");
    }

    /// <summary>定位响应里的数据数组（信封候选：data/Data/result/...）。</summary>
    public static JsonElement LocateArray(JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Array) return root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "data", "Data", "result", "Result", "items", "Items", "list", "List" })
                if (root.TryGetProperty(key, out var prop))
                {
                    if (prop.ValueKind == JsonValueKind.Array) return prop;
                    // 一层嵌套（如 data.items）
                    if (prop.ValueKind == JsonValueKind.Object)
                        foreach (var inner in new[] { "items", "Items", "list", "List", "data", "Data" })
                            if (prop.TryGetProperty(inner, out var ip) && ip.ValueKind == JsonValueKind.Array)
                                return ip;
                }
        }
        return default;
    }

    public static string? GetScrollId(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;
        foreach (var key in new[] { "scrollId", "ScrollId", "scroll_id", "ScrollID" })
            if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                return v.GetString();
        // 有些接口把 scrollId 放在 data 对象里
        foreach (var key in new[] { "data", "Data" })
            if (root.TryGetProperty(key, out var d) && d.ValueKind == JsonValueKind.Object)
                foreach (var inner in new[] { "scrollId", "ScrollId", "scroll_id" })
                    if (d.TryGetProperty(inner, out var v2) && v2.ValueKind == JsonValueKind.String)
                        return v2.GetString();
        return null;
    }

    public static string? GetStr(JsonElement el, params string[] keys)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var k in keys)
            if (el.TryGetProperty(k, out var v) && v.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                var s = v.ToString();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        return null;
    }

    public static int? GetInt(JsonElement el, params string[] keys)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var k in keys)
            if (el.TryGetProperty(k, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
                if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var m)) return m;
            }
        return null;
    }

    public static bool? GetBool(JsonElement el, params string[] keys)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var k in keys)
            if (el.TryGetProperty(k, out var v))
            {
                if (v.ValueKind == JsonValueKind.True) return true;
                if (v.ValueKind == JsonValueKind.False) return false;
            }
        return null;
    }

    /// <summary>北森租户按北京时间理解时间参数；格式可配（默认 ISO 的 T 分隔）。</summary>
    public static string FormatBeijing(DateTime utc, string format) =>
        utc.AddHours(8).ToString(format);

    /// <summary>把 [start, stop) 切成 ≤days 天的窗口（官方建议单窗 ≤90 天）。</summary>
    public static IEnumerable<(DateTime Start, DateTime Stop)> Chunk(DateTime start, DateTime stop, int days)
    {
        if (days <= 0) days = 90;
        var cur = start;
        while (cur < stop)
        {
            var end = cur.AddDays(days);
            if (end > stop) end = stop;
            yield return (cur, end);
            cur = end;
        }
    }

    public static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + $"...(共{s.Length}字符)";

    /// <summary>配置里的额外参数值：按 JSON 字面量解析（数组/数字/布尔），失败则按字符串发送。</summary>
    public static object? ParseConfigValue(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return raw;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return raw;
        }
    }
}
