using System.Text;
using VioletToolBox.Bridge;
using WpfApp1;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class VCardFormatterTests
{
    [Theory]
    [InlineData("Doe, John", "Doe\\, John")]
    [InlineData("Part; Semicolon", "Part\\; Semicolon")]
    [InlineData("Back\\slash", "Back\\\\slash")]
    public void EscapeValue_EscapesSpecialCharacters(string input, string expected)
    {
        Assert.Equal(expected, VCardFormatter.EscapeValue(input));
    }

    [Fact]
    public void EscapeValue_EscapesLineBreak()
    {
        Assert.Equal("Line1\\nLine2", VCardFormatter.EscapeValue("Line1\nLine2"));
    }

    [Theory]
    [InlineData("Doe, John")]
    [InlineData("Part; Semicolon")]
    [InlineData("Back\\slash")]
    [InlineData("Line1\nLine2")]
    [InlineData("Plain Name")]
    public void EscapeValue_RoundTrips(string original)
    {
        var escaped = VCardFormatter.EscapeValue(original);
        Assert.Equal(original, Unescape(escaped));
    }

    [Fact]
    public void FormatContact_EmitsLegalProperties()
    {
        var vcard = VCardFormatter.FormatContact("Doe, John", "123-456-7890", "Note; comma");

        Assert.Contains("BEGIN:VCARD", vcard);
        Assert.Contains("VERSION:3.0", vcard);
        Assert.Contains("FN:Doe\\, John", vcard);
        Assert.Contains("TEL:123-456-7890", vcard);
        Assert.Contains("NOTE:Note\\; comma", vcard);
        Assert.Contains("END:VCARD", vcard);
    }

    private static string Unescape(string escaped)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < escaped.Length; i++)
        {
            if (escaped[i] != '\\' || i + 1 >= escaped.Length)
            {
                sb.Append(escaped[i]);
                continue;
            }

            var next = escaped[i + 1];
            switch (next)
            {
                case ',': sb.Append(','); break;
                case ';': sb.Append(';'); break;
                case '\\': sb.Append('\\'); break;
                case 'n': sb.Append('\n'); break;
                default: sb.Append(next); break;
            }

            i++;
        }

        return sb.ToString();
    }
}
