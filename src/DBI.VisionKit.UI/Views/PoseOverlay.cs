using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenCvSharp;

namespace DBI.VisionKit.UI.Views;

internal static class PoseOverlay
{
    public static void Place(Rectangle shape,Point2d origin,int width,int height,double angle,double scale)
    {
        // The fixture origin is a pixel center; the WPF rectangle starts at the outer pixel boundary.
        Canvas.SetLeft(shape,origin.X+(1-scale)/2);
        Canvas.SetTop(shape,origin.Y+(1-scale)/2);
        shape.Width = width*scale;
        shape.Height = height*scale;
        shape.RenderTransform = new RotateTransform(angle,scale/2,scale/2);
        shape.Visibility = Visibility.Visible;
    }
}
