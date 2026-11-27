using System.Diagnostics;
using System.Text.Json;
using Factsheet.Web.Companies;
using Factsheet.Web.Factsheets;
using Factsheet.Web.Storage;
using Xunit;
using Xunit.Abstractions;

namespace Factsheet.Web.Tests;

public sealed class WorkspaceCapacityTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Capacity")]
    public async Task Creates_and_reads_600_synthetic_workspaces_with_eight_workers()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var root = Directory.CreateTempSubdirectory("Factsheet-Capacity-");
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var storage = new LocalFileStorage(root.FullName);
            var companies = new CompanyService(storage);
            var content = new CompanyContentService(storage, companies);
            var workspaces = Enumerable.Range(1, 600).Select(index => $"SYNTH-{index:D3}").ToArray();
            var workers = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = timeout.Token };

            await Parallel.ForEachAsync(workspaces, workers, async (code, ct) =>
            {
                await companies.CreateAsync(new CompanyInput(code, "Synthetic workspace", null), ct);
                await content.SaveAsync(code, JsonSerializer.SerializeToElement(new { workspace = code, synthetic = true }), ct);
            });

            // Read through fresh service instances to exercise persisted workspace files.
            var reopenedStorage = new LocalFileStorage(root.FullName);
            var reopenedCompanies = new CompanyService(reopenedStorage);
            var reopenedContent = new CompanyContentService(reopenedStorage, reopenedCompanies);
            var list = await reopenedCompanies.ListAsync(timeout.Token);
            Assert.Equal(workspaces, list.Select(company => company.CompanyCode));
            await Parallel.ForEachAsync(workspaces, workers, async (code, ct) =>
            {
                var document = await reopenedContent.GetAsync(code, ct);
                Assert.Equal(code, document.GetProperty("workspace").GetString());
                Assert.True(document.GetProperty("synthetic").GetBoolean());
            });
            await Assert.ThrowsAsync<CompanyConflictException>(() => reopenedCompanies.CreateAsync(
                new CompanyInput("SYNTH-601", "Beyond supported capacity", null), timeout.Token));

            output.WriteLine($"Verified 600 isolated workspaces using eight workers in {stopwatch.Elapsed.TotalSeconds:F2} s.");
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
