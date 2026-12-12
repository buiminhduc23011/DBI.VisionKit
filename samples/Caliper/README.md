# Bài kiểm Caliper theo vị trí chi tiết

Chạy từ thư mục gốc trên Windows x64 với .NET 8 và desktop WPF.

```powershell
dotnet build DBI.VisionKit.sln
dotnet test DBI.VisionKit.sln --no-build
dotnet run --no-build --project src/DBI.VisionKit.UI/DBI.VisionKit.UI.csproj
```

## Chạy recipe có sẵn

Trong Studio, mở **Inspection recipe… → Open recipe…** và chọn `samples/Caliper/part.vision.json`. Nhấn **Test image…**, chọn `images/shifted.png`, rồi nhấn **Run inspection**. Khung vàng đánh dấu mẫu, khung xanh là ROI đo trong ảnh hiện tại. Chương trình C# sau dùng cùng tệp và xuất JSON để đối chiếu.

```powershell
dotnet run --no-build --project samples/Caliper -- samples/Caliper/part.vision.json samples/Caliper/images/shifted.png
```

## Tạo lại trong Studio

1. Mở cửa sổ **Inspection recipe…**, chọn **Reference image…** và mở `images/reference.png` (150 × 92 px).
2. Chọn **Locator template** và kéo quanh ô hoa văn ở góc trên trái. Mẫu trong recipe có sẵn bắt đầu ở (12, 14) và rộng 16 × 16 px.
3. Chọn **Measurement ROI** và kéo ngang qua giữa thanh sáng, chừa nền ở cả hai phía. ROI tham chiếu của recipe mẫu bắt đầu ở (36, 28), rộng 46 × 10 px. Với đúng gốc mẫu (12, 14), có thể nhập trực tiếp `24, 14, 46, 10` vào ô **Part ROI**.
4. Đặt ngưỡng khớp 0.9, hướng RightToLeft, Canny low 42 và high 137, dung sai từ 18 đến 22 px. Nhấn **Save recipe…** và chọn tên tệp.
5. Đóng Studio, chuyển tệp recipe sang thư mục khác, mở lại Studio và dùng **Open recipe…**. Ảnh mẫu PNG đã nằm bên trong recipe. Chọn lần lượt các ảnh kiểm tra, chạy và so với SDK. Muốn chỉnh ROI bằng chuột sau khi mở lại, nạp lại ảnh dạy bằng **Reference image…**.

## Đáp án trên ảnh tổng hợp

| Ảnh PNG | Gốc mẫu (x, y) px | Khoảng cách | Kết luận hoặc bước lỗi |
|---|---|---|---|
| reference | (12, 14) | 20 px | OK |
| shifted | (42, 37) | 20 px | OK |
| lower | (42, 37) | 18 px | OK tại biên dưới |
| upper | (42, 37) | 22 px | OK tại biên trên |
| wide | (42, 37) | 26 px | NG |
| missing | — | — | locate, điểm khớp dưới ngưỡng |
| single-edge | (42, 37) | — | measure, chỉ có một cạnh |
| outside | (102, 37) | — | measure, ROI vượt khung |

Gốc ảnh ở trên trái, x tăng sang phải, y tăng xuống dưới. Gốc chi tiết là góc trên trái của mẫu khớp. Bài kiểm chỉ theo tịnh tiến. ROI bao gồm cạnh trái/trên và kết thúc trước cạnh phải/dưới. Caliper dùng Canny và quét đường giữa ROI theo hướng đã chọn, đo giữa lần gặp cạnh đầu và cuối. Cần đặt ROI sao cho đường quét chỉ cắt hai cạnh cần đo. Đơn vị là pixel ảnh. Dung sai gồm cả hai đầu.

Kiểm thử WPF tạo recipe, đóng cửa sổ, chuyển tệp, mở ở cửa sổ mới, kích hoạt nút chạy và kiểm tra cả tọa độ khung đo trên ảnh. SDK đọc lại cùng tệp bằng `RecipeStore` và chạy `CaliperInspection.RunAsync`. So sánh bằng đúng giá trị cho các ảnh này vì vị trí và khoảng cách đo trên đường ngang đều nguyên pixel. Thời gian và ID không tham gia so sánh. Hai ca lỗi đo giữ được vị trí đã tìm thấy và trả về Undetermined.

Chạy riêng bài nghiệm thu WPF và kiểm tra lệnh Studio của Blob, OCR, Barcode, Pattern Match, Caliper bằng lệnh sau.

```powershell
dotnet test tests/DBI.VisionKit.Studio.Tests --no-build
```
