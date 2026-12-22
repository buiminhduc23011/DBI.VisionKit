# DBI VisionKit

## Thử đếm lỗ trong 30 giây

1. Mở VisionKit, chọn **Home → Try counting holes**. Ví dụ mở ở cửa sổ riêng, chạy sẵn và hiện **8 objects · OK**.
2. Trên **cạnh phải khung xanh dương**, tìm điểm trắng có vòng cam. Giữ chuột trái, kéo điểm đó đến **tâm ảnh** rồi thả.
3. **Auto run** đếm lại. Chỉ còn **4 objects · NG** vì điều kiện yêu cầu đủ 8 lỗ. Kéo cạnh phải về vị trí ban đầu để kiểm tra lại.

![Kéo điểm trắng từ cạnh phải đến tâm ảnh. Số khung xanh lá giảm từ 8 xuống 4.](docs/images/keo-khung.gif)

**Khung xanh dương** là vùng bạn chọn trước khi chạy. **Khung xanh lá** do phần mềm vẽ quanh kết quả tìm được. Bạn không cần khoanh riêng từng vật. Một vật có khung xanh lá vẫn có thể khiến sản phẩm bị NG nếu số lượng, nội dung hoặc số đo sai yêu cầu.

## Dùng ảnh của bạn

1. Kéo ảnh hoặc một thư mục vào **Home**, hoặc chọn **Open images**. Có thể dùng PNG, JPG, BMP và TIFF. Với camera, chọn **Connect camera → Capture frame → Choose inspection task**.
2. Chọn **Count objects**. Lần đầu, kéo một khung vừa đủ quanh **một vật hoàn chỉnh** trên nền trơn, chừa một chút nền. Thả chuột để đếm. Có thể bấm **Teach object** để vào chế độ này bất cứ lúc nào. Khung màu cam đánh dấu vật mẫu trong lúc kéo.
3. Kiểm tra ảnh mẫu bên phải và các khung xanh lá. **All colors** tìm các vật có hình dạng và kích thước tương tự, kể cả khác màu. **Same color** yêu cầu thêm màu chủ đạo tương tự. Chọn **Re-teach** để đổi mẫu. Dùng **Draw area** nếu chỉ cần đếm trong một vùng. Kéo bên trong khung xanh dương để di chuyển, kéo điểm trắng để đổi kích thước. **Esc** hủy lần kéo. **Full image** bỏ giới hạn vùng, giữ nguyên mẫu.
4. Chọn **Run inspection** để chạy ảnh hiện tại. Khi **Auto run** được bật, kết quả cập nhật sau khi thả chuột hoặc chỉnh thông số. Với camera, chỉnh thông số dùng lại ảnh vừa chụp, còn chạy kiểm tra lấy ảnh mới.
5. Dùng **Add OK / NG rule** nếu tác vụ có hỗ trợ. Ví dụ, để yêu cầu đúng 8 vật, đặt **Minimum** và **Maximum** cùng bằng 8 rồi chọn **Apply rule**. **Result** là kết quả đo chưa có phán định. **NG** nghĩa là không đạt điều kiện. **Inspection failed** nghĩa là chưa kiểm tra được, hãy xem lý do cạnh ảnh.
6. **Run set** kiểm tra cả bộ ảnh. Chọn ảnh thu nhỏ để xem lại. **Continuous** chạy lặp, **Stop** giữ kết quả cuối đã xử lý xong. Dừng trước khi sửa vùng. **Operator** phóng lớn ảnh và kết quả, **Engineering** quay lại chỉnh sửa. Nhấn **Ctrl+S** để lưu workspace.

## Chọn cách đếm

- Với các vật đặc trên nền tương đối đồng đều, **Teach object** ước lượng nền từ viền ảnh, tìm từng vật và so diện tích, tỷ lệ dài/rộng và độ đầy của hình. Phần mềm có thể tách một số vật chạm nhau nhờ đường biên màu. Bật **Require closer size and shape** khi cần loại vật khác cỡ hoặc khác dáng. **Save** lưu mẫu, ảnh thu nhỏ và tùy chọn cùng workspace.
- Nếu đổi góc máy, độ phóng đại hoặc ánh sáng, hãy kiểm tra lại trên vài ảnh. Nền phức tạp, vật chồng lấp nhiều hoặc nhiều loại có hình dạng giống nhau có thể làm đếm sai. Đây là phép so khớp theo đặc trưng ảnh, chưa có khả năng hiểu tên hay chủng loại vật.
- Với lỗ hoặc vệt tương phản, chọn **Use thresholds** khi bắt đầu, hoặc **Clear** nếu đã dạy mẫu. **Pick object** lấy ngưỡng sáng, chiều sáng/tối và khoảng diện tích từ một lần bấm. **Undo pick** khôi phục cài đặt trước đó. Chế độ này vẫn dùng được với các workspace cũ.

## Khi nào cần kéo khung?

| Tác vụ | Thao tác trước khi chạy | Dấu hiệu trên ảnh |
| --- | --- | --- |
| Count objects | **Teach object** chọn một vật mẫu. **Draw area** giới hạn vùng đếm nếu cần. | Khung cam chọn mẫu, khung xanh dương giới hạn vùng, mỗi khung xanh lá đánh dấu một vật đã đếm. |
| Measure a gap | Đặt khung hẹp cắt qua cả hai cạnh. Chọn chiều quét theo hướng đo. | Đường vàng nối hai điểm đo. |
| Read barcode or QR | Dùng cả ảnh hoặc khoanh trọn mã và chừa viền trống. | Màu xanh lá chỉ vị trí mã nếu đầu đọc trả về tọa độ. Một số mã 1D chỉ có đường quét. |
| Read printed text | Khoanh trọn chữ và các dấu, chừa một chút lề. Tác vụ mới chọn sẵn **Việt + Anh**. | Đối chiếu ảnh cắt ngay trên kết quả. Khung xanh lá đánh dấu từng từ có tọa độ. |
| Find a part | Kéo quanh chi tiết đặc trưng để dạy mẫu. Có thể giới hạn vùng tìm kiếm. | Khung cam là vùng tìm kiếm, xanh lá là vị trí khớp. |
| Detect color | Bấm một điểm hoặc kéo khung trên ảnh màu. | Xem màu chủ đạo và trung bình, RGB và HEX. Khung xanh lá bao quanh các điểm khớp trên toàn ảnh. **Output** hiện mặt nạ. |
| Check brightness | Chọn toàn ảnh, khung chữ nhật hoặc đa giác. | Xem độ sáng trung bình và biểu đồ trong **Show details**. |
| Check appearance | Chọn vùng rồi dùng **Auto Tune** với ít nhất hai ảnh OK đã căn thẳng hàng. Dạy lại nếu đổi vùng. | Phần khác với mẫu OK được đánh dấu đỏ. |

**Home → Explore examples** có mẫu chạy được cho cả 8 tác vụ. Thử ảnh nhãn thứ ba để xem số in đổi từ 2048 sang 2058. Mở cùng ảnh bằng **Open images** sẽ bắt đầu với cài đặt của tác vụ mới.

## Đọc chữ tiếng Việt

1. Chọn **Home → Read printed text** và mở ảnh. Kéo khung ôm trọn một dòng. Xem ảnh cắt phía trên **Run inspection** để kiểm tra các dấu và dấu câu có nằm trong khung.
2. Với workspace cũ đang dùng **English**, đổi **OCR language** sang **Việt + Anh** và bật **Enhance small text**. Tác vụ mới đã bật sẵn hai lựa chọn này. Chế độ này tự xử lý chữ tối hoặc sáng và phóng to chữ nhỏ. Tắt nó để chỉnh ngưỡng, độ mờ và chiều sáng tối trong **More parameters**.
3. Giữ **Text layout → Auto** hoặc chọn **Single line** cho một dòng, **Text block** cho nhiều dòng, **Single word** cho một từ, **Scattered text** cho các nhãn rời. Chọn **Copy text** để lấy cả đoạn có xuống dòng. Độ tin cậy do OCR ước lượng. Hãy đối chiếu ảnh gốc trước khi dùng kết quả quan trọng.

Hai bộ dữ liệu tiếng Anh và tiếng Việt chạy cục bộ. Bộ [tiếng Việt của Tesseract](https://github.com/tesseract-ocr/tessdata_fast/blob/main/vie.traineddata) được phân phối theo [Apache 2.0](src/DBI.VisionKit.UI/tessdata/vie.LICENSE.txt).

## Đo màu và tìm điểm khớp

- **Màu chủ đạo** lấy từ nhóm màu phổ biến nhất trong khung. **Trung bình** tính trên mọi điểm trong khung, kể cả nền. Tên màu là mô tả gần đúng. Dùng **Copy HEX** để lấy mã màu chủ đạo. Với ảnh 16 bit, **RGB16** giữ giá trị gốc, HEX quy đổi về 8 bit.
- **Main color only** giới hạn khoảng màu quanh màu chủ đạo, giúp loại nền lẫn trong mẫu. Bỏ chọn để dùng khoảng nhỏ nhất đến lớn nhất trên từng kênh. **Extra tolerance** mở rộng khoảng đó. Kéo các điểm trắng để sửa mẫu.
- **Khớp trong khung** tính trên các điểm trong khung mẫu. Kết quả **toàn ảnh** tính trên tất cả các điểm ảnh và là phạm vi của điều kiện OK/NG theo số điểm khớp. Ở ảnh khác cùng kích thước, chạy lại để đo màu ở cùng tọa độ và so với mẫu gốc. Khi đổi kích thước ảnh, lấy mẫu mới để đo lại tại vị trí mong muốn.

## Không thấy khung?

- Nếu đang xem **Binary**, **Mask** hoặc đã tắt lớp đồ họa, chọn **Show boxes**. Với công cụ đếm, kiểm tra **Layers → Bounding boxes**.
- Nếu hiện **0 objects**, kiểm tra vùng có chứa vật cần đếm. Thử **Full image** và **All colors** hoặc **Re-teach** với một vật dễ phân biệt. Nếu dùng ngưỡng thủ công, xem **Binary** để kiểm tra chiều sáng/tối và diện tích.
- Nếu ảnh chỉ hiện một phần, chọn **Fit**. Lăn chuột để phóng to và giữ **Space** khi kéo để di chuyển ảnh. Sau khi chọn khung, dùng phím mũi tên dịch 1 px, giữ **Shift** để dịch 10 px.
- Với video, vào **Home → Advanced tools → Test a single tool in Sandbox → Import video**. Kéo trên ảnh **Source**, chọn **Run video** và xem **Result**. **Stop video** giữ ảnh cuối. Trong Sandbox, giữ **Shift** khi kéo để thêm khung bên trong khung khác.
- Nhấn **F1** để xem hướng dẫn tiếng Việt hoặc tiếng Anh. **F5** chạy toàn bộ workspace một lần, **Ctrl+F5** chạy liên tục và **Shift+F5** dừng.

## Chạy từ mã nguồn

Dùng Windows và .NET SDK có hỗ trợ WPF cho .NET 8. Bản publish bên dưới dùng .NET Desktop Runtime 8. Giữ các thư mục `Samples`, `tessdata`, `runtimes`, `x64` và `x86` cùng bản chạy.

```powershell
dotnet run --project src/DBI.VisionKit.UI/DBI.VisionKit.UI.csproj
dotnet test DBI.VisionKit.sln -c Release
dotnet publish src/DBI.VisionKit.UI/DBI.VisionKit.UI.csproj -c Release -o artifacts/VisionKit
```

Mở `artifacts/VisionKit/DBI.VisionKit.UI.exe` sau khi publish. Xem thêm [cơ sở lựa chọn giao diện và cách kiểm tra](docs/vision-ux.vi.md).
