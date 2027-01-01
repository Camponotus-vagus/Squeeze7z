using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;

namespace Squeeze7z;

public sealed record Update(string Version, string Notes, Uri Url, long Length, string Signature);

/// <summary>Reads the Sparkle feed and checks signatures. No network and no UI here.</summary>
public static partial class UpdateFeed
{
    public const string Project = "https://github.com/Camponotus-vagus/Squeeze7z";
    public const string FeedUrl = "https://raw.githubusercontent.com/Camponotus-vagus/Squeeze7z/main/appcast-windows.xml";
    /// <summary>The same Ed25519 key as SUPublicEDKey of the Mac app.</summary>
    public const string PublicKey = "ZH3hWymCV33kYDAZcNTlkdrX0qnzzQNPveJsOeZuvq8=";

    private static readonly XNamespace Sparkle = "http://www.andymatuschak.org/xml-namespaces/sparkle";

    /// <summary>The newest usable item above <paramref name="current"/>, or null.</summary>
    public static Update? Newest(string xml, string current)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        var options = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(xml.TrimStart('\uFEFF')), options);
        return XDocument.Load(reader).Descendants("item")
            .Select(Parse)
            .OfType<Update>()
            .Where(u => CompareVersions(u.Version, current) > 0)
            .Aggregate((Update?)null, (best, u) => best is null || CompareVersions(u.Version, best.Version) > 0 ? u : best);
    }

    private static Update? Parse(XElement item)
    {
        var version = (string?)item.Element(Sparkle + "shortVersionString") ?? (string?)item.Element(Sparkle + "version");
        var enclosure = item.Element("enclosure");
        version = version?.Trim();
        if (version is null || enclosure is null || !VersionPattern().IsMatch(version)) return null;
        var signature = (string?)enclosure.Attribute(Sparkle + "edSignature");
        if (signature is null || AllowedUrl((string?)enclosure.Attribute("url"), version) is not { } url) return null;
        if (!long.TryParse((string?)enclosure.Attribute("length"), NumberStyles.None, CultureInfo.InvariantCulture,
                out var length) || length <= 0) return null;
        return new Update(version, PlainText((string?)item.Element("description") ?? ""), url, length, signature.Trim());
    }

    /// <summary>Only the Setup of that version, from the releases of this project.</summary>
    public static Uri? AllowedUrl(string? text, string version) =>
        text is not null
        && Regex.IsMatch(text, $@"\A{Regex.Escape(Project)}/releases/download/[0-9A-Za-z._-]+/Squeeze7z-{Regex.Escape(version)}-Setup\.exe\z")
        && !text.Contains("/../") && !text.Contains("/./") && Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri : null;

    /// <summary>1.10.0 is above 1.9.0, and 1.0.0 above 1.0.0-beta.2.</summary>
    public static int CompareVersions(string a, string b)
    {
        var (x, y) = (a.Trim().Split('-', 2), b.Trim().Split('-', 2));
        var main = CompareParts(x[0], y[0], "0");
        if (main != 0) return main;
        if (x.Length != y.Length) return x.Length < y.Length ? 1 : -1;
        return x.Length == 1 ? 0 : CompareParts(x[1], y[1], "");
    }

    private static int CompareParts(string a, string b, string missing)
    {
        string[] x = a.Split('.'), y = b.Split('.');
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            string p = i < x.Length ? x[i] : missing, q = i < y.Length ? y[i] : missing;
            bool pn = long.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out var m);
            bool qn = long.TryParse(q, NumberStyles.None, CultureInfo.InvariantCulture, out var n);
            // Empty (missing) < number < word.
            var order = pn && qn ? m.CompareTo(n)
                : pn ? (q.Length == 0 ? 1 : -1)
                : qn ? (p.Length == 0 ? -1 : 1)
                : string.CompareOrdinal(p, q);
            if (order != 0) return order;
        }
        return 0;
    }

    /// <summary>True when the signature is a valid Ed25519 signature of the rest of the stream.</summary>
    public static bool Verify(Stream data, string signature, string publicKey = PublicKey)
    {
        try
        {
            var key = Convert.FromBase64String(publicKey);
            var bytes = Convert.FromBase64String(signature);
            if (key.Length != 32 || bytes.Length != 64) return false;
            var signer = new Ed25519Signer();
            signer.Init(false, new Ed25519PublicKeyParameters(key, 0));
            var buffer = new byte[1 << 20];
            int count;
            while ((count = data.Read(buffer, 0, buffer.Length)) > 0) signer.BlockUpdate(buffer, 0, count);
            return signer.VerifySignature(bytes);
        }
        catch (Exception e) when (e is FormatException or ArgumentException) { return false; }
    }

    /// <summary>The HTML of the release notes as plain text with bullets.</summary>
    public static string PlainText(string html)
    {
        var text = Regex.Replace(html, @"\s+", " ");
        text = Regex.Replace(text, @"<li\b[^>]*>", "\n• ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"<br\s*/?>|</(p|ul|ol|h\d|div)>", "\n", RegexOptions.IgnoreCase);
        text = WebUtility.HtmlDecode(Regex.Replace(text, "<[^>]*>", ""));
        return Regex.Replace(Regex.Replace(text, @" *\n *", "\n"), @"\n{3,}", "\n\n").Trim();
    }

    [GeneratedRegex(@"\A\d{1,6}(\.\d{1,6}){1,3}(-[0-9A-Za-z.]{1,40})?\z")]
    private static partial Regex VersionPattern();
}
