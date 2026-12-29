<p align="center">
  <img src="docs/images/hero.svg" alt="DBI.VisionKit" width="100%">
</p>

<p align="center"><img alt="WPF · .NET 8" src="https://img.shields.io/badge/WPF%20·%20.NET%208-512BD4?style=for-the-badge&logo=dotnet&logoColor=white"> <img alt="Windows" src="https://img.shields.io/badge/Windows-0078D4?style=for-the-badge&logo=windows&logoColor=white"> <img alt="Machine Vision" src="https://img.shields.io/badge/Machine%20Vision-DC2626?style=for-the-badge"> <img alt="OCR Việt + Anh" src="https://img.shields.io/badge/OCR%20Việt%20+%20Anh-F59E0B?style=for-the-badge"></p>

---

# DBI VisionKit

**Ứng dụng kiểm tra ảnh (machine vision) chạy cục bộ trên Windows: đếm vật, đo khe, đọc mã vạch/QR, OCR tiếng Việt và tiếng Anh, kiểm tra màu, độ sáng và ngoại quan.**

DBI VisionKit dành cho kỹ thuật viên vận hành, kỹ sư QA và người tích hợp hệ thống muốn kiểm tra ảnh công nghiệp mà không cần lập trình. Ứng dụng WPF/.NET 8 chạy hoàn toàn offline: kéo ảnh hoặc thư mục vào, chọn tác vụ, khoanh vùng cần quan tâm và xem kết quả ngay trên ảnh với khung đánh dấu trực quan.

![Kéo điểm trắng từ cạnh phải đến tâm ảnh. Số khung xanh lá giảm từ 8 xuống 4.](docs/images/keo-khung.gif)

## Giao diện

<p align="center"><img src="docs/images/visionkit-count.png" alt="DBI.VisionKit — đếm vật với khung kết quả" width="100%"></p>

<p align="center"><em>DBI.VisionKit — đếm vật với khung kết quả</em></p>

<p align="center"><img src="docs/images/visionkit-ocr.png" alt="DBI.VisionKit — đọc chữ in trên nhãn" width="100%"></p>

<p align="center"><em>DBI.VisionKit — đọc chữ in trên nhãn</em></p>

<p align="center"><img src="docs/images/visionkit-home.png" alt="DBI.VisionKit — trang chủ các tác vụ" width="100%"></p>

<p align="center"><em>DBI.VisionKit — trang chủ các tác vụ</em></p>

## Tám tác vụ kiểm tra

| Tác vụ | Cách dùng | Kết quả trên ảnh |
| --- | --- | --- |
| **Count objects** | Dạy một vật mẫu bằng khung cam hoặc dùng ngưỡng sáng/tối; giới hạn vùng đếm nếu cần | Mỗi vật được đếm có khung xanh lá; hỗ trợ All colors / Same color, tách vật chạm nhau |
| **Measure a gap** | Đặt khung hẹp cắt qua hai cạnh, chọn chiều quét | Đường vàng nối hai điểm đo, kết quả theo pixel |
| **Read barcode or QR** | Dùng cả ảnh hoặc khoanh vùng quanh mã, chừa viền trắng | Khung xanh lá đánh dấu vị trí mã nếu đầu đọc trả về tọa độ |
| **Read printed text** | Khoanh trọn dòng/nhiều dòng chữ | Ảnh cắt đối chiếu, từng từ có tọa độ; OCR cục bộ Việt + Anh |
| **Find a part** | Kéo quanh chi tiết đặc trưng để dạy mẫu | Khung cam là vùng tìm kiếm, khung xanh lá là vị trí khớp (hỗ trợ mẫu xoay) |
| **Detect color** | Bấm điểm hoặc kéo khung trên ảnh màu | Màu chủ đạo/trung bình, RGB, HEX, RGB16; khung xanh lá quanh điểm khớp; xuất mặt nạ |
| **Check brightness** | Chọn toàn ảnh, hình chữ nhật hoặc đa giác | Độ sáng trung bình, histogram, xuất mặt nạ nhị phân |
| **Check appearance** | Chọn vùng và dùng **Auto Tune** với ít nhất hai ảnh OK đã căn thẳng hàng | Phần khác với mẫu OK được đánh dấu đỏ |

Mỗi tác vụ hỗ trợ **OK/NG rule** (ví dụ số vật tối thiểu/tối đa, ngưỡng màu, độ sáng...), kết quả đo và phán định tách biệt, trạng thái **Inspection failed** khi chưa đủ điều kiện kiểm tra.

## Điểm nổi bật

- **Quy trình trực quan**: Home với các tác vụ và bộ ví dụ chạy sẵn; kéo ảnh/thư mục hoặc mở PNG, JPG, BMP, TIFF; kết nối camera USB/GigE Vision và chụp ảnh trực tiếp.
- **Kết quả ngay trên ảnh**: khung xanh dương là vùng chọn, khung cam là mẫu/vùng tìm kiếm, khung xanh lá là kết quả; kéo cạnh/điểm để chỉnh vùng, di chuyển vùng, phím mũi tên dịch 1 px (Shift: 10 px), `Esc` hủy thao tác.
- **Chạy đơn và chạy hàng loạt**: **Run inspection**, **Auto run** (cập nhật khi thả chuột hoặc đổi tham số), **Run set** kiểm tra cả bộ ảnh với ảnh thu nhỏ, **Continuous** chạy lặp có nút Stop giữ kết quả cuối.
- **Hai chế độ người dùng**: **Engineering** để chỉnh sửa và **Operator** phóng lớn ảnh/kết quả; hỗ trợ lưu workspace `Ctrl+S`, lớp hiển thị, Binary/Mask/Show boxes.
- **OCR tiếng Việt và tiếng Anh offline**: bộ dữ liệu Tesseract chạy cục bộ, tự xử lý chữ tối/sáng, enhance small text, các chế độ bố cục Auto / Single line / Text block / Single word / Scattered text, sao chép cả đoạn văn.
- **Sandbox và video**: kiểm tra từng công cụ riêng lẻ, kéo vùng lồng nhau, nhập video và chạy thử trên khung hình.
- **Hỗ trợ bàn phím**: `F1` trợ giúp Việt/Anh, `F5` chạy workspace một lần, `Ctrl+F5` chạy liên tục, `Shift+F5` dừng, `Space` kéo ảnh, lăn chuột zoom.

## Dùng nhanh

1. Mở VisionKit, chọn **Home → Try counting holes** để xem ví dụ có sẵn 8 vật đạt OK.
2. Kéo cạnh phải khung xanh dương vào giữa ảnh: Auto run đếm lại còn 4 vật và chuyển NG vì điều kiện yêu cầu đúng 8 lỗ. Kéo cạnh về vị trí cũ để kiểm tra lại.
3. Với ảnh của bạn: kéo ảnh hoặc thư mục vào Home, hoặc **Open images**. Chọn **Count objects**, kéo một khung vừa đủ quanh một vật mẫu trên nền trơn, thả chuột để đếm.
4. Thêm **OK/NG rule**, bấm **Run inspection**, **Run set** hoặc **Continuous**. Chuyển **Operator** khi chỉ cần xem kết quả, **Engineering** để chỉnh sửa.
5. **Home → Explore examples** có mẫu chạy được cho cả 8 tác vụ; dữ liệu mẫu nằm trong `samples/` (`Flange`, `Labels`, `Caliper`).

## Chạy từ mã nguồn

Yêu cầu Windows và .NET SDK hỗ trợ WPF cho .NET 8. Bản publish dùng .NET Desktop Runtime 8 và cần giữ các thư mục `Samples`, `tessdata`, `runtimes`, `x64`, `x86` cùng bản chạy.

```powershell
dotnet run --project src/DBI.VisionKit.UI/DBI.VisionKit.UI.csproj
dotnet test DBI.VisionKit.sln -c Release
dotnet publish src/DBI.VisionKit.UI/DBI.VisionKit.UI.csproj -c Release -o artifacts/VisionKit
```

Mở `artifacts/VisionKit/DBI.VisionKit.UI.exe` sau khi publish.

## Thành phần

- `DBI.VisionKit.Core` — hợp đồng tool, vùng ROI, kết quả, tham số, model dùng chung.
- `DBI.VisionKit.Runtime` — runtime xử lý ảnh, graph tool, recipe store, calibration, segmentation.
- `DBI.VisionKit.Tools.*` — Blob, Caliper, Barcode, OCR, Pattern.
- `DBI.VisionKit.UI` — giao diện WPF, trình xem ảnh, camera, workspace, chế độ Operator.
- `samples/` — ảnh và cấu hình kiểm tra mẫu; `samples/Caliper/README.md` minh họa dùng runtime qua mã nguồn.

Bộ dữ liệu tiếng Việt của Tesseract được phân phối theo Apache 2.0 (`src/DBI.VisionKit.UI/tessdata/vie.LICENSE.txt`).

---

<p align="center"><img src="docs/images/dbi-logo.png" alt="DBI" height="36"> <strong>DBI</strong> · <a href="https://dbivn.com">dbivn.com</a></p>
