using System;
using System.Text;

namespace RimWorldAutoTestHarness.Tools.DeveloperActions
{
    /// <summary>
    /// Decodes the ASCII-safe base64(UTF-8) transport form of developer-action
    /// path/label/category arguments supplied by existing test plans.
    /// </summary>
    internal static class DeveloperActionPathCodec
    {
        public static string DecodeBase64Utf8(string encoded)
        {
            if (string.IsNullOrWhiteSpace(encoded)) return null;
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(encoded);
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException(
                    "Developer action selector transport value is not valid base64: " + ex.Message);
            }

            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException ex)
            {
                throw new InvalidOperationException(
                    "Developer action selector transport value is not valid UTF-8: " + ex.Message);
            }
        }
    }
}
