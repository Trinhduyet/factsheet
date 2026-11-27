using Factsheet.Web.Factsheets;
using Xunit;

namespace Factsheet.Web.Tests;

public sealed class VisualDesignServiceTests
{
    private readonly VisualDesignService service = new(null!, null!);

    [Fact]
    [Trait("Category", "Mock")]
    public void Static_text_edit_updates_template_source_and_encodes_markup()
    {
        var design = Document("<main data-fs-id=\"root\"><h2 data-fs-id=\"heading\">Annual results</h2></main>");
        var updated = service.ApplyInMemory(design, new VisualEditRequest("revision", "heading", "set-text", Value: "Revenue < growth"));
        Assert.Contains("Revenue &lt; growth", updated.Template, StringComparison.Ordinal);
        Assert.DoesNotContain("Revenue < growth", updated.Template, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public void Dynamic_text_edit_fails_closed_for_ai_scoped_editing()
    {
        var design = Document("<main data-fs-id=\"root\"><h2 data-fs-id=\"heading\">{{ company.name }}</h2></main>");
        var error = Assert.Throws<VisualEditException>(() => service.ApplyInMemory(design, new VisualEditRequest("revision", "heading", "set-text", Value: "Static")));
        Assert.Contains("dynamic content", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("{{ company.name }}", design.Template, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Mock")]
    public void Style_edit_rejects_remote_resources_and_persists_safe_values()
    {
        var design = Document("<main data-fs-id=\"root\"></main>");
        var updated = service.ApplyInMemory(design, new VisualEditRequest("revision", "root", "set-style", "color", "#126579"));
        Assert.Contains("[data-fs-id=\"root\"]{color:#126579}", updated.Style, StringComparison.Ordinal);
        Assert.Throws<VisualEditException>(() => service.ApplyInMemory(updated, new VisualEditRequest("revision", "root", "set-style", "background-color", "url(https://example.invalid/a.png)")));
    }

    [Fact]
    [Trait("Category", "Mock")]
    public void Duplicate_creates_unique_source_ids_and_move_reorders_static_siblings()
    {
        var design = Document("<main data-fs-id=\"root\"><section data-fs-id=\"first\"><h2 data-fs-id=\"first-title\">First</h2></section><section data-fs-id=\"second\"><h2 data-fs-id=\"second-title\">Second</h2></section></main>");
        var duplicated = service.ApplyInMemory(design, new VisualEditRequest("revision", "first", "duplicate"));
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(duplicated.Template, "<section").Count);
        var ids = System.Text.RegularExpressions.Regex.Matches(duplicated.Template, "data-fs-id=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value).ToArray();
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());

        var reordered = service.ApplyInMemory(design, new VisualEditRequest("revision", "second", "move-up"));
        Assert.True(reordered.Template.IndexOf("data-fs-id=\"second\"", StringComparison.Ordinal)
            < reordered.Template.IndexOf("data-fs-id=\"first\"", StringComparison.Ordinal));
    }

    private static DesignDocument Document(string template) => new(template, string.Empty,
        "{\"sources\":[]}", "{\"charts\":[]}");
}
