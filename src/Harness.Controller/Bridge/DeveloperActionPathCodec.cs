using System;
using System.Text;

namespace RimWorldAutoTestHarness.Controller.Bridge
{
    /// <summary>
    /// ASCII-safe transport encoding for developer-action path/label/category
    /// arguments. Runtime Agent 2.1.0 request handling hangs whenever a tool
    /// argument string contains non-ASCII characters (reproduced with stock
    /// bridge tools as well); results with non-ASCII content are unaffected.
    /// Arguments that contain non-ASCII characters are therefore transported as
    /// base64(UTF-8) and decoded inside the generic companion tools. This keeps
    /// the capability generic and never couples Harness to target-MOD content.
    /// </summary>
    internal static class DeveloperActionPathCodec
    {
        public static bool IsAscii(string value)
        {
            if (string.IsNullOrEmpty(value)) return true;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] > 0x7F) return false;
            }
            return true;
        }

        public static string Base64Utf8(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        }
    }
}
