using System.Windows;
using System.Windows.Controls;

namespace DBI.VisionKit.UI.Views;

public partial class QuickStartWindow : Window
{
    private readonly ToolBlockEditor.InspectionTask? task;

    public QuickStartWindow() : this(null) { }

    internal QuickStartWindow(ToolBlockEditor.InspectionTask? task)
    {
        this.task = task;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        LanguagePicker.SelectedIndex = 0;
    }

    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        bool vi = LanguagePicker.SelectedIndex == 0;
        TitleText.Text = vi ? "Kiểm tra ảnh đầu tiên" : "Your first inspection";
        FirstTitle.Text = vi ? "1    Chọn ảnh và tác vụ" : "1    Choose an image and task";
        FirstBody.Text = vi
            ? "Kéo ảnh hoặc thư mục vào Home, rồi chọn tác vụ. Với camera, chọn Capture frame rồi Choose inspection task."
            : "Drop images or a folder on Home and choose a task. For a camera, select Capture frame, then Choose inspection task.";
        SecondTitle.Text = vi ? "2    Kéo khung nếu cần giới hạn vùng kiểm tra" : "2    Draw a box to inspect part of the image";
        SecondBody.Text = vi
            ? "Kéo chuột trái trên ảnh để khoanh vùng. Kéo bên trong khung để di chuyển, kéo điểm trắng để đổi kích thước. Dùng Draw box để vẽ lại từ bất kỳ vị trí nào. Esc để hủy. Khi đếm hoặc đọc mã, có thể dùng cả ảnh."
            : "Drag on the image to select an area. Drag inside to move it or use a white handle to resize it. Select Draw box to start anywhere, or press Esc to cancel. Counting and reading can also use the full image.";
        ThirdTitle.Text = vi ? "3    Chọn Run inspection và đọc kết quả" : "3    Run inspection and read the result";
        ThirdBody.Text = vi
            ? "Ví dụ đếm lỗ đã bật Auto run. Kéo điểm trắng giữa cạnh phải đến tâm ảnh rồi thả. Kết quả đổi từ 8 lỗ (OK) thành 4 lỗ (NG). Chọn Edit OK / NG rule để xem điều kiện."
            : "The example uses Auto run. Drag the white handle on the right edge to the center of the image and release. The result changes from 8 holes (OK) to 4 (NG). Select Edit OK / NG rule to see the limits.";
        ShowDiagram(task?.TypeId,vi);
        Recovery.Text = vi
            ? "Chọn Teach object, kéo khung quanh đúng một vật trên nền trơn rồi thả chuột. All colors đếm các vật cùng dạng, Same color lọc theo màu mẫu. Nếu khung bị ẩn, chọn Show boxes."
            : "Select Teach object and drag around one whole object on a plain background. Choose Same color to filter by color. Select Show boxes if the overlays are hidden.";
        Keys.Text = vi
            ? "F5 chạy toàn bộ   ·   Ctrl+F5 chạy liên tục   ·   Shift+F5 dừng   ·   F vừa ảnh"
            : "F5 run workspace   ·   Ctrl+F5 continuous   ·   Shift+F5 stop   ·   F fit image";
        Practice.Content = vi ? "Thử đếm 8 lỗ" : "Try counting holes";
        Dismiss.Content = vi ? "Đóng" : "Close";
        if (task == null) return;
        TitleText.Text = task.Title;
        FirstTitle.Text = vi ? "1    Chuẩn bị ảnh" : "1    Prepare the image";
        FirstBody.Text = vi
            ? "Nếu đang chạy liên tục, chọn Stop trước khi chỉnh. Dùng Fit để xem toàn ảnh, lăn chuột để phóng to, giữ phím cách và kéo để di chuyển ảnh."
            : "Stop continuous playback before editing. Use Fit to see the entire image, scroll to zoom and hold Space while dragging to pan.";
        SecondTitle.Text = vi ? "2    Thao tác trên ảnh" : "2    Work on the image";
        SecondBody.Text = vi ? Instructions(task.TypeId) : task.Hint;
        ThirdBody.Text = vi
            ? "Run inspection kiểm tra ảnh hiện tại. Auto run cập nhật kết quả sau mỗi lần chỉnh. Dùng Run set để thử cả bộ ảnh rồi chọn từng ảnh để xem lại."
            : "Run inspection checks the current image. Auto run updates the result after changes. Run set checks all images. Select a thumbnail to review it.";
        if (task.TypeId != "dbi.blob") Recovery.Text = vi
            ? "Chọn Show boxes nếu khung bị ẩn. Khi có điểm trắng, kéo điểm để đổi kích thước hoặc kéo trong khung để di chuyển. Nhấn Esc để hủy thao tác."
            : "Select Show boxes if the overlays are hidden. Drag white handles to resize, drag inside to move or press Esc to cancel.";
        Practice.Content = vi ? "Mở ví dụ cho tác vụ này" : "Try this example";
    }

    private void ShowDiagram(string? type,bool vi)
    {
        static Visibility Show(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
        Objects.Visibility = Show(type is null or "dbi.blob" or "dbi.caliper.center");
        ObjectBoxes.Visibility = HandleHint.Visibility = Show(type is null or "dbi.blob");
        MeasureLine.Visibility = Show(type == "dbi.caliper.center");
        SampleArea.Visibility = Show(type is not ("dbi.locate" or "dbi.image.colorrange"));
        RegionInfo.Visibility = Show(type != "dbi.locate");
        WordExample.Visibility = Show(type == "dbi.ocr");
        CodeExample.Visibility = Show(type == "dbi.barcode");
        PatternExample.Visibility = SearchInfo.Visibility = Show(type == "dbi.locate");
        ColorExample.Visibility = Show(type == "dbi.image.colorrange");
        BrightnessExample.Visibility = Show(type == "dbi.histogram");
        ChangeExample.Visibility = ChangeInfo.Visibility = Show(type == "dbi.appearance");
        BoxInfo.Visibility = Show(type is not ("dbi.histogram" or "dbi.appearance" or "dbi.caliper.center"));
        EdgeInfo.Visibility = Objects.Visibility;
        RegionInfo.Text = type == "dbi.image.colorrange"
            ? vi ? "Khung xanh dương · vùng lấy mẫu màu" : "Blue box · color sample"
            : vi ? "Khung xanh dương · vùng kiểm tra" : "Blue box · inspection area";
        BoxInfo.Text = type switch
        {
            "dbi.ocr" => vi ? "Khung xanh lá · từ đã đọc" : "Green box · recognized word",
            "dbi.barcode" => vi ? "Màu xanh lá · vị trí mã đọc được" : "Green mark · code location",
            "dbi.locate" => vi ? "Khung xanh lá · vị trí khớp mẫu" : "Green box · pattern match",
            "dbi.image.colorrange" => vi ? "Khung xanh lá · bao quanh các điểm ảnh khớp màu" : "Green box · extent of matching pixels",
            _ => vi ? "Khung xanh lá · vật được đếm" : "Green boxes · counted objects"
        };
        EdgeInfo.Text = type == "dbi.caliper.center"
            ? vi ? "Đường vàng · khoảng cách giữa hai cạnh" : "Yellow line · distance between edges"
            : vi ? "Trong ví dụ, kéo điểm trong vòng cam sang trái" : "In the example, drag the circled handle left";
        ChangeInfo.Text = vi ? "Màu đỏ · vị trí khác với mẫu OK" : "Red areas · changes from the OK images";
        SearchInfo.Text = vi ? "Khung cam · vùng tìm kiếm" : "Orange box · search area";
    }

    private static string Instructions(string type) => type switch
    {
        "dbi.blob" => "Teach object dạy hình dạng và kích thước mẫu. Draw area giới hạn vùng đếm bằng khung xanh dương. Mỗi khung xanh lá là một vật được đếm. Re-teach thay mẫu, Clear quay về chế độ chỉnh ngưỡng.",
        "dbi.caliper.center" => "Kéo khung xanh dương hẹp cắt qua cả hai cạnh. Chọn Scan direction dọc theo chiều cần đo. Hai chấm vàng đánh dấu vị trí tìm thấy cạnh, kết quả tính theo pixel.",
        "dbi.ocr" => "Khoanh trọn dòng chữ, chừa khoảng trống cả trên dấu và dưới chân chữ. Chọn Việt + Anh cho văn bản có dấu. Nếu mất dòng, chọn Single line hoặc Text block. Dùng Copy để lấy nội dung đã đọc.",
        "dbi.barcode" => "Khoanh trọn mã, chừa viền trống quanh mã hoặc dùng cả ảnh. Màu xanh lá chỉ vị trí bộ đọc trả về. Với mã vạch một chiều, đầu đọc có thể chỉ xác định được đường quét.",
        "dbi.locate" => "Kéo khung quanh chi tiết có nét riêng để làm mẫu. Có thể chọn Draw search region để giới hạn vùng tìm kiếm màu cam. Khung xanh lá đánh dấu vị trí khớp.",
        "dbi.image.colorrange" => "Kéo khung vào vùng muốn đo. Xem màu chủ đạo, màu trung bình và mã RGB, HEX ở bên phải. Nếu vùng có lẫn nền, bật Main color only. Chọn Output để xem các điểm khớp trên toàn ảnh.",
        "dbi.histogram" => "Kéo khung quanh vùng cần đo độ sáng hoặc chọn Draw polygon để vẽ đa giác. Nhấn Enter để khép vùng. Xem độ sáng trung bình ở Mean và biểu đồ trong Show details.",
        "dbi.appearance" => "Khoanh vùng cần so sánh. Dùng Auto Tune với ít nhất hai ảnh OK đã căn thẳng hàng. Màu đỏ chỉ các phần thay đổi. Nếu thay vùng kiểm tra, hãy dạy lại bằng Auto Tune.",
        _ => "Kéo khung trên ảnh để chọn vùng kiểm tra."
    };

    private void StartExample(object sender, RoutedEventArgs e) => DialogResult = true;
}
