using System.Security.Cryptography;
using System.Text;

namespace Raun.Reporting.Html;

/// <summary>The report page around its model. The page's Content-Security-Policy allows exactly one
/// script, by a hash computed here from the template, so editing the script cannot leave it stale.</summary>
internal static class HtmlReportTemplate
{
    private const string ResourceName = "Raun.Reporting.Html.report-template.html";
    private const string JsonToken = "/*__RAUN_REPORT_JSON__*/";
    private const string ScriptHashToken = "__RAUN_SCRIPT_SHA256__";
    private const string ScriptStart = "<script>";

    private static readonly Lazy<(byte[] BeforeModel, byte[] AfterModel)> Page = new(Load);

    public static ReadOnlyMemory<byte> BeforeModel => Page.Value.BeforeModel;
    public static ReadOnlyMemory<byte> AfterModel => Page.Value.AfterModel;

    private static (byte[] BeforeModel, byte[] AfterModel) Load()
    {
        using var stream = typeof(HtmlReportTemplate).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded report template '{ResourceName}' not found.");
        using var reader = new StreamReader(stream);
        // A browser turns CRLF into LF before it hashes a script, so hash and write LF.
        var html = reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
        var script = html.IndexOf(ScriptStart, StringComparison.Ordinal) + ScriptStart.Length;
        var code = html[script..html.IndexOf("</script>", script, StringComparison.Ordinal)];
        html = html.Replace(ScriptHashToken, Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(code))), StringComparison.Ordinal);
        var model = html.IndexOf(JsonToken, StringComparison.Ordinal);
        return (Encoding.UTF8.GetBytes(html[..model]), Encoding.UTF8.GetBytes(html[(model + JsonToken.Length)..]));
    }
}
