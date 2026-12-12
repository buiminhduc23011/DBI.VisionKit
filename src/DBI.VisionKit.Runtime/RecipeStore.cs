using System.Text.Json;

namespace DBI.VisionKit.Runtime;

public sealed class RecipeStore
{
    public async Task<Recipe> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (!document.RootElement.TryGetProperty(nameof(Recipe.SchemaVersion), out var version) ||
            !version.TryGetInt32(out var number) || number != 1)
            throw new InvalidDataException("Unsupported recipe schema version.");
        var recipe = document.RootElement.Deserialize<Recipe>() ?? throw new InvalidDataException("Empty recipe.");
        if (recipe.Nodes is null || recipe.Links is null || recipe.Assets is null ||
            recipe.Assets.Any(asset => string.IsNullOrWhiteSpace(asset.Key) || asset.Value is null))
            throw new InvalidDataException("Invalid recipe or asset.");
        return recipe;
    }

    public Task SaveAsync(string path, Recipe recipe, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        if (recipe.SchemaVersion != 1) throw new InvalidDataException("Unsupported recipe schema version.");
        return WriteJsonAsync(path,recipe,cancellationToken);
    }

    public static async Task WriteJsonAsync<T>(string path, T value, CancellationToken cancellationToken = default)
    {
        var destination = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, value, cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
