using System.Text.RegularExpressions;

namespace Satsuma.Core;

/// <summary>Finds web links in text and names them ("Google Sheet", "github.com").</summary>
public static partial class Links
{
    [GeneratedRegex(@"(?:https?://|www\.)[^\s<>""'`]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRx();

    public static List<string> Find(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new();
        return UrlRx().Matches(text).Select(m => Tidy(m.Value)).Where(u => u.Length > 4).Distinct().ToList();
    }

    /// <summary>Drops punctuation that ends a sentence rather than the link, and a ")" that has no "(".</summary>
    static string Tidy(string url)
    {
        while (url.Length > 0)
        {
            char c = url[^1];
            if (".,;:!?]>".Contains(c)) url = url[..^1];
            else if (c == ')' && url.Count(ch => ch == ')') > url.Count(ch => ch == '(')) url = url[..^1];
            else break;
        }
        return url;
    }

    public static Uri? ToUri(string url)
    {
        if (url.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
        return Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u : null;
    }

    public static string Host(string url)
    {
        var host = ToUri(url)?.Host ?? url;
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    /// <summary>A short name for what the link points at.</summary>
    public static string Label(string url)
    {
        var u = ToUri(url);
        if (u == null) return url;
        string host = Host(url).ToLowerInvariant();
        string first = u.Segments.Length > 1 ? u.Segments[1].Trim('/').ToLowerInvariant() : "";
        if (host == "docs.google.com")
            return first switch
            {
                "spreadsheets" => "Google Sheet",
                "document" => "Google Doc",
                "presentation" => "Google Slides",
                "forms" => "Google Form",
                "drawings" => "Google Drawing",
                _ => "Google Docs link",
            };
        if (host == "drive.google.com") return "Google Drive file";
        if (host == "github.com" && u.Segments.Length > 2) return "GitHub " + u.Segments[1].Trim('/') + "/" + u.Segments[2].Trim('/');
        if (host is "youtube.com" or "youtu.be" or "m.youtube.com") return "YouTube video";
        if (host.EndsWith("notion.so") || host.EndsWith("notion.site")) return "Notion page";
        if (host.EndsWith("figma.com")) return "Figma file";
        return host;
    }

    /// <summary>The link without its scheme and query, for showing under a title.</summary>
    public static string Short(string url)
    {
        var u = ToUri(url);
        if (u == null) return url;
        return Host(url) + u.AbsolutePath.TrimEnd('/');
    }

    /// <summary>Opens http(s) links in the browser. Anything else is refused.</summary>
    public static bool Open(string url)
    {
        var u = ToUri(url);
        if (u == null) return false;
        Shell.Open(u.AbsoluteUri);
        return true;
    }
}
