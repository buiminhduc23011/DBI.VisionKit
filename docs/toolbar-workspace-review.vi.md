Triên# Đánh giá toolbar và workspace VisionKit Studio

## Kết quả triển khai

Studio giữ bố cục kỹ thuật trên màn hình rộng. Khi vùng workspace hẹp hơn 1080 đơn vị WPF, thanh bên tự thu lại. Chọn **Project** để mở lại Project và Tool Palette. Khi chiều cao phần làm việc của block xuống dưới 450 đơn vị WPF, dải bước ngang thay cho bảng đầy đủ. **Show panels** mở lại các cổng nối và kết quả. **Run set** tự mở kết quả khi chạy xong.

| Kích thước nội dung | Chiều cao ảnh trước | Chiều cao ảnh sau |
| --- | ---: | ---: |
| 1425 × 792 | 284 px | [328 px](studio/workspace-new-1425.png) |
| 1345 × 690 | 212 px | [256 px](studio/workspace-new-1345.png) |
| 1000 × 690 | 212 px | [256 px](studio/workspace-new-1000.png) |
| 845 × 542 | 69 px | [228 px](studio/workspace-new-845.png) |

![Giao diện sau triển khai](studio/workspace-new-845.png)

**Save** và **Ctrl+S** lưu workspace. Dùng **Block files** để mở hoặc lưu riêng block. **F5** chạy cả workspace một lần. **Ctrl+F5** chạy liên tục. Mũi tên cạnh **Continuous** mở tùy chọn luân phiên tập ảnh. Dùng **Stop** hoặc **Shift+F5** để dừng. Nếu nhiều block chạy độc lập, chọn tên block cần dừng.

**Draw ROI** nằm cạnh ảnh khi chọn tool hỗ trợ vẽ vùng. **Layers** mở các lựa chọn đường bao, hộp và tâm của Blob. **Graphics** bật tắt toàn bộ dấu đo. Khi trỏ vào ảnh, giá trị điểm ảnh thay cho thông tin gốc tọa độ ở thanh dưới ảnh.

Các phần dưới ghi lại đánh giá ban đầu và bản phác thảo. Bản thực tế vẫn giữ các tab, thanh lịch sử và lệnh Repeat block để người dùng tiếp tục làm việc với các block đã có. Mức 292 px trong bản phác thảo cao hơn kết quả thực đo.

## Cơ sở so sánh

| Tham chiếu | Quan sát từ tài liệu chính hãng | Áp dụng cho VisionKit |
| --- | --- | --- |
| [Cognex QuickBuild – workspace](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/overview.htm) | Explorer và Home cùng hỗ trợ thiết lập. Tab có thể tách ra. | Giữ Project, Home và các tab block. Hiện tên workspace và tên block ở nơi thao tác, kể cả khi tách tab. |
| [Cognex – ToolBlock](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/adding-vision-tools.htm) và [liên kết nhiều block](https://docs.cognex.com/vpromx_1000/web/en/visionpro/Content/Topics/users-guide/quickbuild/using-multiple-toolblocks.htm) | Palette thêm tool vào block hiện hành. Có lệnh chạy toàn bộ tool trong block. Ảnh đầu ra có thể chuyển tiếp sang block khác. | Giữ lệnh chạy block riêng. Cần cho biết chạy một block có thể dùng dữ liệu từ lần chạy trước của block nguồn. |
| [MVTec MERLIC – menu](https://www.mvtec.com/doc/merlic/26.10/manual/en-us/Content/Creator/User_interface_creator/menu_bar_creator.html) | Lệnh chạy một lần, chạy liên tục và mở Frontend tách biệt. F5 chạy liên tục, F6 chạy một lần. | Giữ phím VisionKit để tránh đổi thói quen. Hiện F5 bên cạnh lệnh chạy một lần vì ý nghĩa khác MERLIC. |
| [MVTec – Tool Workspace](https://www.mvtec.com/doc/merlic/26.10/manual/en-us/Content/Creator/User_interface_creator/tool_workspace.html) | Các thao tác xem và chọn ROI nằm cạnh ảnh. Hướng dẫn có thể thu gọn. | Đặt Draw region sát ảnh, giữ tọa độ trong Tool setup. Gom tùy chọn lớp vẽ vào Graphics. |
| [MVTec – Tool Flow](https://www.mvtec.com/doc/merlic/26.10/manual/en-us/Content/Creator/User_interface_creator/tool_flow.html) và [Tool Library](https://www.mvtec.com/doc/merlic/26.10/manual/en-us/Content/Creator/User_interface_creator/tool_library.html) | Tìm kiếm trong luồng đang có và duyệt thư viện là hai công việc khác nhau. | Giữ danh sách trình tự. Cho tìm theo tên bước trong block dài. Mở thư viện khi thêm tool ở chế độ gọn. |

## Kiểm tra giao diện trước khi thay đổi

Dựng WPF từ mã hiện tại ở 96 DPI, dùng vùng nội dung bên trong cửa sổ. Một block gồm Image source và Blob, ảnh nominal.png của mẫu Flange 720 × 480, chế độ Overlay, mở Tool Palette và Last run. Không dùng camera. Các số sau đo trên ảnh kết xuất, chưa đo với người vận hành hoặc trên màn hình DPI cao.

| Vùng nội dung | Chiều cao khung ảnh thực | Tỷ lệ Fit hiển thị |
| --- | ---: | ---: |
| [1425 × 792](studio/workspace-1425.png) | 284 px | 89% |
| [1345 × 690](studio/workspace-1345.png) | 212 px | 66% |
| [1000 × 690](studio/workspace-1000.png) | 212 px | 66% |
| [845 × 542](studio/workspace-845.png) | 69 px | 22% |

Trên khung hẹp nhất, tùy chọn Blob xuống hai dòng. Chế độ ảnh, hệ tọa độ, các lớp vẽ và thanh zoom cùng chiếm 123 px phía trên ảnh. Người dùng phải cuộn để thấy Threshold. Logic trong ToolBlockEditor.Layout.cs chuyển vị trí bảng theo chiều rộng, chưa xét chiều cao ảnh còn lại.

![Hiện trạng trên cửa sổ nhỏ](studio/workspace-845.png)

## Đề xuất theo thứ tự ưu tiên

1. **Làm rõ thao tác dừng.** MainWindow.Studio.cs xử lý Shift+F5 bằng cách hủy lượt workspace. ToolBlockEditor.xaml.cs dùng nút Stop block riêng khi Repeat. Khi block chạy lặp, hiển thị tên block đang chạy ở hàng trên và đường dẫn tới nút dừng tương ứng. Nếu chỉ một lượt chạy, đề xuất Shift+F5 dừng đúng lượt đó. Nếu nhiều block độc lập cùng chạy, phải chỉ rõ đối tượng trước khi dừng. Giữ nút dừng trong tầm nhìn cả khi chuyển tab. Đây là dừng xử lý phần mềm.
2. **Giảm số hàng phía trên ảnh.** Giữ Input, Gray và các chế độ đúng với tool. Gom Boundary, Box, Center vào Graphics. Đưa tọa độ và mức zoom xuống thanh dưới ảnh. Bên phải ưu tiên Draw region và thông số xử lý, thu hướng dẫn sau lần đầu. Khi chiều cao ảnh sắp xuống dưới 200 px, đề xuất thu bảng kết quả thành hàng tab có số lượng, mở lại bằng một lần nhấp và giữ cảnh báo lỗi luôn hiện.
3. **Phân biệt tệp và phạm vi.** Save trên cùng lưu workspace như Ctrl+S. Đổi Open và Save của block thành menu Block files với tên lệnh đầy đủ. Run block xử lý block đang chọn, Run set duyệt ảnh của block, Run tool nằm cạnh tên tool. Đưa Cycle image sets vào tùy chọn Continuous. Khi chạy liên tục, luôn hiện chế độ nguồn và trạng thái đang chạy.
4. **Thu gọn có lựa chọn.** Trên màn hình rộng giữ Project / Tool Palette, Sequence, ảnh, Tool setup và kết quả. Khi hẹp, mở Project và Add tool theo nhu cầu. Với block ngắn có thể dùng dải bước ngang. Với nhiều liên kết giữ cách mở lại Sequence đầy đủ, gồm cổng vào và ra. Giữ Operator tách khỏi màn hình chỉnh sửa.

![Minh họa đề xuất cho cửa sổ nhỏ, chưa triển khai](studio/workspace-compact-proposal.png)

Bản minh họa dùng lại ảnh đầu vào đã tô từ bản dựng lớn. Chiều cao phần ảnh dự kiến khoảng 292 px. Đây là mục tiêu bố cục, chưa phải kết quả đo sau triển khai. Đổi lại, người dùng cần mở bảng khi xem chi tiết từng bước.

## Kiểm tra khi triển khai

- Chạy riêng một block trong workspace hai block, sau đó chạy cả workspace. Phân biệt được phạm vi, nguồn ảnh và kết quả cũ của block còn lại.
- Thử Repeat, Continuous và đổi tab khi đang chạy. Xác nhận nút dừng và phím tắt tác động đúng phạm vi, không tạo lượt chạy chồng nhau.
- Mở đồng thời hai block, lưu workspace rồi lưu riêng một block. Kiểm tra tên và loại tệp trước khi ghi.
- Chạy Blob ở bốn kích thước trên với tỷ lệ hiển thị 100%, 125% và 150%. Đổi Binary, Mask, Overlay, vẽ ROI rồi mở bảng lỗi. Kiểm tra ảnh không nhảy vị trí và có thể mở lại các bảng đã ẩn.
