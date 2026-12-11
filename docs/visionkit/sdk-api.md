# Hợp đồng ảnh và ROI cho SDK

Các tool `IVisionTool` hiện tại mượn `Mat` đầu vào trong lời gọi. Caller tiếp tục sở hữu và giải phóng ảnh đầu vào; caller sở hữu `VisionResult.ProcessedImage` khi tool trả ảnh này và phải giải phóng nó. Hình học trả bởi API cũ giữ hệ tọa độ cục bộ của vùng cắt; adapter graph chịu trách nhiệm ánh xạ về frame đúng một lần.

Ví dụ hai vùng độc lập trên ảnh 100×70:

```csharp
var parameters = new VisionParameters();
parameters.AddRoi(20, 14, 30, 34, "A");
parameters.AddRoi(60, 15, 30, 34, "B");
var snapshot = parameters.Clone();
```

Snapshot giữ bản sao riêng của danh sách vùng và từng vùng. Các vùng nằm ngoài ảnh không được ngầm chuyển thành toàn ảnh trong API graph.

| Đối tượng | Quyền sở hữu |
|---|---|
| `Mat` truyền vào `Frame.CopyOf` hoặc `IVisionTool.Execute` | Caller giữ và giải phóng; tool mượn trong lời gọi. |
| `Frame` từ `CopyOf` | Caller giải phóng; `Pixels` là tham chiếu mượn chỉ hợp lệ trong vòng đời frame. |
| `FrameCrop` từ `Crop` | Caller giải phóng crop và ảnh do crop sở hữu. |
| `VisionResult.ProcessedImage` qua API cũ | Caller giải phóng ảnh kết quả nếu có. |
| `AdaptedVisionResult` | Caller giải phóng wrapper và ảnh kết quả do tool tạo. |

`Frame.Crop` giao hình chữ nhật với khung ảnh; vùng trống hoặc không giao báo `InvalidRegion`, tùy chọn yêu cầu trọn vùng báo `IncompleteRegion`. `LegacyToolAdapter` chuyển các điểm, hộp và contour từ crop sang frame đúng một lần, không thay đổi hợp đồng tọa độ của caller cũ. Mask áp dụng hợp Include trừ Exclude; `fullFrame` phải được chọn rõ ràng. Vùng theo Part cần pose.
