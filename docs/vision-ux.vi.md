# Thiết kế luồng kiểm tra ảnh

Mục tiêu là giúp người dùng mới trả lời ba câu hỏi ngay trên ảnh. Mở gì trước? Khi nào vẽ khung? Kết quả vừa chạy nằm ở đâu?

## Những gì đã tham khảo

| Phần mềm và tài liệu chính hãng | Quan sát | Áp dụng trong VisionKit |
| --- | --- | --- |
| MVTec MERLIC · [Màn hình bắt đầu](https://www.mvtec.com/doc/merlic/5.6/manual/en-us/Content/Getting_started/start_dialog.html) | Có ví dụ và danh sách công việc gần đây. | Home cho mở nguồn ảnh, mở lại workspace hoặc chạy ví dụ. Ảnh xem trước và nút thử đếm dùng chung cấu hình. |
| MVTec MERLIC · [Chỉnh vùng quan tâm](https://www.mvtec.com/doc/merlic/5.6/manual/en-us/Content/Creator/Building_mvapps/Configuring_tools/working_with_rois.html) và [easyTouch](https://www.mvtec.com/knowledge-base/videos-tutorials/single-view/merlic-easytouch) | Làm việc trực tiếp trên ảnh, tinh chỉnh vùng bằng chuột hoặc bàn phím. easyTouch đánh dấu vật khi trỏ chuột. | Có điểm kéo, con trỏ theo cạnh, phím mũi tên và Esc. Trong VisionKit, **Pick object** dùng một lần bấm để ước lượng ngưỡng và diện tích cho vật tương phản, tách biệt. Người dùng có thể hoàn tác. |
| Zebra Aurora Vision Studio · [Mức độ phức tạp](https://docs.adaptive-vision.com/current/studio/user_interface/UserProficiencyLevel.html) | Các tính năng nâng cao có thể ẩn ở cấp cơ bản. | Chọn tác vụ bằng mục tiêu như đếm, đọc mã hoặc đo. **More parameters** và **Advanced setup** giữ đường vào cấu hình đầy đủ. |
| Zebra Aurora Vision Studio · [Filmstrip](https://docs.adaptive-vision.com/current/studio/user_interface/Filmstrip.html) và [xem dữ liệu](https://docs.adaptive-vision.com/current/studio/getting_started/PreviewAndDataPresenting.html) | Chọn ảnh thử từ một dải ảnh và xem vùng cùng ảnh. | Sau **Run set**, chọn ảnh có nhãn NG để chạy lại và xem đúng khung của ảnh đó. Khi sửa thông số, kết quả cũ bị xóa. |
| [NI Vision Builder AI](https://www.ni.com/en/shop/electronic-test-instrumentation/application-software-for-electronic-test-and-instrumentation-category/what-is-vision-builder-for-automated-inspection.html) | Cấu hình camera, phân tích ảnh và sinh kết quả bằng giao diện. | Từ **Capture frame** chuyển thẳng sang chọn bài kiểm tra. Chế độ Operator ưu tiên ảnh, giá trị và phán định. |
| [KEYENCE IV3](https://www.keyence.com/products/vision/vision-sensor/iv3/) | Chọn vùng cần chú ý và dùng hình OK, NG để thiết lập kiểm tra. | Ví dụ có ảnh đối chiếu. Tách số đo và điều kiện đạt. Mô hình ngoại quan của VisionKit cần ít nhất hai ảnh OK đã căn thẳng hàng. |

## Kiểm tra lại hành vi

1. Mở [ví dụ đếm lỗ](../README.md). Ảnh ban đầu có 8 khung xanh lá. Kéo cạnh phải về giữa ảnh còn 4 khung và hiện NG. Thử **Esc** trong lúc kéo để kiểm tra thao tác hủy.
2. Kéo vùng về như cũ. Chọn **Mask**, sau đó **Show boxes**. Chạy **Continuous** để chuyển ảnh liên tục. Khung đi theo vị trí của từng vật và còn nguyên ở ảnh cuối sau **Stop**. Trong khi chạy, điểm kéo được ẩn.
3. Mở **Explore examples → Read barcode or QR**. Chạy **Run set** và chọn nhãn thứ ba. Mã đọc được là `KIT-2058`, điều kiện là `KIT-2048`. Chọn lại nhãn đầu để kiểm tra OK. Lặp lại với **Read printed text** cho hai số 2058 và 2048.
4. Dùng ảnh các vật cùng dạng có nhiều màu trên nền trơn. Với **Count objects**, kéo quanh một vật để đếm. Đổi **All colors** sang **Same color**. Kiểm tra chỉ còn khung xanh lá quanh vật cùng màu. Chọn **Draw area** để giới hạn vùng, sau đó **Full image** để mở rộng lại. Lưu, mở lại và chạy để kiểm tra mẫu.
5. Dùng ảnh chưa có cấu hình mẫu, chọn **Use thresholds**, thử **Pick object** rồi **Undo pick**. Thay đổi vùng và xác nhận các kết quả cũ không còn gắn vào ảnh mới.
6. Với video, chạy trong **Sandbox** rồi dừng giữa chừng. Đối chiếu ảnh **Source** với hình chữ nhật trên **Result**.

Việc đối chiếu trên dựa trên tài liệu hãng, ảnh chụp giao diện WPF, bộ ảnh mẫu, video thử và nguồn camera mô phỏng. Chưa có kiểm thử với camera vật lý hoặc nghiên cứu người dùng tại dây chuyền.
