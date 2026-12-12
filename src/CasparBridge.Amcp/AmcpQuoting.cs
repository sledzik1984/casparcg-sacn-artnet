using System.Text;

namespace CasparBridge.Amcp;

public static class AmcpQuoting
{
    /// <summary>Wraps a parameter in double quotes, escaping backslashes and quotes.</summary>
    public static string Quote(string value) =>
        "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    public static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0)
            return value;

        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length)
                i++;
            sb.Append(value[i]);
        }
        return sb.ToString();
    }
}
