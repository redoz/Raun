using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Raun.Reporting.Html;

/// <summary>The report page around its model. Its script is kept in several files, which replace the
/// <c>/*__RAUN_SCRIPT__ name.js */</c> lines of the template. The page's Content-Security-Policy allows exactly one
/// script, by a hash computed here from the joined script, so editing the script cannot leave it stale.</summary>
internal static partial class HtmlReportTemplate
{
    private const string ResourcePrefix = "Raun.Reporting.Html.";
    private const string JsonToken = "/*__RAUN_REPORT_JSON__*/";
    private const string ScriptHashToken = "__RAUN_SCRIPT_SHA256__";
    private const string ScriptStart = "<script>";

    private static readonly Lazy<(byte[] BeforeModel, byte[] AfterModel)> Page = new(Load);

    public static ReadOnlyMemory<byte> BeforeModel => Page.Value.BeforeModel;
    public static ReadOnlyMemory<byte> AfterModel => Page.Value.AfterModel;

    private static (byte[] BeforeModel, byte[] AfterModel) Load()
    {
        var html = ScriptFileLine().Replace(Read("report-template.html"), line => Read("script." + line.Groups["name"].Value));
        var script = html.IndexOf(ScriptStart, StringComparison.Ordinal) + ScriptStart.Length;
        var code = html[script..html.IndexOf("</script>", script, StringComparison.Ordinal)];
        html = html.Replace(ScriptHashToken, Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(code))), StringComparison.Ordinal);
        var model = html.IndexOf(JsonToken, StringComparison.Ordinal);
        return (Encoding.UTF8.GetBytes(html[..model]), Encoding.UTF8.GetBytes(html[(model + JsonToken.Length)..]));
    }

    private static string Read(string name)
    {
        using var stream = typeof(HtmlReportTemplate).Assembly.GetManifestResourceStream(ResourcePrefix + name);
        if (stream is null)
        {
            throw new InvalidOperationException($"Embedded report file '{name}' not found.");
        }
        using var reader = new StreamReader(stream);
        // A browser turns CRLF into LF before it hashes a script, so hash and write LF.
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^ */\*__RAUN_SCRIPT__ (?<name>[\w-]+\.js) \*/\n", RegexOptions.Multiline | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ScriptFileLine();
}
