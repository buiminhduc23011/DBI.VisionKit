# Recipe và runtime

Recipe là snapshot có schema version, ID và revision, danh sách node, liên kết cổng, asset và bố cục. Runtime kiểm tra schema, ID, kiểu và đơn vị cổng, input bắt buộc và chu trình trước khi chạy. Mỗi node được thực thi tối đa một lần; fan-out chia sẻ kết quả trong cùng run. If chỉ kích hoạt nhánh đã chọn; nhánh còn lại có trạng thái Skipped. Faulted hoặc Cancelled không được chuyển thành OK.

Ghi recipe và asset thành một đơn vị trên cùng volume, dùng tệp tạm và thay thế bản đích sau khi ghi hoàn tất. Khi lưu thất bại, bản đã lưu trước đó vẫn dùng được. Import preset cũ sang tệp mới; ưu tiên danh sách ROI, sau đó dùng ROI đơn nếu danh sách trống và UseRoi bật; remap ID trùng và báo ánh xạ.

Schema version 1 lưu asset trong cùng tài liệu recipe dưới dạng byte được mã hóa JSON; ID asset là khóa ổn định. Thiết kế yêu cầu các tham số riêng của node lưu theo ID node, không theo tên hiển thị; các giá trị JSON được lưu độc lập theo node. Khi mở, phiên bản không hỗ trợ phải báo lỗi trước khi thay recipe đang dùng. Nếu ghi thất bại trước khi thay tệp đích, giữ nguyên tệp cũ và có thể thử lưu lại; đường lỗi này còn cần kiểm thử.

Mỗi node có `Parameters` là đối tượng JSON độc lập, được lưu cùng node và giữ nguyên kiểu giá trị khi mở lại. Node cùng loại không chia sẻ cấu hình; asset vẫn nằm trong cùng tệp recipe.

Import preset nhận đường dẫn nguồn, đường dẫn recipe mới và typeId do người dùng chọn. Danh sách ROI được giữ trước; nếu danh sách rỗng và UseRoi bật thì chuyển ROI đơn thành một vùng. ID trùng được cấp lại và trả bảng ánh xạ theo thứ tự vùng. Không sửa tệp nguồn hoặc ghi đè tệp đích đã tồn tại.

Runtime cố định snapshot recipe trước run, kiểm graph rồi chạy theo thứ tự phụ thuộc. Mỗi output có trạng thái Available hoặc Skipped; input bắt buộc không có output khả dụng làm node Skipped. `If` phát giá trị vào đúng một trong hai cổng `true`/`false`; `Merge` nhận nhánh khả dụng. Lỗi và hủy giữ trạng thái riêng trong kết quả run.

Merge có thể được host đăng ký cho từng kiểu cổng và đơn vị cụ thể; validator vẫn từ chối kết nối sai kiểu hoặc sai đơn vị. Node dùng typeId ổn định tương ứng với kiểu đã đăng ký.

Đường Blob kế thừa được đăng ký tại host bằng factory; cổng `frame` nhận frame được mượn trong lượt, `count` trả số contour. Tham số được deserialize riêng cho từng node. Lỗi từ tool kế thừa trở thành Faulted và ảnh xử lý tạm được giải phóng sau khi trích dữ liệu.

`RunAsync(recipe, frame, token)` sao chép frame khi bắt đầu, chụp snapshot recipe và truyền ảnh tới node `dbi.frame`. Kết quả chứa runId, frameId, recipeId và revision của snapshot; caller đóng kết quả để giải phóng bản sao ảnh. Caller vẫn sở hữu frame đầu vào. Các node trong cùng lượt mượn cùng frame snapshot.

Tool cần mẫu/hiệu chuẩn nhận asset từ context của lượt chạy. Context đọc bản snapshot theo ID và trả bản sao byte để tool không thay đổi asset của lượt hoặc recipe đang sửa.
