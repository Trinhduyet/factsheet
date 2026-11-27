using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Net;

namespace Factsheet.Web.Factsheets;

public sealed record VisualEditRequest(string ExpectedRevision, string ElementId, string Action,
    string? Property = null, string? Value = null, string? TargetId = null);
public sealed record VisualStructure(string Revision, IReadOnlyList<VisualNode> Tree);
public sealed record VisualEditResult(string Revision, DesignDocument Design, IReadOnlyList<VisualNode> Tree);
public sealed record VisualElementContext(string Id, string Name, string Type, string? SectionName,
    string TemplateSnippet, string CssSelectors, string? BindingJson, string? ChartJson, string WorkspaceRevision);

public sealed class VisualRevisionConflictException() : Exception("The draft changed. Refresh the preview and try again.");
public sealed class VisualEditException(string message) : Exception(message);

public sealed class VisualDesignService(DesignService designs, FactsheetPageService pages)
{
    private static readonly Regex Identifier = new(@"\A[A-Za-z][A-Za-z0-9_-]{0,63}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Tag = new(@"<(?<closing>/)?(?<name>[A-Za-z][A-Za-z0-9-]*)(?<attributes>[^<>]*?)>", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);
    private static readonly Regex SourceId = new("""\bdata-fs-id\s*=\s*(?<quote>['"])(?<value>[A-Za-z][A-Za-z0-9_-]{0,63})\k<quote>""", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SourceName = new("""\bdata-fs-name\s*=\s*(?<quote>['"])(?<value>[^'"]*)\k<quote>""", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DataChart = new("""\bdata-chart\s*=\s*(?<quote>['"])(?<value>[A-Za-z][A-Za-z0-9_-]{0,63})\k<quote>""", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SourceBinding = new("""\bdata-fs-binding\s*=\s*(?<quote>['"])(?<value>[^'"]*)\k<quote>""", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase) { "br", "hr", "img", "meta", "link", "input", "source", "wbr" };
    private static readonly HashSet<string> StyleProperties = new(StringComparer.Ordinal)
    {
        "color", "background-color", "font-family", "font-size", "font-weight", "text-align", "line-height",
        "width", "max-width", "min-height", "height", "margin", "margin-top", "margin-bottom", "padding", "padding-top", "padding-bottom",
        "display", "grid-template-columns", "gap", "border", "border-radius"
    };

    public static string RevisionFor(DesignDocument design)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var part in new[] { design.Template, design.Style, design.Bindings, design.Charts })
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            hash.AppendData(BitConverter.GetBytes(bytes.Length));
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public async Task<VisualStructure> GetStructureAsync(string companyCode, CancellationToken cancellationToken)
    {
        var draft = await designs.GetDraftAsync(companyCode, cancellationToken);
        var rendered = await pages.RenderDocumentAsync(companyCode, draft, cancellationToken, Guid.Empty.ToString("D"));
        return new VisualStructure(RevisionFor(draft), rendered.Tree ?? []);
    }

    public async Task<VisualEditResult> ApplyEditAsync(string companyCode, VisualEditRequest request, CancellationToken cancellationToken)
    {
        var updated = await designs.MutateDraftAsync(companyCode, request.ExpectedRevision, current => ApplyInMemory(current, request), cancellationToken);
        var rendered = await pages.RenderDocumentAsync(companyCode, updated, cancellationToken, Guid.Empty.ToString("D"));
        return new VisualEditResult(RevisionFor(updated), updated, rendered.Tree ?? []);
    }

    public async Task<VisualElementContext> GetElementContextAsync(string companyCode, string elementId, string expectedRevision, CancellationToken cancellationToken)
    {
        var draft = await designs.GetDraftAsync(companyCode, cancellationToken);
        var revision = RevisionFor(draft);
        if (!StringComparer.Ordinal.Equals(revision, expectedRevision)) throw new VisualRevisionConflictException();
        var element = FindElement(draft.Template, elementId);
        var markup = draft.Template[element.Start..element.End];
        var chartId = DataChart.Match(element.OpenTag).Groups["value"].Value;
        string? chartJson = null;
        if (chartId.Length > 0)
        {
            var chart = JsonNode.Parse(draft.Charts)?["charts"]?.AsArray().FirstOrDefault(item => item?["id"]?.GetValue<string>() == chartId);
            chartJson = chart?.ToJsonString();
        }
        var binding = SourceBinding.Match(element.OpenTag).Groups["value"].Value;
        var section = element.Ancestors().FirstOrDefault(item => item.Name is "section" or "main" or "header" or "article");
        var sectionName = section is null ? null : SourceName.Match(section.OpenTag).Groups["value"].Value;
        if (string.IsNullOrWhiteSpace(sectionName)) sectionName = section?.Name;
        var cssSelector = $"[data-fs-id=\"{elementId}\"]";
        var relatedCss = string.Join("\n", Regex.Matches(draft.Style, @"[^{}]+\{[^{}]*\}")
            .Select(match => match.Value).Where(rule => rule.Contains(cssSelector, StringComparison.Ordinal)).Take(10));
        var name = SourceName.Match(element.OpenTag).Groups["value"].Value;
        if (string.IsNullOrWhiteSpace(name)) name = element.Name;
        return new VisualElementContext(elementId, name, chartId.Length > 0 ? "chart" : element.Name, sectionName,
            markup.Length > 12_000 ? markup[..12_000] : markup, relatedCss, binding.Length > 0 ? binding : null, chartJson, revision);
    }

    public DesignDocument ApplyInMemory(DesignDocument current, VisualEditRequest edit)
    {
        if (!Identifier.IsMatch(edit.ElementId)) throw new VisualEditException("Select an element with a valid data-fs-id before editing.");
        var element = FindElement(current.Template, edit.ElementId);
        var value = edit.Value ?? string.Empty;
        switch (edit.Action)
        {
            case "set-text":
                if (value.Length > 4_000 || value.Any(character => char.IsControl(character) && character is not '\n' and not '\r' and not '\t'))
                    throw new VisualEditException("Text is too long or contains control characters.");
                var interior = current.Template[element.OpenEnd..element.CloseStart];
                if (interior.Contains('<') || interior.Contains("{{", StringComparison.Ordinal) || element.OpenEnd == element.CloseStart)
                    throw new VisualEditException("This element has dynamic content or nested markup. Ask the AI agent to edit the selected element.");
                return current with { Template = Replace(current.Template, element.OpenEnd, element.CloseStart, WebUtility.HtmlEncode(value)) };
            case "rename":
                if (value.Length is < 1 or > 80 || value.Any(char.IsControl)) throw new VisualEditException("Section name must be 1 to 80 plain characters.");
                var name = SourceName.Match(element.OpenTag);
                var replacement = name.Success
                    ? Replace(element.OpenTag, name.Groups["value"].Index, name.Groups["value"].Index + name.Groups["value"].Length, WebUtility.HtmlEncode(value))
                    : element.OpenTag.Insert(element.OpenTag.Length - 1, $" data-fs-name=\"{WebUtility.HtmlEncode(value)}\"");
                return current with { Template = Replace(current.Template, element.Start, element.OpenEnd, replacement) };
            case "set-style":
                if (edit.Property is null || !StyleProperties.Contains(edit.Property) || !IsSafeCssValue(edit.Property, value))
                    throw new VisualEditException("This style property or value is not supported by direct editing. Ask the AI agent to edit the selected element.");
                return current with { Style = current.Style + $"\n[data-fs-id=\"{edit.ElementId}\"]{{{edit.Property}:{value}}}\n" };
            case "hide":
                return current with { Style = current.Style + $"\n[data-fs-id=\"{edit.ElementId}\"]{{display:none}}\n" };
            case "show":
                var hiddenRule = $"[data-fs-id=\"{edit.ElementId}\"]{{display:none}}";
                return current with { Style = current.Style.Replace(hiddenRule, string.Empty, StringComparison.Ordinal) };
            case "set-chart":
                return SetChart(current, element, edit.Property, value);
            case "delete":
                RequireStaticStructure(current.Template, element);
                return current with { Template = Replace(current.Template, element.Start, element.End, string.Empty) };
            case "duplicate":
                RequireStaticStructure(current.Template, element);
                if (DataChart.IsMatch(current.Template[element.Start..element.End]))
                    throw new VisualEditException("Chart sections need a new chart definition. Ask the AI agent to duplicate this section.");
                var copy = SourceId.Replace(current.Template[element.Start..element.End], match =>
                    match.Value.Replace(match.Groups["value"].Value, $"copy-{Guid.NewGuid():N}"[..37], StringComparison.Ordinal));
                return current with { Template = current.Template.Insert(element.End, copy) };
            case "move-up":
            case "move-down":
                RequireStaticStructure(current.Template, element);
                var siblings = element.Parent?.Children ?? throw new VisualEditException("The root element cannot be moved.");
                var index = siblings.IndexOf(element);
                var adjacent = edit.Action == "move-up" ? index - 1 : index + 1;
                if (adjacent < 0 || adjacent >= siblings.Count) throw new VisualEditException("There is no adjacent section to move to.");
                var neighbor = siblings[adjacent];
                RequireStaticStructure(current.Template, neighbor);
                if (edit.Action == "move-up")
                    return current with { Template = Replace(current.Template, neighbor.Start, element.End,
                        current.Template[element.Start..element.End] + current.Template[neighbor.End..element.Start] + current.Template[neighbor.Start..neighbor.End]) };
                return current with { Template = Replace(current.Template, element.Start, neighbor.End,
                    current.Template[neighbor.Start..neighbor.End] + current.Template[element.End..neighbor.Start] + current.Template[element.Start..element.End]) };
            case "add-section":
                var anchor = edit.TargetId is null ? element : FindElement(current.Template, edit.TargetId);
                if (anchor.Name is not ("section" or "article" or "main"))
                    throw new VisualEditException("Select a section to add a sibling section.");
                if (value.Length > 100 || value.Any(char.IsControl)) throw new VisualEditException("Section title is invalid.");
                var title = string.IsNullOrWhiteSpace(value) ? "New section" : value;
                var id = $"section-{Guid.NewGuid():N}";
                var addition = $"<section data-fs-id=\"{id}\" data-fs-name=\"{WebUtility.HtmlEncode(title)}\"><h2>{WebUtility.HtmlEncode(title)}</h2></section>";
                return current with { Template = current.Template.Insert(anchor.End, addition) };
            default:
                throw new VisualEditException("This direct edit is unsupported. Ask the AI agent to edit the selected element.");
        }
    }

    private static DesignDocument SetChart(DesignDocument design, SourceElement element, string? property, string value)
    {
        var chartId = DataChart.Match(element.OpenTag).Groups["value"].Value;
        if (chartId.Length == 0) throw new VisualEditException("The selected element is not a chart placeholder.");
        var root = JsonNode.Parse(design.Charts) ?? throw new VisualEditException("charts.json is invalid.");
        var chart = root["charts"]?.AsArray().FirstOrDefault(item => item?["id"]?.GetValue<string>() == chartId);
        if (chart is null) throw new VisualEditException("The selected chart has no matching charts.json definition.");
        if (property == "title" && value.Length is > 0 and <= 120) chart["title"] = value;
        else if (property == "type" && value is "line" or "area" or "column" or "bar" or "donut") chart["type"] = value;
        else if (property == "color" && Regex.IsMatch(value, @"\A#[0-9a-fA-F]{3,8}\z")) chart["series"]?.AsArray()[0]!["color"] = value;
        else throw new VisualEditException("Chart editing supports title, type, and first series color only.");
        return design with { Charts = root.ToJsonString(new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }) };
    }

    private static bool IsSafeCssValue(string property, string value)
    {
        if (value.Length is < 1 or > 120 || value.Any(character => char.IsControl(character) || character is ';' or '{' or '}' or '<' or '>' or '\\')) return false;
        if (value.Contains("url", StringComparison.OrdinalIgnoreCase) || value.Contains("expression", StringComparison.OrdinalIgnoreCase) || value.Contains("!important", StringComparison.OrdinalIgnoreCase)) return false;
        if (property is "color" or "background-color") return Regex.IsMatch(value, @"\A(?:#[0-9a-fA-F]{3,8}|transparent|inherit|currentColor)\z");
        if (property == "display") return value is "block" or "inline" or "inline-block" or "flex" or "grid" or "none";
        if (property == "text-align") return value is "left" or "right" or "center" or "justify";
        if (property == "font-weight") return Regex.IsMatch(value, @"\A(?:normal|bold|[1-9]00)\z");
        if (property == "font-family") return Regex.IsMatch(value, @"\A[A-Za-z0-9 ,'-]+\z");
        if (property == "grid-template-columns") return Regex.IsMatch(value, @"\A[A-Za-z0-9 .%(),_-]+\z") && !value.Contains("url", StringComparison.OrdinalIgnoreCase);
        return Regex.IsMatch(value, @"\A[A-Za-z0-9 .%(),/+-]+\z");
    }

    private static void RequireStaticStructure(string template, SourceElement element)
    {
        if (template[element.Start..element.End].Contains("{{", StringComparison.Ordinal))
            throw new VisualEditException("This section contains Scriban logic. Ask the AI agent to change its structure.");
    }

    private static string Replace(string input, int start, int end, string replacement) => input[..start] + replacement + input[end..];

    private static SourceElement FindElement(string template, string id)
    {
        if (!Identifier.IsMatch(id)) throw new VisualEditException("The selected element ID is invalid.");
        var elements = ParseElements(template);
        var matches = elements.Where(item => StringComparer.Ordinal.Equals(SourceId.Match(item.OpenTag).Groups["value"].Value, id)).ToArray();
        if (matches.Length != 1)
            throw new VisualEditException("This element cannot be mapped uniquely to template.scriban. Add a unique data-fs-id or ask the AI agent to edit it.");
        return matches[0];
    }

    private static List<SourceElement> ParseElements(string template)
    {
        var result = new List<SourceElement>();
        var stack = new Stack<SourceElement>();
        foreach (Match match in Tag.Matches(template))
        {
            var name = match.Groups["name"].Value.ToLowerInvariant();
            if (match.Groups["closing"].Success)
            {
                if (stack.Count == 0 || stack.Peek().Name != name) continue;
                var closed = stack.Pop();
                closed.CloseStart = match.Index;
                closed.End = match.Index + match.Length;
                continue;
            }
            var parent = stack.Count == 0 ? null : stack.Peek();
            var element = new SourceElement(match.Index, match.Index + match.Length, name, match.Value, parent);
            parent?.Children.Add(element);
            result.Add(element);
            if (!VoidTags.Contains(name) && !match.Value.EndsWith("/>", StringComparison.Ordinal)) stack.Push(element);
        }
        return result.Where(item => item.End > item.Start).ToList();
    }

    private sealed class SourceElement(int start, int openEnd, string name, string openTag, SourceElement? parent)
    {
        public int Start { get; } = start;
        public int OpenEnd { get; } = openEnd;
        public string Name { get; } = name;
        public string OpenTag { get; } = openTag;
        public SourceElement? Parent { get; } = parent;
        public List<SourceElement> Children { get; } = [];
        public int CloseStart { get; set; } = openEnd;
        public int End { get; set; }
        public IEnumerable<SourceElement> Ancestors()
        {
            for (var current = Parent; current is not null; current = current.Parent) yield return current;
        }
    }
}
