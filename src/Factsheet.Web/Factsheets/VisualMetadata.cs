using AngleSharp.Dom;
using AngleSharp.Html.Parser;

namespace Factsheet.Web.Factsheets;

public sealed record VisualNode(
    string Id,
    string Name,
    string Type,
    string? Binding,
    bool Editable,
    string? Text,
    IReadOnlyList<VisualNode> Children);

public static class VisualMetadata
{
    private static readonly HashSet<string> TextTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "h1", "h2", "h3", "h4", "h5", "h6", "p", "span", "strong", "small", "li", "td", "th", "a", "dt", "dd"
    };
    private static readonly HashSet<string> SectionTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "main", "section", "article", "aside", "header", "footer", "nav"
    };

    public static (string Html, IReadOnlyList<VisualNode> Tree) Annotate(string safeBody, DesignBindings bindings, ChartConfigDocument chartConfig)
    {
        var document = new HtmlParser().ParseDocument(safeBody);
        var charts = chartConfig.Charts?.Where(chart => chart is not null).ToDictionary(chart => chart!.Id!, chart => chart!, StringComparer.Ordinal)
            ?? new Dictionary<string, ChartDefinition>(StringComparer.Ordinal);
        var sources = bindings.Sources?.Where(source => source is not null).ToDictionary(source => source!.Name!, source => source!, StringComparer.Ordinal)
            ?? new Dictionary<string, DataSourceBinding>(StringComparer.Ordinal);
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        var tree = new List<VisualNode>();
        var index = 0;
        foreach (var child in document.Body!.Children)
            tree.Add(Visit(child, (++index).ToString(System.Globalization.CultureInfo.InvariantCulture), usedIds, charts, sources));
        return (document.Body.InnerHtml, tree);
    }

    private static VisualNode Visit(IElement element, string path, HashSet<string> usedIds,
        IReadOnlyDictionary<string, ChartDefinition> charts, IReadOnlyDictionary<string, DataSourceBinding> sources)
    {
        var sourceId = element.GetAttribute("data-fs-id");
        var explicitId = sourceId is not null && usedIds.Add(sourceId);
        var id = explicitId ? sourceId! : $"auto-{path.Replace('.', '-')}";
        if (!explicitId) usedIds.Add(id);
        element.SetAttribute("data-fs-id", id);
        var type = element.HasAttribute("data-chart") ? "chart"
            : element.LocalName is "table" or "thead" or "tbody" or "tr" ? "table"
            : SectionTags.Contains(element.LocalName) ? "section"
            : TextTags.Contains(element.LocalName) ? "text"
            : element.LocalName is "img" ? "image" : "block";
        var name = element.GetAttribute("data-fs-name");
        if (string.IsNullOrWhiteSpace(name))
            name = element.GetAttribute("data-chart") ?? element.LocalName;
        element.SetAttribute("data-fs-name", name);
        element.SetAttribute("data-fs-type", type);
        if (type == "chart" && charts.TryGetValue(element.GetAttribute("data-chart") ?? string.Empty, out var chart)
            && chart.Source is not null && sources.TryGetValue(chart.Source, out var source))
        {
            var binding = source.Alias;
            if (chart.Source == "financial.datasets") binding += $".datasets.{chart.DatasetCode}";
            if (!string.IsNullOrWhiteSpace(chart.DataPath)) binding += $".{chart.DataPath}";
            if (!string.IsNullOrWhiteSpace(binding)) element.SetAttribute("data-fs-binding", binding);
        }
        var children = new List<VisualNode>();
        var index = 0;
        foreach (var child in element.Children)
            children.Add(Visit(child, $"{path}.{++index}", usedIds, charts, sources));
        var text = type == "text" && children.Count == 0 ? element.TextContent.Trim() : null;
        if (text?.Length > 500) text = text[..500];
        return new VisualNode(id, name, type, element.GetAttribute("data-fs-binding"), explicitId, text, children);
    }
}
