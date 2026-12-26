using System.Globalization;

namespace Shone.Html5;

// Date-like control values are independent of the host time zone. Month counts
// start at 1970-01. ISO weeks start on Monday and use the year of Thursday.
internal static class HtmlInputValue
{
    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static readonly string[] Times = ["HH:mm", "HH:mm:ss", "HH:mm:ss.f", "HH:mm:ss.ff", "HH:mm:ss.fff"];

    internal static string Type(string? type) => type?.ToLowerInvariant() switch
    {
        "hidden" or "tel" or "search" or "url" or "email" or "password" or "date" or "month" or "week" or "time" or
        "datetime-local" or "number" or "range" or "color" or "checkbox" or "radio" or "file" or "submit" or "image" or
        "reset" or "button" => type.ToLowerInvariant(),
        _ => "text"
    };

    internal static double Number(string type, string text)
    {
        if (text.Length == 0) return double.NaN;
        if (type is "number" or "range")
        {
            if (text[0] == '+' || text[^1] == '.' || text.AsSpan().ContainsAnyExcept("0123456789-.eE+") ||
                text.Contains(".e", StringComparison.OrdinalIgnoreCase)) return double.NaN;
            return double.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                Culture, out double n) && double.IsFinite(n) ? n : double.NaN;
        }
        if (text.Length > 23) return double.NaN;
        DateTime date;
        switch (type)
        {
            case "month":
                if (!DateTime.TryParseExact(text, "yyyy-MM", Culture, DateTimeStyles.None, out date)) return double.NaN;
                return (date.Year - 1970) * 12 + date.Month - 1;
            case "week":
                if (text.Length != 8 || text[4] != '-' || text[5] != 'W' ||
                    !int.TryParse(text.AsSpan(0,4), NumberStyles.None, Culture, out var year) || year < 1 ||
                    !int.TryParse(text.AsSpan(6), NumberStyles.None, Culture, out var week) || week < 1 ||
                    week > ISOWeek.GetWeeksInYear(year)) return double.NaN;
                date = ISOWeek.ToDateTime(year, week, DayOfWeek.Monday);
                break;
            case "time":
                if (!TimeOnly.TryParseExact(text, Times, Culture, DateTimeStyles.None, out var time)) return double.NaN;
                return time.ToTimeSpan().TotalMilliseconds;
            case "datetime-local":
                if (text.Length < 16 || text[10] is not (' ' or 'T') ||
                    !DateTime.TryParseExact(text.AsSpan(0,10), "yyyy-MM-dd", Culture, DateTimeStyles.None, out date) ||
                    !TimeOnly.TryParseExact(text.AsSpan(11), Times, Culture, DateTimeStyles.None, out var local)) return double.NaN;
                date = date.Add(local.ToTimeSpan());
                break;
            case "date":
                if (!DateTime.TryParseExact(text, "yyyy-MM-dd", Culture, DateTimeStyles.None, out date)) return double.NaN;
                break;
            default: return double.NaN;
        }
        return (date - DateTime.UnixEpoch).TotalMilliseconds;
    }

    internal static string Format(string type, double value)
    {
        if (!double.IsFinite(value)) return "";
        if (type is "number" or "range") return value.ToString("R", Culture);
        if (type == "month")
            return value is >= -23628 and < 96360 ? DateTime.UnixEpoch.AddMonths((int)Math.Floor(value)).ToString("yyyy-MM", Culture) : "";
        if (value is < -62135596800000 or >= 253402300800000 || type == "time" && value is < 0 or >= 86400000) return "";
        var date = DateTime.UnixEpoch.AddTicks((long)Math.Floor(value) * TimeSpan.TicksPerMillisecond);
        return type switch
        {
            "date" => date.ToString("yyyy-MM-dd", Culture),
            "week" => string.Create(Culture, $"{ISOWeek.GetYear(date):0000}-W{ISOWeek.GetWeekOfYear(date):00}"),
            "time" => Clock(date),
            "datetime-local" => date.ToString("yyyy-MM-dd'T'", Culture) + Clock(date),
            _ => ""
        };
    }

    private static string Clock(DateTime date) => date.ToString(date.Millisecond != 0 ? "HH:mm:ss.FFF" :
        date.Second != 0 ? "HH:mm:ss" : "HH:mm", Culture);
}

internal sealed partial class DomTree
{
    internal string InputType(int id) => HtmlInputValue.Type(Attribute(id, "type"));

    // Edits can temporarily contain an incomplete exponent or a sign. Keep
    // that text for the editing client while exposing the HTML value to JS.
    internal string ScriptValue(int id)
    {
        string value = FormValue(id);
        if (Tag(id) == "input" && InputType(id) == "number" && double.IsNaN(HtmlInputValue.Number("number", value))) return "";
        return value;
    }

    internal string SanitizeInput(int id, string value)
    {
        string type = InputType(id);
        switch (type)
        {
            case "range":
                double Read(string? s, double fallback)
                {
                    var n = HtmlInputValue.Number("number", s ?? "");
                    return double.IsFinite(n) ? n : fallback;
                }
                double min = Read(Attribute(id, "min"), 0), max = Read(Attribute(id, "max"), 100);
                if (max <= min) return HtmlInputValue.Format("number", min);
                double number = Math.Clamp(Read(value, min / 2 + max / 2), min, max);
                string? stepText = Attribute(id, "step");
                if (!string.Equals(stepText, "any", StringComparison.OrdinalIgnoreCase))
                {
                    double step = Read(stepText, 1);
                    if (step <= 0) step = 1;
                    double origin = Read(Attribute(id, "min"), Read(Attribute(id, "value"), 0));
                    double low = Math.Ceiling((min - origin) / step - 1e-10);
                    double high = Math.Floor((max - origin) / step + 1e-10);
                    if (low <= high)
                    {
                        double ticks = Math.Clamp(Math.Floor((number - origin) / step + .5 + 1e-10), low, high);
                        double snapped = origin + ticks * step;
                        if (double.IsFinite(snapped)) number = Math.Clamp(snapped, min, max);
                    }
                }
                return number.ToString("G15", CultureInfo.InvariantCulture);
            case "date": case "month": case "time": case "week": case "number":
                return double.IsFinite(HtmlInputValue.Number(type, value)) ? value : "";
            case "datetime-local":
                return HtmlInputValue.Format(type, HtmlInputValue.Number(type, value));
            case "color":
                return value.Length == 7 && value[0] == '#' && !value.AsSpan(1).ContainsAnyExcept("0123456789abcdefABCDEF")
                    ? value.ToLowerInvariant() : "#000000";
            case "text": case "search": case "tel": case "password": case "url": case "email":
                value = value.Replace("\n", "").Replace("\r", "");
                if (type == "email" && Attribute(id, "multiple") != null)
                    return string.Join(',', value.Split(',').Select(static s => s.Trim(' ', '\t', '\f')));
                return type is "email" or "url" ? value.Trim(' ', '\t', '\f') : value;
            default: return value;
        }
    }
}
