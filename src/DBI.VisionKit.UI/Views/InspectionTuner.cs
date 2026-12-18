using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;

namespace DBI.VisionKit.UI.Views;

internal record TeachingLabel(string Hash,string Group,string Label,bool Validation,double? Width);
internal record TeachingManifest(int Revision,TeachingLabel[] Labels,JsonObject Previous);
internal record TeachingFile(string Path,TeachingLabel Tag)
{
    internal static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}

internal record Reading(double? Score,string Decision,string? Reason = null,AreaSample? Sample = null,
    int Width = 0,int Height = 0,BlobImage? Mask = null,BlobImage? Aligned = null);
internal record TuneResult(JsonObject Settings,Reading[] Before,Reading[] After,string Description);

/// <summary>Runs only the selected tool and its dependencies on an isolated recipe.</summary>
internal sealed class InspectionTuner
{
    private readonly Recipe block;
    private readonly int index;
    private readonly RecipeNode tool;
    private readonly RecipeLink input;
    private readonly VisionRuntime runtime = new(ToolBlockCatalog.CreateRegistry());
    private readonly JsonObject original;
    internal bool Caliper => tool.TypeId == "dbi.caliper.center";
    internal bool Appearance => tool.TypeId == "dbi.appearance";
    internal bool Pattern => tool.TypeId == "dbi.locate";
    internal TeachingManifest? Manifest => original["Teaching"]?.Deserialize<TeachingManifest>();

    internal InspectionTuner(Recipe snapshot,string id)
    {
        block = JsonSerializer.Deserialize<Recipe>(JsonSerializer.Serialize(snapshot))!;
        index = block.Nodes.FindIndex(n => n.Id == id);
        tool = block.Nodes[index];
        input = block.Links.Single(l => l.ToNode == id && l.ToPort == "frame");
        original = JsonNode.Parse(tool.Parameters?.GetRawText() ?? "{}")!.AsObject();
        if (Pattern && block.Nodes.Single(n => n.Id == input.FromNode).TypeId != "dbi.frame")
            throw new InvalidDataException("Pattern tuning requires a direct image source.");
    }

    private static JsonObject Clean(JsonObject data)
    {
        var copy = data.DeepClone().AsObject();
        copy.Remove("Teaching");
        return copy;
    }

    internal static void CheckLabels(TeachingFile[] files,bool caliper,bool appearance = false)
    {
        if (files.Length == 0 || files.Any(f => f.Tag.Label is not ("OK" or "NG") ||
            string.IsNullOrWhiteSpace(f.Tag.Group))) throw new InvalidDataException("Assign a group to each labelled image.");
        if (files.GroupBy(f => f.Tag.Hash).Any(g => g.Count() > 1))
            throw new InvalidDataException("Duplicate image content. Keep one copy and ignore the others.");
        if (files.GroupBy(f => f.Tag.Group.Trim(),StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Select(f => f.Tag.Validation).Distinct().Count() > 1))
            throw new InvalidDataException("Keep each part or lot group entirely in training or validation.");
        var train = files.Where(f => !f.Tag.Validation).ToArray();
        if (appearance)
        {
            if (train.Length < 2 || train.Any(t => t.Tag.Label != "OK"))
                throw new InvalidDataException("Train with two or more OK images. Put all NG images in Check.");
        }
        else if (caliper)
        {
            if (train.Length < 2 || files.Any(f => f.Tag.Width is not > 0 || !double.IsFinite(f.Tag.Width.Value)))
                throw new InvalidDataException("Enter measured widths in frame pixels for all labelled images. Train on at least two.");
        }
        else if (train.Select(f => f.Tag.Label).Distinct().Count() < 2)
            throw new InvalidDataException("Label at least one training image OK and one NG.");
    }

    private IEnumerable<JsonObject> Candidates()
    {
        var settings = Clean(original);
        settings.Remove("AreaRule");
        if (Pattern) { yield return settings; yield break; }
        if (Caliper)
        {
            yield return settings;
            foreach (int contrast in new[] { 5, 20, 50 })
            foreach (int filter in new[] { 0, 2 })
            foreach (var (first,second) in new[] { (0,0), (1,2), (2,1) })
            {
                var candidate = settings.DeepClone().AsObject();
                candidate["UseProjection"] = true;
                candidate["MinimumContrast"] = contrast;
                candidate["FilterHalfSize"] = filter;
                candidate["FirstPolarity"] = first;
                candidate["SecondPolarity"] = second;
                yield return candidate;
            }
            yield break;
        }
        foreach (int polarity in new[] { 0, 1 })
        for (int i = 0; i <= 16; i++)
        {
            var candidate = settings.DeepClone().AsObject();
            candidate["ThresholdType"] = polarity;
            candidate["ThresholdValue"] = i == 0 ? 127 : i * 16 - 9;
            candidate["UseDynamicBlobThreshold"] = i == 0;
            candidate["UseRelativeBlobThreshold"] = false;
            candidate["UseSoftBlobThreshold"] = false;
            candidate["UseAdaptiveThreshold"] = false;
            candidate["BlobUnitWeightLevel"] = 0;
            yield return candidate;
        }
    }

    internal async Task<Reading> Read(TeachingFile file,JsonObject settings,CancellationToken token,bool mask = false)
    {
        token.ThrowIfCancellationRequested();
        var bytes = await File.ReadAllBytesAsync(file.Path,token);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != file.Tag.Hash)
            throw new InvalidDataException($"Image changed. Reopen teaching for {file.Path}.");
        using var pixels = Cv2.ImDecode(bytes,ImreadModes.AnyColor | ImreadModes.AnyDepth);
        if (pixels.Empty()) throw new InvalidDataException($"Cannot decode {file.Path}");
        using var frame = Frame.CopyOf(pixels,file.Path);
        if (Pattern)
        {
            var locator = settings.Deserialize<LocatorSettings>()!;
            try
            {
                var match = await CaliperInspection.MatchPatternAsync(frame,block.Assets[tool.Id + "/template.png"],locator,token);
                return new(match.Score,match.Score >= locator.Threshold ? "OK" : "NG");
            }
            catch (InvalidRegionException ex) { return new(null,"Review",ex.Message); }
        }

        var trial = new Recipe { RecipeId = block.RecipeId, Revision = block.Revision, Nodes = [..block.Nodes],
            Links = block.Links, Outputs = block.Outputs, Assets = block.Assets };
        trial.Nodes[index] = tool with { Parameters = JsonSerializer.SerializeToElement(settings) };
        using var run = await runtime.RunAsync(trial,frame,token);
        token.ThrowIfCancellationRequested();
        var node = run.Nodes[tool.Id];
        if (node.Status != NodeRunStatus.Completed)
            return new(null,"Review",run.Nodes.Values.FirstOrDefault(n => n.Status == NodeRunStatus.Faulted)?.Diagnostic ?? node.Diagnostic);
        if (Caliper)
        {
            var actual = ((Distance)node.Outputs["distance"]!).Value;
            return new(actual,"Measured",$"Error {actual - file.Tag.Width:+0.###;-0.###;0} px");
        }
        var source = (Frame)run.Nodes[input.FromNode].Outputs[input.FromPort]!;
        if (Appearance)
        {
            var aligned = (BlobImage)node.Outputs["aligned"]!;
            return new(node.Outputs.GetValueOrDefault("changedCells") as int?,
                settings["Model"] == null ? "Unjudged" : node.Outputs["verdict"]!.ToString()!,
                "Changed cells / 4096",Width:source.Width,Height:source.Height,
                Mask:node.Outputs.GetValueOrDefault("heatmap") as BlobImage,Aligned:aligned);
        }
        var sample = BlobAreaRule.Measure(source,settings.Deserialize<VisionParameters>()!,node.Outputs);
        string decision = node.Outputs.GetValueOrDefault("verdict") switch
        {
            Verdict.OK => "OK", Verdict.NG => "NG", Verdict.Undetermined => "Review", _ => "Unjudged"
        };
        return new(sample.Area,sample.Clipped ? "Review" : decision,
            sample.Clipped ? "Clipped region or component" : decision == "Review"
                ? $"Check lighting ({sample.Brightness:F1}), size and taught settings" : $"Mean light {sample.Brightness:F1}",sample,
            source.Width,source.Height,mask ? node.Outputs.GetValueOrDefault("blobImage") as BlobImage : null);
    }

    internal async Task<TuneResult> Tune(TeachingFile[] files,IProgress<string>? progress,CancellationToken token)
    {
        CheckLabels(files,Caliper,Appearance);
        var train = files.Where(f => !f.Tag.Validation).ToArray();
        var candidates = Appearance ? Array.Empty<JsonObject>() : Candidates().ToArray();
        double best = double.NegativeInfinity;
        JsonObject? winner = null;
        string description = "";
        string? issue = null;
        for (int i = 0; i < candidates.Length; i++)
        {
            var candidate = candidates[i];
            progress?.Report($"Testing setting {i+1} of {candidates.Length} on {train.Length} training images");
            var values = new List<Reading>();
            foreach (var file in train)
            {
                var reading = await Read(file,candidate,token);
                if (reading.Decision == "Review" || reading.Score is not double x || !double.IsFinite(x))
                {
                    issue = reading.Reason;
                    break;
                }
                values.Add(reading);
            }
            if (values.Count != train.Length) continue;
            if (Caliper)
            {
                var errors = values.Select((v,j) => Math.Abs(v.Score!.Value - train[j].Tag.Width!.Value)).ToArray();
                double rank = -errors.Max() - errors.Average() * 0.001;
                if (rank <= best) continue;
                best = rank;
                winner = candidate;
                var scan = candidate.Deserialize<ScanSettings>()!;
                description = $"Contrast {scan.MinimumContrast}, filter {scan.FilterHalfSize}, {scan.FirstPolarity} / {scan.SecondPolarity}. Max training error {errors.Max():F3} px. Limits unchanged.";
                continue;
            }

            double[] Scores(string label) => values.Where((_,j) => train[j].Tag.Label == label).Select(v => v.Score!.Value).ToArray();
            var ok = Scores("OK");
            var ng = Scores("NG");
            bool larger = ok.Min() > ng.Max();
            double low = larger ? ng.Max() : ok.Max(), high = larger ? ok.Min() : ng.Min();
            double gap = high - low;
            if (gap <= 0 || gap <= best) continue;
            double cutoff = (low + high) / 2;
            if (Pattern)
            {
                if (!larger || high <= 0 || cutoff >= high || cutoff > 1) continue;
                candidate["Threshold"] = Math.Max(double.Epsilon,cutoff);
                description = $"Match threshold {original["Threshold"]} → {candidate["Threshold"]}. Below threshold stops localization.";
            }
            else
            {
                if (values.Any(v => v.Width != values[0].Width || v.Height != values[0].Height)) continue;
                var light = values.Select(v => v.Sample!.Value.Brightness).ToArray();
                var rule = new BlobAreaRule(cutoff,larger,light.Min()-30,light.Max()+30,
                    values[0].Width,values[0].Height,ok.Contains(0))
                    { SettingsHash = BlobAreaRule.Fingerprint(candidate.Deserialize<VisionParameters>()!) };
                candidate["AreaRule"] = JsonSerializer.SerializeToNode(rule);
                var settings = candidate.Deserialize<VisionParameters>()!;
                var level = settings.UseDynamicBlobThreshold ? "Otsu" : settings.ThresholdValue.ToString();
                description = $"{(settings.ThresholdType == ThresholdTypes.Binary ? "Bright" : "Dark")} foreground, threshold {level}. OK when largest area {(larger ? ">" : "<")} {cutoff:F1} px². Light {rule.MinLight:F0}–{rule.MaxLight:F0}.";
            }
            best = gap;
            winner = candidate;
        }
        if (Appearance)
        {
            winner = Clean(original);
            winner.Remove("Model");
            var settings = winner.Deserialize<AppearanceSettings>()!;
            var patches = new List<byte[]>();
            Rect? region = null;
            foreach (var file in train)
            {
                progress?.Report($"Aligning OK image {patches.Count+1} of {train.Length}");
                var sample = await Read(file,winner,token);
                if (sample.Aligned == null) throw new InvalidDataException(sample.Reason ?? "Alignment failed.");
                var roi = settings.UseRoi ? settings.GetRoiRect() : new Rect(0,0,sample.Width,sample.Height);
                if (region != null && region != roi) throw new InvalidDataException("Training regions must match.");
                region = roi;
                patches.Add(sample.Aligned.Pixels);
            }
            winner["Model"] = JsonSerializer.SerializeToNode(AppearanceModel.Learn(patches,region!.Value,settings.RegionInFixture));
            description = $"Learned {patches.Count} OK patches. Reject at {settings.DefectCells} changed cells with intensity margin {settings.NoiseMargin}.";
        }
        if (winner == null) throw new InvalidDataException("No reliable separation or measurement. Check ROI, labels and examples. " + issue);

        progress?.Report("Replaying original and proposed settings on all labelled images");
        var before = new List<Reading>();
        var after = new List<Reading>();
        foreach (var file in files)
        {
            before.Add(await Read(file,original,token));
            after.Add(await Read(file,winner,token));
        }
        winner["Teaching"] = JsonSerializer.SerializeToNode(new TeachingManifest(block.Revision,
            files.Select(f => f.Tag).ToArray(),Clean(original)));
        return new(winner,before.ToArray(),after.ToArray(),description);
    }
}
