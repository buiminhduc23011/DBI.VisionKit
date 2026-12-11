using System.Text.Json;
using DBI.VisionKit.Core;

namespace DBI.VisionKit.Runtime;

public sealed record RoiIdRemap(int Index, int OldId, int NewId);
public sealed record LegacyImportResult(Recipe Recipe, IReadOnlyList<RoiIdRemap> RemappedIds);

public sealed class LegacyPresetImporter
{
    public async Task<LegacyImportResult> ImportAsync(string source, string destination, string typeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
        var destinationPath = Path.GetFullPath(destination);
        if (File.Exists(destinationPath)) throw new IOException("Import destination already exists.");
        await using var input = File.OpenRead(source);
        var parameters = await JsonSerializer.DeserializeAsync<VisionParameters>(input, cancellationToken: cancellationToken)
            ?? throw new InvalidDataException("Empty preset.");
        if (parameters.RoiRegions.Count == 0 && parameters.UseRoi)
            parameters.AddRoi(parameters.RoiX, parameters.RoiY, parameters.RoiWidth, parameters.RoiHeight);

        var used = new HashSet<int>(parameters.RoiRegions.Select(r => r.Id));
        var seen = new HashSet<int>();
        var remaps = new List<RoiIdRemap>();
        for (var i = 0; i < parameters.RoiRegions.Count; i++)
        {
            var roi = parameters.RoiRegions[i];
            if (seen.Add(roi.Id)) continue;
            var replacement = 1;
            while (used.Contains(replacement)) replacement = checked(replacement + 1);
            remaps.Add(new RoiIdRemap(i, roi.Id, replacement));
            roi.Id = replacement;
            used.Add(replacement);
            seen.Add(replacement);
        }
        var recipe = new Recipe { Nodes = { new RecipeNode("step-1", typeId) { Parameters = JsonSerializer.SerializeToElement(parameters) } } };
        var temp = Path.Combine(Path.GetDirectoryName(destinationPath)!, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.import");
        try
        {
            await new RecipeStore().SaveAsync(temp, recipe, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, destinationPath);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return new LegacyImportResult(recipe, remaps);
    }
}
