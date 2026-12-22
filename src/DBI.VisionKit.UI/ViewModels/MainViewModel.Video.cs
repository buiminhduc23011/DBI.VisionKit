using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using OpenCvSharp.WpfExtensions;
using System.Diagnostics;
using System.IO;

namespace DBI.VisionKit.UI.ViewModels;

public partial class MainViewModel
{
    private int _videoVersion;
    private string? _videoPath;
    private const string VideoHint = "Import a video to run the selected tool";
    [ObservableProperty] private string _videoName = VideoHint;
    [ObservableProperty] private string _videoProgress = "";

    private void ResetVideo()
    {
        _videoPath = null;
        CancelVideo();
    }

    private void CancelVideo()
    {
        ++_videoVersion;
        RunVideoCommand.Cancel();
        if (_videoPath == null) VideoName = VideoHint;
        VideoProgress = "";
        RunVideoCommand.NotifyCanExecuteChanged();
    }

    private static VideoCapture OpenVideo(string path)
    {
        var capture = new VideoCapture(path);
        if (capture.IsOpened()) return capture;
        capture.Dispose();
        throw new IOException("Cannot open video. Check the file and codec.");
    }

    private void ShowFrame(Mat frame,bool resetResults = true)
    {
        var bitmap = frame.ToBitmapSource();
        var replacement = frame.Clone();
        _sourceMat?.Dispose();
        _sourceMat = replacement;
        if (resetResults) ClearResult();
        OriginalImage = bitmap;
    }

    internal async Task ImportVideoAsync(string path)
    {
        ResetVideo();
        int version = _videoVersion;
        VideoName = "Opening video...";
        try
        {
            using var frame = new Mat();
            var count = await Task.Run(() =>
            {
                using var capture = OpenVideo(path);
                if (!capture.Read(frame) || frame.Empty()) throw new IOException("Cannot decode first frame.");
                return capture.FrameCount;
            });
            if (version != _videoVersion) return;
            ShowFrame(frame);
            VideoName = Path.GetFileName(path);
            VideoProgress = count > 0 ? $"{count} frames" : "Preview";
            StatusText = "Video ready. Select Run video to process all frames.";
            _videoPath = path;
            RunVideoCommand.NotifyCanExecuteChanged();
        }
        catch (Exception ex)
        {
            if (version != _videoVersion) return;
            ResetVideo();
            StatusText = ex.Message;
        }
    }

    private bool CanRunVideo() => _videoPath != null && SelectedTool != null;

    [RelayCommand(CanExecute = nameof(CanRunVideo), IncludeCancelCommand = true)]
    private async Task RunVideoAsync(CancellationToken token)
    {
        if (_videoPath is not string path) return;
        int version = _videoVersion;
        try
        {
            using var capture = await Task.Run(() => OpenVideo(path));
            using var frame = new Mat();
            int total = capture.FrameCount;
            int done = 0;
            var timer = Stopwatch.StartNew();
            while (!token.IsCancellationRequested && await Task.Run(() => capture.Read(frame)))
            {
                if (token.IsCancellationRequested || frame.Empty()) break;
                await ExecuteFrameAsync(frame,token);
                if (version != _videoVersion) return;
                if (token.IsCancellationRequested) break;
                done++;
                var position = total > 0 ? $"{done}/{total}" : done.ToString();
                VideoProgress = $"Frame {position}   {done / timer.Elapsed.TotalSeconds:F1} FPS";
            }
            if (version != _videoVersion) return;
            StatusText = token.IsCancellationRequested ? "Stopped. Run video restarts from frame 1."
                : done == 0 || done < total ? $"Video ended early after {done} frames."
                : $"Finished {done} frames. Select Run video to replay.";
        }
        catch (Exception ex)
        {
            if (version == _videoVersion) StatusText = ex.Message;
        }
    }
}
