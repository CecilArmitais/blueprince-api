using System.Text;

namespace BluePrinceAPI.Catalogue
{
    /// <summary>
    /// String escaping for the generated catalogue files.
    ///
    /// Hand-rolled rather than pulled from a serializer, because these files are built by
    /// appending to a StringBuilder in a fixed shape - there is no object graph to
    /// serialise, and the only thing that genuinely needs care is escaping.
    /// </summary>
    internal static class Json
    {
        internal static string Str(string s)
        {
            if (s == null) return "null";
            var b = new StringBuilder(s.Length + 2);
            b.Append('"');
            foreach (var c in s)
            {
                if (c == '"') b.Append("\\\"");
                else if (c == '\\') b.Append("\\\\");
                else if (c == '\n') b.Append("\\n");
                else if (c == '\r') b.Append("\\r");
                else if (c == '\t') b.Append("\\t");
                else if (c < ' ') b.Append("\\u").Append(((int)c).ToString("x4"));
                else b.Append(c);
            }
            return b.Append('"').ToString();
        }
    }

    /// <summary>Where generated files live, and the one place that decides it.</summary>
    internal static class CatalogueIO
    {
        internal static string Directory()
        {
            return System.IO.Path.Combine(BepInEx.Paths.PluginPath, PluginInfo.Name);
        }
    }
}
