using System.Text.Json;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using OpenCvSharp;

if (args.Length != 2)
{
    Console.Error.WriteLine("Caliper <recipe.vision.json> <frame.png>");
    return 2;
}
try
{
    var recipe = await new RecipeStore().LoadAsync(args[0]);
    using var pixels = Cv2.ImRead(args[1]);
    using var frame = Frame.CopyOf(pixels,args[1]);
    using var result = await new CaliperInspection().RunAsync(recipe,frame);
    var fault = result.Nodes.FirstOrDefault(n => n.Value.Status == NodeRunStatus.Faulted);
    Console.WriteLine(JsonSerializer.Serialize(new {
        status = result.Status.ToString(),
        pose = result.Nodes["locate"].Outputs.GetValueOrDefault("pose"),
        distance = result.Nodes["measure"].Outputs.GetValueOrDefault("distance"),
        verdict = result.Nodes["judge"].Outputs.GetValueOrDefault("verdict")?.ToString() ?? "Undetermined",
        limits = CaliperInspection.Settings<Limits>(recipe.Nodes.Single(n => n.Id == "judge")),
        step = fault.Key, diagnostic = fault.Value?.Diagnostic
    }));
    return result.Status == GraphRunStatus.Completed ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}
