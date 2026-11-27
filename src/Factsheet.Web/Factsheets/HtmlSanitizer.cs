using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using System.Text.RegularExpressions;

namespace Factsheet.Web.Factsheets;

public sealed class HtmlSanitizer
{
    private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "article", "aside", "blockquote", "br", "caption", "code", "dd", "div", "dl", "dt", "em", "figcaption", "figure", "img",
        "footer", "h1", "h2", "h3", "h4", "h5", "header", "hr", "i", "li", "main", "nav", "ol", "p", "section", "small",
        "span", "strong", "sub", "sup", "table", "tbody", "td", "th", "thead", "tr", "ul"
    };

    private static readonly HashSet<string> DropSubtreeTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "iframe", "object", "embed", "form", "input", "button", "textarea", "select", "option", "svg", "math", "template", "link", "meta", "base"
    };

    private static readonly HashSet<string> AllowedAttributes = new(StringComparer.OrdinalIgnoreCase)
    {
        "alt", "class", "colspan", "height", "href", "id", "loading", "rel", "role", "rowspan", "scope", "src", "target", "title", "width"
    };
    private static readonly Regex EditorId = new(@"\A[A-Za-z][A-Za-z0-9_-]{0,63}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex BindingPath = new(@"\A[a-z][a-z0-9_]*(?:\.[A-Za-z0-9_-]+){0,8}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ImagePathPattern = new(
        @"\A/(?:[A-Za-z0-9_-][A-Za-z0-9._-]*/)*[A-Za-z0-9_-][A-Za-z0-9._-]*\.(?:png|jpe?g|webp|gif|avif|ico)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public string Sanitize(string html)
    {
        var document = new HtmlParser().ParseDocument(html);
        foreach (var element in document.Body!.QuerySelectorAll("*").ToArray())
        {
            if (DropSubtreeTags.Contains(element.LocalName))
            {
                element.Remove();
                continue;
            }

            if (!AllowedTags.Contains(element.LocalName))
            {
                element.ReplaceWith(element.ChildNodes.ToArray());
                continue;
            }

            foreach (var attribute in element.Attributes.ToArray())
            {
                var name = attribute.Name;
                var value = attribute.Value;
                var permitted = AllowedAttributes.Contains(name)
                    || name.StartsWith("aria-", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("data-chart", StringComparison.OrdinalIgnoreCase)
                    || name is "data-fs-id" or "data-fs-name" or "data-fs-type" or "data-fs-binding";

                if (!permitted || name.StartsWith("on", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("style", StringComparison.OrdinalIgnoreCase)
                    || name == "href" && (element.LocalName != "a" || !IsSafeLink(value))
                    || name == "src" && (element.LocalName != "img" || !ImagePathPattern.IsMatch(value))
                    || name == "target" && (element.LocalName != "a" || value.ToLowerInvariant() is not ("_blank" or "_self"))
                    || name == "data-fs-id" && !EditorId.IsMatch(value)
                    || name == "data-fs-name" && (value.Length is < 1 or > 80 || value.Any(char.IsControl))
                    || name == "data-fs-type" && (value.Length is < 1 or > 32 || !EditorId.IsMatch(value))
                    || name == "data-fs-binding" && !BindingPath.IsMatch(value)
                    || name == "id" && value == "factsheet-runtime-data")
                {
                    element.RemoveAttribute(name);
                }
            }

            if (element.GetAttribute("target")?.Equals("_blank", StringComparison.OrdinalIgnoreCase) == true)
            {
                element.SetAttribute("rel", "noopener noreferrer");
            }
        }

        return document.Body.InnerHtml;
    }

    private static bool IsSafeLink(string value)
    {
        if (value.Any(character => character == '\\' || char.IsControl(character))) return false;
        var trimmed = value.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal)) return false;
        if (trimmed.StartsWith("/", StringComparison.Ordinal) || trimmed.StartsWith('#') || trimmed.StartsWith("./", StringComparison.Ordinal) || trimmed.StartsWith("../", StringComparison.Ordinal)) return true;
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme is "https" or "http"
            && string.IsNullOrEmpty(uri.UserInfo);
    }
}
