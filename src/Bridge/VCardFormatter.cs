using System.Text;

namespace VioletToolBox.Bridge
{
    /// <summary>
    /// Minimal RFC 6350 vCard 3.0 formatter with proper value escaping for
    /// backslash, comma, semicolon, and line breaks.
    /// </summary>
    internal static class VCardFormatter
    {
        /// <summary>Escapes a vCard property value per RFC 6350 section 3.4.</summary>
        public static string EscapeValue(string? value)
        {
            if (string.IsNullOrEmpty(value)) return string.Empty;

            var sb = new StringBuilder(value.Length);
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case ',': sb.Append("\\,"); break;
                    case ';': sb.Append("\\;"); break;
                    case '\r': break;
                    case '\n': sb.Append("\\n"); break;
                    default: sb.Append(ch); break;
                }
            }

            return sb.ToString();
        }

        /// <summary>
        /// Parses one `content query` row projected as `display_name:data1`. The name field may
        /// contain commas, so the split boundary is the `data1=` column marker rather than the
        /// first comma. Returns empty strings when the row does not carry both columns.
        /// </summary>
        public static (string Name, string Phone) ParseContactsRow(string? line)
        {
            if (string.IsNullOrWhiteSpace(line)) return (string.Empty, string.Empty);

            const string nameKey = "display_name=";
            const string phoneKey = "data1=";
            var nameIdx = line.IndexOf(nameKey, StringComparison.Ordinal);
            var phoneIdx = line.IndexOf(phoneKey, StringComparison.Ordinal);
            if (nameIdx < 0 || phoneIdx < 0) return (string.Empty, string.Empty);

            var nameStart = nameIdx + nameKey.Length;
            var phoneStart = phoneIdx + phoneKey.Length;
            var nameEnd = Math.Min(phoneIdx, line.Length);
            var name = line.Substring(nameStart, nameEnd - nameStart).Trim().TrimEnd(',').Trim();
            var phone = line.Substring(phoneStart).Trim().TrimEnd(',').Trim();
            return (name, phone);
        }

        /// <summary>Builds a single valid vCard block for one contact.</summary>
        public static string FormatContact(string? name, string? phone, string? note = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("BEGIN:VCARD");
            sb.AppendLine("VERSION:3.0");
            sb.AppendLine($"FN:{EscapeValue(name)}");
            sb.AppendLine($"N:{EscapeValue(name)};;;;");
            if (!string.IsNullOrWhiteSpace(phone))
                sb.AppendLine($"TEL:{EscapeValue(phone)}");
            if (!string.IsNullOrWhiteSpace(note))
                sb.AppendLine($"NOTE:{EscapeValue(note)}");
            sb.AppendLine("END:VCARD");
            return sb.ToString();
        }
    }
}
