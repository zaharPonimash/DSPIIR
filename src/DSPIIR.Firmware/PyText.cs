using System.Globalization;
using System.Text;
using DSPIIR.Core.Designs;

namespace DSPIIR.Firmware;

/// <summary>
/// Вывод чисел и JSON так же, как Python-версия (repr(float), json.dumps), чтобы файлы совпадали побайтно.
/// </summary>
internal static class PyText
{
    /// <summary>repr(float) Python 3: кратчайшая запись; от 1e-4 до 1e16 — с точкой, иначе «1e-05», «1.5e+16».</summary>
    public static string Repr(double v)
    {
        if (v == 0)
        {
            return double.IsNegative(v) ? "-0.0" : "0.0";
        }

        // Кратчайшие цифры, однозначно задающие число (как алгоритм repr Python)
        string shortest = v.ToString("R", CultureInfo.InvariantCulture);
        (string digits, int exp) = Digits(shortest);
        string sign = v < 0 ? "-" : string.Empty;
        if (exp >= -4 && exp < 16)
        {
            // Фиксированная запись: exp — показатель первой значащей цифры
            if (exp >= 0)
            {
                string intPart = digits.Length > exp + 1 ? digits[..(exp + 1)] : digits.PadRight(exp + 1, '0');
                string frac = digits.Length > exp + 1 ? digits[(exp + 1)..] : "0";
                return sign + intPart + "." + frac;
            }

            return sign + "0." + new string('0', -exp - 1) + digits;
        }

        string mant = digits.Length == 1 ? digits : digits[0] + "." + digits[1..];
        return sign + mant + "e" + (exp < 0 ? "-" : "+") + Math.Abs(exp).ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>Значащие цифры без ведущих и хвостовых нулей и десятичный показатель первой цифры.</summary>
    private static (string Digits, int Exp) Digits(string s)
    {
        s = s.TrimStart('-');
        int e = 0;
        int ei = s.IndexOfAny(['E', 'e']);
        if (ei >= 0)
        {
            e = int.Parse(s[(ei + 1)..], CultureInfo.InvariantCulture);
            s = s[..ei];
        }

        int dot = s.IndexOf('.');
        string intPart = dot >= 0 ? s[..dot] : s;
        string frac = dot >= 0 ? s[(dot + 1)..] : string.Empty;
        string all = intPart + frac;
        int pointPos = intPart.Length;   // запятая после pointPos цифр
        int lead = 0;
        while (lead < all.Length - 1 && all[lead] == '0')
        {
            lead++;
        }

        string digits = all[lead..].TrimEnd('0');
        if (digits.Length == 0)
        {
            digits = "0";
        }

        return (digits, pointPos - lead - 1 + e);
    }

    /// <summary>json.dumps({'blocks': ...}) Python с разделителями «, » и «: ».</summary>
    public static string DesignJson(FirmwareDesign d)
    {
        var sb = new StringBuilder("{\"blocks\": [");
        for (int i = 0; i < d.Blocks.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            FirmwareBlock b = d.Blocks[i];
            var fields = new List<string> { $"\"type\": \"{b.Type}\"" };
            switch (b.Type)
            {
                case "cic_dec":
                case "cic_int":
                    fields.Add($"\"R\": {b.R}");
                    fields.Add($"\"K\": {b.K}");
                    break;
                case "fir":
                    fields.Add($"\"P\": {b.P}");
                    fields.Add($"\"Q\": {b.Q}");
                    fields.Add($"\"h\": {Ints(b.H!)}");
                    break;
                case "farrow":
                    fields.Add($"\"p\": {b.Order}");
                    fields.Add($"\"nodes\": {Ints(b.Nodes!.Select(v => (long)v))}");
                    fields.Add($"\"C\": [{string.Join(", ", b.C!.Select(Ints))}]");
                    fields.Add($"\"inc\": {b.Inc}");
                    fields.Add($"\"hist\": {b.Hist}");
                    if (b.D2 != null)
                    {
                        fields.Add($"\"d2\": {b.D2}");
                    }

                    if (b.D3 != null)
                    {
                        fields.Add($"\"d3\": {b.D3}");
                    }

                    break;
            }

            sb.Append('{').Append(string.Join(", ", fields)).Append('}');
        }

        return sb.Append("]}").ToString();
    }

    private static string Ints(IEnumerable<long> v) => "[" + string.Join(", ", v.Select(x => x.ToString(CultureInfo.InvariantCulture))) + "]";

    /// <summary>str.format Python для шаблонов с полями {name} и {NAME} и экранированием {{ }}.</summary>
    public static string Format(string template, string name)
    {
        const string open = "\u0001", close = "\u0002";
        return template.Replace("{{", open).Replace("}}", close)
            .Replace("{name}", name).Replace("{NAME}", name.ToUpperInvariant())
            .Replace(open, "{").Replace(close, "}");
    }
}
