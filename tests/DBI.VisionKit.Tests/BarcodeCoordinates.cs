using DBI.VisionKit.Core;
using DBI.VisionKit.Tools.Barcode;
using DBI.VisionKit.Runtime;
using OpenCvSharp;
using Xunit;
using ZXing;

namespace DBI.VisionKit.Tests;

public class BarcodeCoordinates
{
    [Fact]
    public void RoiResultUsesImageCoordinates()
    {
        using var image = CodeImage();

        var tool = new BarcodeTool();
        var fullParameters = new VisionParameters { ThresholdValue = 0 };
        var roiParameters = new VisionParameters { ThresholdValue = 0 };
        roiParameters.SetRoi(new Rect(50, 30, 200, 190));
        var full = tool.Execute(image, fullParameters);
        var cropped = tool.Execute(image, roiParameters);
        using var fullImage = full.ProcessedImage;
        using var croppedImage = cropped.ProcessedImage;
        Assert.True(full.Success, full.ErrorMessage);
        Assert.True(cropped.Success, cropped.ErrorMessage);
        Assert.Equal("VisionKit-123", cropped.BarcodeValue);
        Assert.NotNull(full.MatchLocation);
        Assert.Equal(full.MatchLocation, cropped.MatchLocation);
    }

    [Fact]
    public async Task ToolBlockPublishesBarcodeFormatAndLocation()
    {
        using var image = CodeImage();
        using var frame = Frame.CopyOf(image,"test");
        var parameters = new VisionParameters { ThresholdValue = 0 };
        parameters.SetRoi(new Rect(50,30,200,190));
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("reader","dbi.barcode")
                { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(parameters) } },
            Links = { new("image","frame","reader","frame") },
            Outputs = { new("code","reader","text"), new("format","reader","format"), new("location","reader","location"), new("locationPx","reader","locationPx"), new("boxes","reader","boxes") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal("VisionKit-123",result.Outputs["code"]);
        Assert.Equal("QR_CODE",result.Outputs["format"]);
        var point = Assert.IsType<Point>(result.Outputs["location"]);
        Assert.Equal(point,result.Outputs["locationPx"]);
        Assert.InRange(point.X,80,200);
        Assert.InRange(point.Y,60,180);
        var corners = Assert.Single(Assert.IsType<Point[][]>(result.Outputs["boxes"]));
        Assert.Equal(4,corners.Length);
        Assert.All(corners,corner =>
        {
            Assert.InRange(corner.X,80,200);
            Assert.InRange(corner.Y,60,180);
        });
        Assert.Equal(point,new Point((corners[0].X + corners[2].X) / 2,(corners[0].Y + corners[2].Y) / 2));
    }

    [Fact]
    public async Task BarcodeTextCanBeComparedInToolBlock()
    {
        using var image = CodeImage();
        using var frame = Frame.CopyOf(image,"test");
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("reader","dbi.barcode")
                { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(new VisionParameters { ThresholdValue = 0 }) },
                new RecipeNode("compare","dbi.compare.text")
                { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(new TextCompareSettings("VISIONKIT-123",true)) } },
            Links = { new("image","frame","reader","frame"), new("reader","text","compare","value") },
            Outputs = { new("verdict","compare","verdict") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal(Verdict.OK,result.Outputs["verdict"]);
    }

    [Fact]
    public async Task ToolBlockPublishesOcrConfidence()
    {
        using var image = new Mat(120, 450, MatType.CV_8UC1, Scalar.White);
        Cv2.PutText(image, "VISION 123", new Point(15,85), HersheyFonts.HersheySimplex, 2, Scalar.Black, 3);
        using var frame = Frame.CopyOf(image,"test");
        var data = Path.GetFullPath("../../../../../src/DBI.VisionKit.UI/tessdata",AppContext.BaseDirectory);
        var parameters = new VisionParameters { TessdataPath = data, Language = "eng" };
        parameters.SetRoi(new Rect(8,20,425,90));
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("reader","dbi.ocr")
                { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(parameters) } },
            Links = { new("image","frame","reader","frame") },
            Outputs = { new("text","reader","text"), new("confidence","reader","confidence") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Contains("VISION",Assert.IsType<string>(result.Outputs["text"]));
        Assert.InRange(Assert.IsType<double>(result.Outputs["confidence"]),0,1);
        var words = Assert.IsType<Point[][]>(result.Nodes["reader"].Outputs["boxes"]);
        Assert.NotEmpty(words);
        Assert.All(words,word =>
        {
            Assert.Equal(4,word.Length);
            Assert.InRange(word[0].Y,36,48);
            Assert.InRange(word[2].Y,81,93);
            Assert.True(word[2].X > word[0].X);
        });
    }

    [Fact]
    public void BarcodeAdaptiveThresholdHandlesLightCodeOnDarkBackground()
    {
        using var image = CodeImage();
        using var inverted = new Mat();
        Cv2.BitwiseNot(image,inverted);
        var parameters = new VisionParameters { ThresholdValue = 0, UseAdaptiveThreshold = true, ThresholdType = ThresholdTypes.BinaryInv, BlurKernelSize = 1 };
        var result = new BarcodeTool().Execute(inverted,parameters);
        using var processed = result.ProcessedImage;
        Assert.True(result.Success,result.ErrorMessage);
        Assert.Equal("VisionKit-123",result.BarcodeValue);
    }

    [Fact]
    public async Task BarcodeReadsFixtureRegionAfterRotationAndTranslation()
    {
        using var original = CodeImage();
        using var rotated = new Mat();
        using var transform = Mat.FromArray(new double[,] { { 0,-1,250 }, { 1,0,20 } });
        Cv2.WarpAffine(original,rotated,transform,new Size(320,320),InterpolationFlags.Nearest,BorderTypes.Constant,Scalar.White);
        var pose = new Pose2D(250,20,90);
        using var frame = Frame.CopyOf(rotated,"rotated",pose);
        var parameters = new ReaderSettings { ThresholdValue = 0, RegionInFixture = true };
        parameters.SetRoi(new Rect(50,30,200,190));
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("reader","dbi.barcode")
                { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(parameters) } },
            Links = { new("image","frame","reader","frame") },
            Outputs = { new("text","reader","text"), new("location","reader","location") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Equal("VisionKit-123",result.Outputs["text"]);
        var point = Assert.IsType<Point>(result.Outputs["location"]);
        Assert.InRange(point.X,70,190);
        Assert.InRange(point.Y,100,220);
        var corners = Assert.Single(Assert.IsType<Point[][]>(result.Nodes["reader"].Outputs["boxes"]));
        Assert.True(corners[0].X == corners[1].X && corners[0].Y < corners[1].Y);
        Assert.True(corners[1].X > corners[2].X && corners[1].Y == corners[2].Y);
        Assert.InRange(Math.Abs(point.X-(corners[0].X + corners[2].X)/2),0,1);
        Assert.InRange(Math.Abs(point.Y-(corners[0].Y + corners[2].Y)/2),0,1);
    }

    [Fact]
    public async Task OcrReadsFixtureRegionAfterRotation()
    {
        using var original = new Mat(120,450,MatType.CV_8UC1,Scalar.White);
        Cv2.PutText(original,"VISION 123",new Point(15,85),HersheyFonts.HersheySimplex,2,Scalar.Black,3);
        using var rotated = new Mat();
        using var transform = Mat.FromArray(new double[,] { { 0,-1,130 }, { 1,0,10 } });
        Cv2.WarpAffine(original,rotated,transform,new Size(180,500),InterpolationFlags.Nearest,BorderTypes.Constant,Scalar.White);
        using var frame = Frame.CopyOf(rotated,"rotated",new Pose2D(130,10,90));
        var settings = new ReaderSettings { RegionInFixture = true, Language = "eng",
            TessdataPath = Path.GetFullPath("../../../../../src/DBI.VisionKit.UI/tessdata",AppContext.BaseDirectory) };
        settings.SetRoi(new Rect(0,0,450,120));
        var recipe = new Recipe
        {
            Nodes = { new("image","dbi.frame"), new RecipeNode("reader","dbi.ocr")
                { Parameters = System.Text.Json.JsonSerializer.SerializeToElement(settings) } },
            Links = { new("image","frame","reader","frame") },
            Outputs = { new("text","reader","text") }
        };
        using var result = await new VisionRuntime(ToolBlockCatalog.CreateRegistry()).RunAsync(recipe,frame);
        Assert.Equal(GraphRunStatus.Completed,result.Status);
        Assert.Contains("VISION",Assert.IsType<string>(result.Outputs["text"]));
        var words = Assert.IsType<Point[][]>(result.Nodes["reader"].Outputs["boxes"]);
        Assert.NotEmpty(words);
        Assert.All(words,word =>
        {
            Assert.Equal(4,word.Length);
            Assert.True(word[0].X == word[1].X && word[0].Y < word[1].Y);
            Assert.InRange(word[0].X,82,94);
            Assert.InRange(word[2].X,37,49);
        });
    }

    private static Mat CodeImage()
    {
        var code = new MultiFormatWriter().encode("VisionKit-123", BarcodeFormat.QR_CODE, 120, 120);
        var image = new Mat(260, 320, MatType.CV_8UC1, Scalar.White);
        for (int y = 0; y < code.Height; y++)
            for (int x = 0; x < code.Width; x++)
                if (code[x,y]) image.Set(y + 60, x + 80, (byte)0);
        return image;
    }
}
