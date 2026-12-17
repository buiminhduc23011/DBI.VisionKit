using System.IO;
using System.Text;
using DBI.VisionKit.UI.Views;
using DBI.VisionKit.Core;
using DBI.VisionKit.Runtime;
using Xunit;

namespace DBI.VisionKit.Studio.Tests;

public class WorkspaceRunHistoryTests
{
    [Fact]
    public void OperatorTotalsSeparateFaultsAndIncompleteCyclesFromVerdicts()
    {
        var totals = new WorkspaceCycleTotals();
        void Record(GraphRunStatus status, string result) =>
            totals.Add(new("", "", "Workspace", status.ToString(), result, "1", ""));
        Record(GraphRunStatus.Completed, "OK");
        Record(GraphRunStatus.Completed, "NG");
        Record(GraphRunStatus.Completed, "Undetermined");
        Record(GraphRunStatus.Cancelled, "Undetermined");
        Record(GraphRunStatus.Faulted, "Undetermined");
        Assert.Equal((1L,1L,1L,2L), (totals.Ok,totals.Ng,totals.Errors,totals.Other));
    }

    [Fact]
    public void ResultRequiresSuccessfulRunAndExplicitVerdicts()
    {
        Assert.Equal("Undetermined",WorkspaceRunHistory.Result(GraphRunStatus.Completed,[]));
        Assert.Equal("OK",WorkspaceRunHistory.Result(GraphRunStatus.Completed,[Verdict.OK,Verdict.OK]));
        Assert.Equal("NG",WorkspaceRunHistory.Result(GraphRunStatus.Completed,[Verdict.OK,Verdict.NG]));
        Assert.Equal("Undetermined",WorkspaceRunHistory.Result(GraphRunStatus.Completed,[Verdict.OK,Verdict.Undetermined]));
        Assert.Equal("Undetermined",WorkspaceRunHistory.Result(GraphRunStatus.Faulted,[Verdict.OK]));
        Assert.Equal("Undetermined",WorkspaceRunHistory.Result(GraphRunStatus.Cancelled,[Verdict.NG]));
        Assert.Equal("Undetermined",WorkspaceRunHistory.Result(GraphRunStatus.Completed,[Verdict.OK],false));
    }

    [Fact]
    public void CycleResultCombinesBlocksAndRejectsIncompleteCycles()
    {
        var preprocess = new WorkspaceBlockOutcome(GraphRunStatus.Completed,[],true);
        var pass = new WorkspaceBlockOutcome(GraphRunStatus.Completed,[Verdict.OK],true);
        var fail = new WorkspaceBlockOutcome(GraphRunStatus.Completed,[Verdict.NG],true);
        Assert.Equal("OK",WorkspaceRunHistory.CycleResult([preprocess,pass],2));
        Assert.Equal("NG",WorkspaceRunHistory.CycleResult([pass,fail],2));
        Assert.Equal("Undetermined",WorkspaceRunHistory.CycleResult([pass],2));
        Assert.Equal("Undetermined",WorkspaceRunHistory.CycleResult([pass,new(GraphRunStatus.Faulted,[],true)],2));
        Assert.Equal("Undetermined",WorkspaceRunHistory.CycleResult([pass,new(GraphRunStatus.Completed,[],false)],2));
        Assert.Equal("Undetermined",WorkspaceRunHistory.CycleResult([preprocess],1));
    }

    [Fact]
    public async Task ExportQuotesTextAndReplacesExistingFile()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName,"history.csv");
            await File.WriteAllTextAsync(path,"previous");
            await WorkspaceRunHistory.ExportCsv(path,[new("2026-01-01 12:00:00.123","1 / 2","Tool, A","Faulted","Undetermined","3.5","Lỗi \"camera\"\nsecond line")]);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal(new byte[] { 0xef,0xbb,0xbf },bytes[..3]);
            var content = Encoding.UTF8.GetString(bytes[3..]);
            Assert.Equal("Time,Run / cycle,ToolBlock,Status,Result,Milliseconds,Details\r\n" +
                "\"2026-01-01 12:00:00.123\",\"1 / 2\",\"Tool, A\",\"Faulted\",\"Undetermined\",\"3.5\",\"Lỗi \"\"camera\"\"\nsecond line\"\r\n",content);
            Assert.Single(Directory.GetFiles(folder.FullName));
        }
        finally { folder.Delete(true); }
    }
}
