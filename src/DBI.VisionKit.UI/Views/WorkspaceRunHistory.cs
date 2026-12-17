using System.IO;
using System.Text;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;

namespace DBI.VisionKit.UI.Views;

internal sealed record WorkspaceRunEntry(string Time,string Cycle,string Block,string Status,string Result,string Milliseconds,string Details);
internal sealed record WorkspaceBlockOutcome(GraphRunStatus Status,Verdict[] Verdicts,bool AllToolsEvaluated);

// Count workspace cycles independently of the bounded list of block and cycle records.
internal sealed class WorkspaceCycleTotals
{
    internal long Ok { get; private set; }
    internal long Ng { get; private set; }
    internal long Errors { get; private set; }
    internal long Other { get; private set; }

    internal void Add(WorkspaceRunEntry entry)
    {
        if (entry.Status == nameof(GraphRunStatus.Faulted)) Errors++;
        else if (entry.Status == nameof(GraphRunStatus.Completed) && entry.Result == "OK") Ok++;
        else if (entry.Status == nameof(GraphRunStatus.Completed) && entry.Result == "NG") Ng++;
        else Other++;
    }
}

internal static class WorkspaceRunHistory
{
    internal static string Result(GraphRunStatus status,IEnumerable<Verdict> verdicts,bool allToolsEvaluated = true)
    {
        if (status != GraphRunStatus.Completed || !allToolsEvaluated) return "Undetermined";
        var values = verdicts.ToArray();
        if (values.Contains(Verdict.NG)) return "NG";
        return values.Length > 0 && values.All(value => value == Verdict.OK) ? "OK" : "Undetermined";
    }

    internal static string CycleResult(IReadOnlyList<WorkspaceBlockOutcome> blocks,int expectedBlocks)
    {
        if (expectedBlocks <= 0 || blocks.Count != expectedBlocks || blocks.Any(block => block.Status != GraphRunStatus.Completed || !block.AllToolsEvaluated))
            return "Undetermined";
        return Result(GraphRunStatus.Completed,blocks.SelectMany(block => block.Verdicts));
    }

    internal static async Task ExportCsv(string path,IReadOnlyList<WorkspaceRunEntry> entries)
    {
        var destination = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Path.GetFileName(destination)}.{Guid.NewGuid():N}.tmp");
        static string Quote(string value) => "\"" + value.Replace("\"","\"\"") + "\"";
        try
        {
            await using (var stream = new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
            await using (var writer = new StreamWriter(stream,new UTF8Encoding(true)))
            {
                writer.NewLine = "\r\n";
                await writer.WriteLineAsync("Time,Run / cycle,ToolBlock,Status,Result,Milliseconds,Details");
                foreach (var row in entries)
                    await writer.WriteLineAsync(string.Join(",",new[] { row.Time,row.Cycle,row.Block,row.Status,row.Result,row.Milliseconds,row.Details }.Select(Quote)));
                await writer.FlushAsync();
                stream.Flush(true);
            }
            if (File.Exists(destination)) File.Replace(temporary,destination,null);
            else File.Move(temporary,destination);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
