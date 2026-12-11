# DBI VisionKit — đặc tả Studio và SDK thị giác máy

**Bản làm việc ngày 11/12/2026.** Phạm vi đã xác nhận gồm SDK .NET và Studio ngang ưu tiên, canvas nối cổng có kiểu, điều kiện/ghép kết quả OK/NG, màn kỹ sư và màn vận hành chuẩn, tool do DBI phát hành. Bản đầu có camera Hikrobot MVS, import ảnh/video, định vị phôi dịch chuyển và xoay, đo mm trên mặt phẳng đã chuẩn, tiền xử lý, Blob, Pattern, Caliper, hình học, Barcode và OCR/so chữ. Bài mẫu xuyên suốt là định vị rồi đo kích thước 2D. Tên API và cách phân DLL là đề xuất kỹ thuật để duyệt. [Cơ sở nghiên cứu](product-research.md)

## Một bài kiểm do kỹ sư tự lắp

```mermaid
flowchart LR
  A["Camera MVS / ảnh / frame video"] --> B["Pattern tìm vị trí và góc"]
  B --> C["Gắn vùng theo phôi"]
  C --> D["Caliper tìm cặp cạnh"]
  A --> D
  D --> E["Đổi hai điểm sang mm và đo"]
  C --> F["Đọc QR trong vùng đã vẽ"]
  A --> F
  E --> G["So dung sai"]
  F --> H["So số lượng và nội dung tem"]
  G --> I["Ghép phán định OK / NG"]
  H --> I
  I --> J["Màn công nhân và bảng kết quả"]
```

Kỹ sư chọn bước bất kỳ trên sơ đồ để xem ảnh, giá trị ở từng cổng và overlay của bước đó. Hai nhánh có thể cùng dùng một ảnh đã chụp. Khi chạy thử bằng video, cả hai nhánh cùng nhìn đúng frame đang chọn.

## Chu trình của một bài kiểm

| Bước | Người dùng làm gì | Studio cần hiển thị hoặc lưu gì | Điều kiện nghiệm thu |
|---|---|---|---|
| Lập bài | Tạo công thức mới, chọn camera theo serial hoặc chọn một ảnh đã chụp để dạy mẫu. | Tên công thức, bản sửa đang mở, thông tin ảnh, nguồn và cấu hình camera. | Hai camera cùng model phân biệt được theo serial. Có thể mở công thức cũ khi camera đang ngắt để xem lại bài. |
| Dạy | Chụp ảnh chuẩn, vẽ ROI (vùng quan tâm) trên ảnh, cắt mẫu, đặt gốc vật, vẽ dải đo, đặt chiều tìm cạnh, nhập chuẩn và dung sai. | Ảnh tham chiếu, hình mẫu, hệ tọa độ gắn với mỗi ROI, hai đầu dải đo và đơn vị. | Đóng và mở lại khôi phục đúng mẫu, từng ROI và hướng quét. Zoom hoặc co giãn cửa sổ giữ nguyên tọa độ ảnh. |
| Soạn | Từ thư viện kéo một công cụ thành một bước được đặt tên. Ví dụ hai Caliper đo hai bề rộng khác nhau. | Mỗi bước có định danh ổn định, cấu hình riêng, cổng vào/ra và trạng thái. Hai instance dùng được cùng một loại tool. | Chỉnh dải đo A không tác động dải B. Đổi tên hay di chuyển node giữ nguyên liên kết. |
| Kiểm tra trước chạy | Kiểm tra nguồn ảnh, liên kết, cặp kiểu và đơn vị, mẫu tham chiếu, dung sai, ngữ cảnh hiệu chuẩn. | Lỗi trỏ tới bước, cổng hoặc trường cấu hình, có thao tác chọn đúng vị trí lỗi. | Thiếu mẫu hoặc nối chuỗi mã vào cổng khoảng cách mm báo đúng lỗi trước khi phát lệnh chụp. |
| Chạy thử | Chạy một bước trên đầu vào đã có, chạy đến bước đang chọn, chạy toàn bài, hủy và chạy lại cùng ảnh. | Xem ảnh trước/sau, ROI, dữ liệu thô, thời gian từng bước, ID lần chạy. Nếu đổi một tham số, kết quả hạ nguồn cũ mang trạng thái cần chạy lại. | “Chạy lại ảnh này” không phát trigger mới. Bấm dừng giữa hai bước không phát kết quả đạt từ lần chạy trước. |
| Vận hành | Chọn bản công thức đã lưu, kích chụp, xem kết luận và lý do. | Giá trị, giới hạn, đơn vị, overlay, lỗi camera, cảnh báo cấu hình, thời gian lấy ảnh và xử lý tách riêng. | Chi tiết quá dung sai hiển thị NG kèm giá trị. Camera mất kết nối hiển thị lỗi thu ảnh, không có phép đo mới. |
| Bàn giao | Mở cùng công thức từ chương trình C# và dùng ảnh gốc đã ghi. | Cùng danh tính recipe, tool, phiên bản, kết quả có kiểu và thông tin chẩn đoán. | So sánh các giá trị có nghĩa trên cùng ảnh; loại khỏi phép so sánh đồng hồ chạy và ID mới sinh. |

## Công thức, hệ tọa độ và phán định

- **Công thức (recipe)** là định nghĩa có phiên bản cho một bài kiểm. Bản lưu chứa schemaVersion, recipeId, danh sách bước với typeId và instanceId, tham số của từng bước, liên kết cổng và tham chiếu đến mẫu/hiệu chuẩn. Vị trí node và trạng thái thu phóng thuộc phần bố trí. Dữ liệu lần chạy lưu riêng. Tải bản đang sửa thất bại phải cho mở lại bản lưu trước đó.
- **Ảnh** mang kích thước, kiểu pixel, nguồn, frameId và thời điểm lấy ảnh nếu có. Mọi kết quả hình học ghi tên hệ tọa độ. Định nghĩa cho v1: pixel có tâm ở tọa độ nguyên, gốc ở tâm pixel trên trái, X tăng sang phải, Y tăng xuống. Hộp pixel nguyên biểu diễn biên trái/trên tính vào vùng, biên phải/dưới loại ra. Khi dạy mẫu, ghi anchor trong ảnh mẫu. Lúc chạy, định vị trả phép biến đổi từ tọa độ theo vật về ảnh hiện tại.
- **ROI** lưu hình học theo hệ được chọn. Vùng cắt phải giữ offset về ảnh gốc. Chọn nhiều vùng phải hiển thị và trả kết quả gắn từng regionId. Hai ROI chồng nhau có thể cho hai phép đo có chủ ý. Vùng trống không được biến thành lần chạy toàn ảnh. Với phép đo cần đầy đủ dải quét, vùng vượt ảnh trả nguyên nhân thiếu vùng quan sát.
- **Tách dữ liệu khỏi kết luận.** Tool trả dữ liệu và trạng thái. Bước phán định so giá trị với giới hạn cùng đơn vị. Với hai giới hạn do kỹ sư nhập, đề xuất hai đầu đều tính đạt. Thiếu đặc trưng có thể dẫn tới NG nếu quy trình kiểm sự hiện diện quy định rõ. Lỗi SDK, thiếu model, hủy hoặc chưa đo phải có dấu hiệu riêng. Giá trị thiếu không được biến thành số 0.
- **Hợp đồng SDK đề xuất.** Host đăng ký tool, đọc recipe, validate rồi chạy với frame hoặc nguồn chụp; kết quả gồm recipe revision, frameId, stepId, state, outputs, elapsed và diagnostic. Đóng lần chạy giải phóng bộ đệm do runtime sở hữu. Tool mượn ảnh trong thời gian thực thi; nếu giữ ảnh qua lời gọi phải sở hữu bản sao. Hai job khác công thức có thể dùng chung mô tả tool nhưng phải tách trạng thái template, engine OCR và camera session.

## Thư viện công cụ bản đầu

Mỗi hàng là một hành vi để người dùng chọn hoặc cấu hình trong Studio. Nhiều tool có thể đóng chung một DLL. Cột nghiệm thu dùng ảnh/giá trị có đáp án đã biết. Ngoại quan chuyên biệt, AI và giao thức PLC là các hướng có thể bổ sung sau phạm vi nền 2D đã chọn.

| Tool/nghiệp vụ | Đầu vào và tham số dạy | Đầu ra có kiểu | Khi thiếu/sai và cách nghiệm thu |
|---|---|---|---|
| Camera Hikrobot | Thiết bị, trigger, định dạng và các tính năng model cho phép | Frame, serial, frameId, thời điểm, thông số đang áp dụng | Phân biệt không tìm thấy, bận, mất kết nối, hết thời gian chờ và frame hỏng. Chụp lại sau reconnect phải tạo lần mới. |
| Đọc ảnh và video | Ảnh tĩnh, danh sách ảnh hoặc đường dẫn video, frame đang chọn | Frame, ID asset, số thứ tự frame; timestamp nguồn nếu tin cậy | Mở ảnh hỏng, phát đến EOF, tua về khung trước rồi chạy lại. Đối chiếu pixel của frame chọn với lượt giải mã tuần tự của cùng clip. |
| Tiền xử lý | Frame/ROI, chuyển xám, Gaussian blur, ngưỡng cố định hoặc thích nghi, đảo sáng tối | Ảnh hoặc mask, hệ tọa độ và kích thước | So với ảnh chuẩn có vùng trắng/đen và biên. Ảnh đầu vào không bị đổi tại chỗ. |
| ROI và mask | Rect, rect xoay, tròn, ellipse, polygon. Danh sách Include/Exclude theo ảnh hoặc theo vật | Region hoặc mask và ánh xạ về ảnh gốc | Dịch vùng khỏi gốc, vùng sát mép, rỗng và ngoài ảnh. So vị trí overlay với tọa độ của hình vẽ gốc. |
| Định vị mẫu | Frame, mẫu có chi tiết phân biệt, anchor, vùng tìm, miền tư thế và tiêu chí điểm | Vị trí anchor, góc quay, score kèm phương pháp, vùng khớp, transform | Mẫu phẳng bị từ chối khi train. Ảnh trống hoặc mẫu ngoài miền trả lý do. Test có phần nhiễu và vật ở ngoài ROI. |
| Gắn hệ tọa độ theo vật (fixture) | Tư thế tìm thấy, vùng đo đã dạy | ROI/dải đo được biến đổi trong frame hiện tại | Dịch vật trên ảnh làm dải đo đi theo cùng lượng. Khi xoay phôi, kiểm cả góc và chiều trục. Mất định vị làm bước phụ thuộc không chạy. |
| Caliper tìm cặp cạnh | Dải quét, hướng, polarity của cạnh trước/sau, tiêu chí cường độ và chọn cặp | Hai điểm, độ mạnh cạnh, khoảng cách px, hình overlay dải quét | Dải có một, hai hoặc nhiều cạnh. Ảnh có bóng ở xa bắt lỗi lấy cạnh đầu/cuối toàn dải. Đảo chiều quét phải đổi thứ tự điểm phù hợp. |
| Hình học 2D | Hai điểm cùng hệ tọa độ, hoặc các kết quả cạnh | Khoảng cách, điểm đầu/cuối và đơn vị | Đổi thứ tự hai điểm giữ nguyên độ dài. Khác hệ cần transform tường minh. Kiểm cả điểm–đường, góc, tâm và đường kính như bảng phép đo chi tiết bên dưới. |
| Hiệu chuẩn và đổi đơn vị | Thông tin chuẩn đo, quan sát ảnh, mô hình hiệu chuẩn được chọn, ID cấu hình thu ảnh | calibrationId, phép ánh xạ px→mặt phẳng mm, sai số kiểm bằng chuẩn độc lập | Không xuất mm nếu calibration không áp dụng cho cấu hình ảnh. Kiểm trên chuẩn chưa dùng lúc fit. Dung sai cơ khí và sai số đo được ghi riêng. |
| Blob/đếm | Mask hoặc ảnh với cấu hình ngưỡng, ROI, diện tích min/max | Danh sách contour, bbox, tâm, diện tích contour px², perimeter px, circularity, count | Ảnh trống có count=0 hợp lệ. Vật chạm biên và vật có lỗ cho kết quả theo định nghĩa contour ngoài của tool hiện có. |
| Barcode 1D/2D | Frame/ROI, tập format cần đọc, tùy chọn tiền xử lý | Danh sách mã với payload, format, vị trí, regionIds, tình trạng đọc và kết quả so nội dung | QR dương, vùng trống, mã nằm ngoài ROI, hình chỉ có điểm định vị một chiều. Kết quả hình học ghi rõ khi không đủ điểm để tạo polygon. |
| OCR và đối chiếu chữ | Frame/ROI, mô hình ngôn ngữ, polarity; bước đối chiếu nhận chuỗi kỳ vọng | Text gốc, độ tin cậy do engine trả, kết quả bằng/khác | Chữ gần giống I/l hoặc 0/O giữ nguyên trong kết quả gốc. Không có tessdata trả lỗi cấu hình. So chuỗi chính xác, các chế độ chuẩn hóa phải bật tường minh. |
| So dung sai và gộp kết quả | Giá trị có đơn vị, giới hạn thấp/cao; các phán định thành phần | Giá trị quan sát, khoảng hợp lệ, verdict, stepId dẫn tới quyết định | Kiểm đúng hai biên và hai phía ngoài biên, thiếu giá trị, đơn vị không tương thích. Quy tắc tổng hợp phải xác định trạng thái bước bị bỏ qua. |
| Ghi kết quả/phát lại | Run hoàn tất, recipe revision, ảnh gốc được chọn ghi, số đo và overlay | Bản ghi xem lại, đối chiếu được tới frame và cấu hình | Chạy hai ảnh liên tiếp rồi mở bản ghi đầu. Hình, số, trạng thái phải cùng thuộc lần đầu. Lỗi ghi phải hiện riêng. |

## Ranh giới DLL cho SDK và Studio

Các tên mới là tên đề xuất trong solution. Assembly hiện hành dùng nguyên tiền tố DBI.VisionKit.

| Assembly | API hoặc thành phần sở hữu | Phụ thuộc và vòng đời | Cách chứng minh ranh giới |
|---|---|---|---|
| DBI.VisionKit.Core.dll (đã có) | IVisionTool, VisionParameters, VisionResult cho caller hiện tại. Bổ sung kiểu mô tả tool/cổng, ảnh và tọa độ cho graph. | Tham chiếu OpenCvSharp như hiện tại. API công khai quy định rõ đối tượng nào cần Dispose. | Một host C# gọi tool cũ trên Mat; host mới phân biệt pixel, mm và chuỗi. |
| DBI.VisionKit.Runtime.dll (mới) | Mô hình recipe, kiểm tra graph, lịch thực thi, kết quả theo node, hủy, đọc/ghi recipe và liên kết asset. | Dựa trên Core và registry do host cung cấp. Không khởi tạo cửa sổ hoặc nạp MVS khi đọc recipe. | Cùng graph chạy ở host SDK không có UI và ở Studio. |
| DBI.VisionKit.Acquisition.Media.dll (mới) | Mở ảnh, danh sách tệp và video bằng ImRead/VideoCapture; lấy frame hiện tại hoặc tiếp theo; báo kết thúc nguồn. | Core + OpenCvSharp videoio. Mỗi reader sở hữu decoder riêng. Frame giao cho runtime sống độc lập sau thao tác đọc tiếp. | Cùng một recipe chạy khi không có MVS, chọn đúng frame đầu/giữa/cuối và phân biệt tệp không đọc được. |
| DBI.VisionKit.Acquisition.Hikrobot.dll (mới) | Liệt kê thiết bị, capabilities, mở/đóng session, chụp và giải phóng frame, chuyển định dạng, ánh xạ lỗi. | Cô lập managed/native SDK MVS tại adapter. Serial khóa đúng thiết bị. Trả buffer về SDK kể cả khi xử lý hủy hoặc lỗi. | Máy không có MVS vẫn dùng replay và tool; máy có camera thực chụp, ngắt và kết nối lại. |
| DBI.VisionKit.Tools.Pattern.dll (đã có) | Nạp/dạy mẫu, locator, anchor và transform theo vật. | OpenCvSharp, dữ liệu mẫu thuộc về từng instance recipe. | Hai bước Pattern trong cùng bài dùng hai mẫu độc lập. |
| DBI.VisionKit.Tools.Caliper.dll (đã có) | Dạy dải quét, tìm cạnh có hướng, chọn cặp và đo bằng px. | Core/OpenCvSharp. Nhận ROI trong hệ ảnh sau fixture; kết quả luôn cho biết hệ và đơn vị. | Dải quét theo vật trả đúng cặp ở nhiều vị trí. |
| DBI.VisionKit.Tools.Geometry.dll (mới) | Kiểu bước hiệu chuẩn, ánh xạ điểm, đo theo mặt phẳng đã chuẩn và kiểm tính tương thích của profile. | Dựa trên Core/OpenCvSharp. Hiệu chuẩn có ID và tham chiếu tới thiết lập ảnh. | Đo một chuẩn độc lập và kiểm trường hợp thay đổi thiết lập thu ảnh. |
| DBI.VisionKit.Tools.Blob.dll (đã có) | Lọc và mô tả contour, đếm, định danh ROI cho từng kết quả. | Core/OpenCvSharp; mọi hình học đổi về frame đúng một lần. | Hộp và tâm trên ROI lệch gốc trùng với ảnh nguyên. |
| DBI.VisionKit.Tools.Barcode.dll (đã có) | Decode theo format, dữ liệu đọc và điểm định vị. | Core + ZXing.Net. | Payload khớp QR đã mã hóa bằng cùng byte đầu vào; kiểm đối chứng âm. |
| DBI.VisionKit.Tools.Ocr.dll (đã có) | Nhận dạng text, confidence, kiểm tra dữ liệu ngôn ngữ. | Core + Tesseract; khai báo nơi tìm traineddata khi triển khai và quyền sở hữu engine. | Khởi chạy từ thư mục khác vẫn tìm thấy model đã cấu hình; thiếu model báo lỗi có nguyên nhân. |
| DBI.VisionKit.Tools.Inspection.dll (mới) | Tool xử lý ảnh cơ bản, so giá trị/chuỗi, phán định và tổng hợp kết quả. | Tái sử dụng helper xử lý ảnh trong VisionToolBase khi phù hợp; từng instance giữ cấu hình riêng. | Graph kết nối output thực của DLL thuật toán trực tiếp tới bước so. |
| DBI.VisionKit.UI (host WPF hiện có, Studio) | Thư viện tool, editor, viewer, bảng thuộc tính, dạy mẫu, debug và màn vận hành theo mức chọn. | Là composition root đăng ký tool/runtime/adapter. XAML và ViewModel giữ trạng thái trình bày. | Graph lưu trong Studio mở được từ ví dụ SDK không cần tham chiếu UI. |

## Minh họa dây dữ liệu

| Bước | Nhận dữ liệu từ đâu | Xuất đi đâu |
|---|---|---|
| Chụp chi tiết | Hikrobot đã chọn; replay cấp cùng Frame cho bài chạy lại | Frame → Tìm mẫu và Tìm cặp cạnh |
| Tìm mẫu | Frame, mẫu chuẩn đã dạy | Tư thế → Gắn vùng; trạng thái tìm thấy → điều kiện chạy đo |
| Gắn vùng theo vật | Tư thế và dải đo dạy trên ảnh chuẩn | Dải quét hiện tại → Tìm cặp cạnh |
| Tìm cặp cạnh | Frame gốc và dải quét | Hai điểm ảnh → Đổi tọa độ, kèm overlay để xem |
| Đổi tọa độ và đo | Hai điểm, profile hiệu chuẩn của lần chụp | Hai điểm mm → khoảng cách mm → So dung sai |
| So dung sai | Khoảng cách mm và giới hạn của bản vẽ | OK/NG cùng giá trị thực → màn vận hành và bản ghi |

Chạy trên một mặt phẳng đã hiệu chuẩn. Khi ánh xạ ảnh sang mặt phẳng có phối cảnh, đổi **từng điểm** rồi tính khoảng cách trên mặt phẳng. Nhân khoảng cách px với một hằng số chỉ thích hợp cho mô hình tỷ lệ đều đã được xác nhận trong vùng đo.

## Những lựa chọn làm thay đổi sản phẩm

**Biên bản lựa chọn.** Mục 1A, 2A, 3A, 4A, 5A và 6A đã được chủ sản phẩm chọn. Mục 7 xác nhận camera Hikrobot thật thuộc v1, có thêm ảnh và video để làm việc khi thiếu camera. Model camera, trigger cụ thể, dung sai cơ khí và chu kỳ máy chưa được cung cấp. Bảng giữ cả các phương án khác để xác định phạm vi cho bản sau.

| Mục | Phương án | Tác động khi dùng tại máy và chi phí thay đổi |
|---|---|---|
| 1. Trình soạn thảo | A. Canvas nối cổng có kiểu. B. Danh sách kéo để sắp thứ tự và chọn nguồn theo trường. C. Cả hai cùng chỉnh một graph. | Canvas diễn đạt một vị trí cấp cho hai Caliper. Danh sách dễ theo dõi bài tuyến tính. Hai chế độ cần đồng bộ sửa/xóa, Undo và lựa chọn node giữa hai màn. Nên chốt trải nghiệm trước khi viết editor. |
| 2. Điều khiển luồng | A. Điều kiện, nhánh, gom kết quả. B. Thêm lặp có danh sách đầu vào hữu hạn và quy trình con. C. Thêm thực thi song song và đồng bộ nhiều camera. | B phải quy định lỗi ở một phần tử, chữ ký cổng của chương trình con và trace theo từng lượt. C thêm quan hệ giữa các frame, thứ tự kết quả và cách kết thúc khi một camera chờ. Có thể đưa B/C vào bản sau nếu schema định danh bước và cổng ổn định. |
| 3. Giao diện vận hành | A. Màn thiết kế và màn vận hành chuẩn. B. Thêm HMI tự bố trí widget để khách tạo màn riêng. C. Một màn kỹ thuật chung. | A giúp công nhân chạy đúng bài. B thêm kho widget, binding có kiểu, phiên bản layout và preview. C triển khai nhanh nhưng người vận hành có thể sửa nhầm thông số. Có thể bổ sung designer sau. |
| 4. Mức mở của SDK | A. Ứng dụng khách gọi công cụ DBI. B. Khách viết thêm DLL tool. C. Thêm script tại máy. | API plugin phải có version, ví dụ plugin, chẩn đoán phụ thuộc và chính sách tương thích. Script thêm trình sửa, debug và quy tắc truy cập tài nguyên. Khi đã giao API cho khách, đổi chữ ký có chi phí nâng cấp cho từng khách. |
| 5. Quang học và định vị | A. Phôi tịnh tiến và xoay trên mặt phẳng đã chuẩn. B. Chỉ tịnh tiến, tỷ lệ đều. C. Thêm biến dạng phối cảnh và méo ống kính. | A phục vụ nhiều gá 2D. B giảm công dạy và kiểm nhưng dải đo sai chỗ khi phôi xoay. C cần chuẩn, nhiều ảnh, tài sản hiệu chuẩn và kiểm sai số theo trường nhìn. Tất cả cần xác minh độ chính xác trên máy thực. |
| 6. Độ rộng thư viện | A. Nền 2D, đọc mã và đối chiếu chữ. B. Thêm ngoại quan bằng ảnh chuẩn/màu/khuyết. C. Thêm chạy mô hình AI. | B cần bộ ảnh lỗi và mẫu tốt đại diện từng loại sản phẩm. C cần định dạng model, tiền–hậu xử lý, nhãn, phiên bản, dữ liệu nghiệm thu và thiết bị chạy. Có thể giao từng nhóm độc lập khi API tool đã ổn. |
| 7. Bàn máy nghiệm thu | Ghi model/serial, giao tiếp, phiên bản SDK, trigger, khổ ảnh cần dùng, chuẩn kích thước–dung sai và thời gian cho phép; trường chưa biết ghi “chưa có”. | Thay đổi camera/ống kính hoặc mặt phẳng đặt vật có thể làm mất hiệu lực hiệu chuẩn. Dùng ảnh tổng hợp để kiểm logic, ảnh thật để đo độ lặp, sai số và thời gian chu kỳ. |

### Những lựa chọn có thể mở tiếp trong workshop

| Chủ đề | Các mức có thể chọn | Ví dụ tác động nhìn thấy được |
|---|---|---|
| Gỡ lỗi | Chạy từng bước và xem cổng → thêm breakpoint/watch và chạy tới node → thêm so hai lần chạy | Dừng ngay trước bước đo để xem pose hoặc so cùng frame trước và sau khi thay ngưỡng. |
| Mô hình triển khai | Studio và SDK desktop → thêm Runtime chạy không người đăng nhập → thêm dịch vụ quản lý nhiều trạm | Khi máy khởi động lại, quyền mở camera, tự chạy công thức và hành vi sau mất điện cần nghiệm thu riêng. |
| Tích hợp nhà máy | SDK nhận kết quả → xuất tệp/sự kiện → PLC/IO và MES theo giao thức được chọn | Phải định nghĩa khi nào một kết quả đã được bên nhận xác nhận và khi nào có thể phát lại. |
| Quy trình phát hành công thức | Lưu cục bộ → bản nháp và bản chạy có lịch sử → phân quyền duyệt và phân phối cho nhiều trạm | Có thể chỉ ra recipe nào đã đo lô hàng hôm qua và quay về bản đó. |
| Lưu bằng chứng | Số liệu → ảnh NG + metadata → ảnh toàn bộ lượt chạy | Ảnh 100% cần dung lượng và thời gian giữ dựa trên lưu lượng đo được. Lỗi đầy ổ đĩa cần trạng thái riêng. |
| Hệ sinh thái DBI | Studio độc lập → nhúng editor/viewer vào ứng dụng DBI → dùng shell/đăng nhập/catalog chung | Quyết định bên sở hữu cửa sổ, phát hành plugin và giữ tương thích giữa các sản phẩm. |
| Giao diện ngôn ngữ | Tiếng Việt, tiếng Anh hoặc song ngữ | Nhãn tool có thể dịch. typeId, đặc tả cổng và ID chẩn đoán phải ổn định khi đổi ngôn ngữ. |
| Nền tảng .NET khách hàng | Giữ target cho caller .NET 8, triển khai Studio trên .NET LTS còn hỗ trợ; hoặc chuyển cả SDK và Studio lên LTS hiện hành | Repo target .NET 8 và runtime OpenCV Windows. Microsoft ghi .NET 8 kết thúc hỗ trợ 10/11/2026. Nếu có ứng dụng khách chỉ dùng .NET Framework cần xác minh riêng trước khi cam kết. [Chính sách hỗ trợ .NET](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) |

## Canvas và quy tắc thực thi đã chọn

| Hành động trên canvas | Hành vi quan sát được |
|---|---|
| Thả tool từ thư viện | Tạo instance mới, tên hiển thị có thể đổi, có cổng vào/ra theo descriptor ổn định. Kéo hai Caliper tạo hai bộ tham số. |
| Kéo dây | Cổng nguồn được nối nhiều đích. Với input vô hướng chỉ một output được phép cấp dữ liệu; thay dây là một thao tác có Undo. Đích không khớp kiểu/đơn vị hiển thị lý do. |
| Xóa hoặc sao chép | Xóa node gỡ các dây liên quan trong cùng thao tác. Undo khôi phục cả node lẫn dây. Nhân bản sao chép cấu hình và cấp ID mới; các nguồn dùng chung như ảnh mẫu lưu qua tham chiếu bất biến. |
| Sắp xếp | Kéo node, zoom và pan chỉ thay bố trí. Thứ tự thực thi phụ thuộc quan hệ dữ liệu/điều kiện. Runtime từ chối vòng dây với tên các node tạo chu trình. |
| Điều kiện | Nút If nhận Boolean từ công cụ so sánh hoặc kiểm sự hiện diện. Chỉ kích hoạt nhánh được chọn. Nhánh còn lại mang Skipped với lý do; tool có tác dụng phụ trong nhánh đó không được gọi. |
| Ghép | Merge nhận giá trị từ nhánh đã chọn, cùng kiểu và đơn vị. All/Any tổng hợp phán định ở các nhánh cùng chạy. Cổng bắt buộc bị thiếu đưa bước vào trạng thái chưa đánh giá; không tự điền số hoặc chuỗi rỗng. |
| Sửa khi đang chạy | Run giữ bản snapshot của graph, tham số, template và calibration. Sửa trong editor tạo draft cho lần tiếp theo. Kết quả cũ hiển thị cùng revision cũ; hủy phải giải phóng tài nguyên qua đường hoàn tất chung. |

Trạng thái bước đề xuất là Pending, Running, Completed, NoFeature, Skipped, Faulted và Cancelled. Verdict cuối có OK, NG hoặc Undetermined (không thể kết luận). Công thức có thể quy định “không có vật” là NG bằng cách rẽ trên đầu ra Found; một Faulted từ camera, thiếu hiệu chuẩn hay lỗi decoder kết thúc lượt với chẩn đoán. Trong một run bị hủy, Studio vẫn cho xem các bước đã hoàn tất. Sự kiện hủy không thay đổi lịch sử các run đã lưu.

### Giao diện công khai dự kiến cho host C#

| Điểm vào | Trách nhiệm và kết quả | Lỗi cần phân biệt |
|---|---|---|
| ToolCatalog.Describe(typeId) | Mô tả tên, phiên bản, tham số dạy, input/output, đơn vị và các dạng overlay của tool DBI. Studio và sample dùng chung danh mục. | ToolTypeUnavailable hoặc phiên bản không tương thích. |
| RecipeStore.Load / Save | Đọc/ghi graph và asset có phiên bản, bảo toàn bản lưu trước nếu ghi lỗi. Layout là phần độc lập với kế hoạch chạy. | SchemaRevisionUnsupported, AssetMissing, InvalidReference, SaveFailed. |
| VisionRuntime.Validate(recipe, catalog) | Trả danh sách diagnostic có stepId/portId; kiểm cấu trúc, kiểu, đồ thị và tham chiếu. Kiểm khả năng camera thực khi bind nguồn. | Cycle, IncompatiblePort, UnitMismatch, MissingRequiredInput. |
| IFrameSource (ảnh, video, Hikrobot) | SourceProfile mô tả khả năng; cung cấp một frame do caller sở hữu sau khi nhận, kèm định danh và không gian pixel. Media có Seek/Next tùy nguồn, camera có Trigger theo capabilities. | EndOfSource, DecodeError, DeviceBusy, Disconnected, UnsupportedFeature. |
| VisionRuntime.RunAsync(recipe, frame, token) | Chạy đúng một lượt trên frame đã giao. Khi chọn run từ camera hoặc video, host lấy frame qua IFrameSource rồi gọi cùng hàm. Trả kết quả theo step, hình học, diagnostic và verdict. | Cancelled, ToolFault hoặc NoFeature trong kết quả. Mất nguồn trước khi có frame là lỗi thu ảnh được ghi ở host. |

### Bố trí Studio

- **Màn kỹ sư.** Thư viện bên trái gom theo Nguồn ảnh, Tiền xử lý, Định vị, Đo, Nhận dạng và Logic. Giữa là canvas. Khi chọn node, bảng thuộc tính hiển thị cổng, tham số theo công cụ và đơn vị. Viewer cho chọn ảnh gốc, ảnh sau xử lý, vector overlay và ROI dạy. Vùng debug cho chọn lượt chạy, bước, giá trị từng cổng và lỗi. Kéo template/ROI trong viewer phải quy đổi được sau pan/zoom và khi ảnh hiển thị có lề.
- **Màn công nhân chuẩn.** Chọn công thức đã lưu, chọn nguồn đã cấu hình, Start/Stop hoặc Single Shot, xem trạng thái kết nối, giá trị thực, giới hạn, màu và chữ OK/NG, ảnh kèm dấu vị trí lỗi. Khi lỗi nguồn, hiển thị nguồn và nguyên nhân với thao tác kết nối/mở lại. Cấu hình tool được sửa từ màn kỹ sư. Việc tách hai màn là quy tắc tương tác; cơ chế xác thực người dùng là quyết định triển khai riêng.
- **Recipe và preset cũ.** Tạo recipe mới từ preset cũ bằng cách chọn tool đích (JSON cũ chỉ lưu tham số). Ưu tiên danh sách ROI được lưu; nếu danh sách vắng/rỗng và UseRoi bật thì lấy tọa độ ROI đơn. Giữ thứ tự, tên và hình học; nếu ID cũ trùng, remap kèm bảng ánh xạ. Xuất sang tệp mới và bảo toàn bản gốc. Reset/Undo không xóa revision đang vận hành.

## Camera, ảnh và video

| Nguồn/chế độ | Luồng thao tác | Yêu cầu tại biên |
|---|---|---|
| Camera MVS thực | Refresh → chọn serial/giao tiếp → Open → xem capabilities → chọn trigger, phơi sáng, gain và pixel format cho phép → Single Shot/thu frame → Stop/Close. Cho biết giá trị thiết bị thực sự chấp nhận. | Phân biệt chưa cài runtime, thiết bị bận, trigger không hỗ trợ, thiết bị không phản hồi, mất camera giữa lượt và pixel format chưa chuyển được. Không chụp bù tự động sau trigger có kết quả không xác định. |
| Khả năng theo model | Lấy trạng thái đọc/ghi, đơn vị, min/max/increment và enum từ camera cho tính năng có mặt. Các ứng viên bao phủ GigE/USB, free run, software trigger, line trigger, Mono8, họ Bayer và ảnh màu theo khả năng SDK/model. | Chỉ bật lựa chọn đã truy vấn và đã có đường chuyển đổi kiểm được. Ghi raw pixel type, stride/padding, kích thước và metadata thực. Khi thiếu timestamp phần cứng, ghi riêng đồng hồ host; tuyệt đối tránh gán nhãn là thời điểm exposure. |
| Ảnh và thư mục ảnh | Mở ảnh, có preview, chọn làm ảnh dạy, chọn ROI, chạy một lượt; danh sách file có thứ tự hiển thị và mỗi mục có trạng thái. | Giữ tên asset, kênh, kích thước và trạng thái decode riêng. File sau bị hỏng không ghi đè kết quả file trước. |
| Video | Mở bằng decoder hiện có, chọn frame để dạy, xem frame trước/sau, chạy lại cùng frame. Frame index trong SDK đếm từ 0. Capture nguồn trước khi chạy tool để tránh nhảy sang khung mới khi debug. | Seek phải cho frame đúng với giải mã tuần tự; có thể lùi về đầu và giải mã đến frame yêu cầu khi backend không bảo đảm seek đúng. Nếu tổng frame/timestamp không tin cậy, hiển thị chưa xác định. Clip rỗng/hỏng báo lỗi. EOF hợp lệ kết thúc lượt đọc. [OpenCV videoio](https://github.com/opencv/opencv/blob/4.11.0/modules/videoio/include/opencv2/videoio.hpp) |
| Phát lại trên máy không có camera | Studio mở recipe từng dùng camera, kỹ sư gán ảnh/video vào nguồn frame cho phiên thử. Vùng dạy và tham số thuật toán vẫn theo bản recipe đã lưu. | Gắn nhãn nguồn Replay trên màn và trong trace. Kiểm profile ảnh trước khi xuất mm; ảnh khác kích thước hay thiết lập hình học chưa xác nhận chỉ được đo px hoặc báo calibration không phù hợp. |

Để kiểm quang học, biên bản trạm ghi model và serial, phiên bản MVS, lens, cách gá khoảng cách làm việc, độ phân giải/ROI/binning, nguồn sáng, trigger, chuẩn vật lý, dung sai và số liệu đo lặp từng vị trí. Kết luận tốc độ và sai số gắn với cấu hình đã đo. Chưa có model camera hoặc bộ ảnh thực tế do chủ sản phẩm cung cấp.

## Vùng đọc do kỹ sư vẽ trên ảnh

**Phạm vi đã chọn.** Editor cho vẽ chữ nhật, chữ nhật xoay, hình tròn, ellipse và đa giác. Một tool được gán nhiều vùng đọc (Include) và nhiều vùng loại trừ (Exclude). ROI được dùng cho QR/Barcode, OCR, Blob, tìm mẫu và các bước nhận vùng. Dải quét Caliper là một hình có chiều và hướng tìm cạnh.

| Thao tác | Đặc tả cần triển khai và kiểm |
|---|---|
| Tạo và chỉnh hình | Chọn loại hình, vẽ trực tiếp trên ảnh hoặc chỉnh tâm/kích thước/góc/đỉnh trong bảng thuộc tính. Chữ nhật xoay và ellipse có tay nắm xoay. Đa giác cho thêm, di chuyển, xóa đỉnh và đóng hình. Hình suy biến hoặc đa giác tự cắt báo lỗi ngay tại vùng. Esc hủy thao tác đang vẽ, Undo/Redo phục hồi hình và các liên kết. |
| Quản lý nhiều vùng | Mỗi vùng có ID, tên, vai trò Include/Exclude, không gian Frame hoặc Part, và danh sách tool dùng. Hỗ trợ chọn, di chuyển, đổi tên, nhân bản, xóa. Nhân bản tạo ID mới. Xóa vùng còn dùng cho biết node nào mất đầu vào. |
| Biểu diễn | Rect lưu x/y/w/h; Rect xoay lưu tâm, rộng/cao/góc; tròn lưu tâm và bán kính; ellipse lưu hai bán trục và góc; polygon lưu danh sách đỉnh có thứ tự. Lưu hình học ở hệ ảnh hoặc hệ vật. Vẽ lại ở màn hình qua transform của viewer, kể cả khi ảnh có lề do Stretch=Uniform. |
| Hợp và trừ vùng | Trên hệ ảnh hiện tại, mask hiệu dụng là hợp các vùng Include trừ hợp các vùng Exclude. Khi người dùng chọn rõ “Toàn ảnh”, khởi đầu bằng mask toàn frame. Khi chọn chế độ vùng nhưng tất cả Include rỗng/nằm ngoài ảnh, báo EmptyRegion. Exclude có ưu tiên tại điểm chồng. Tool được cấp cả mask và ánh xạ về frame; crop hình hộp bao chỉ là tối ưu. |
| ROI theo vật | Vẽ trên ảnh chuẩn, lưu theo Part. Khi Pattern tìm được pose, biến đổi **toàn bộ hình** gồm góc và các đỉnh. Thiếu pose thì vùng chưa xác định và tool phụ thuộc bị skip. Cho xem vùng dạy và vùng sau biến đổi bằng hai lớp có chú giải. |
| Nghiệm thu | Vẽ đa giác bao hai tem QR giống nội dung, loại tem bên phải bằng ellipse. Kết quả chỉ còn tem trái. Tắt Exclude cho hai mã có hai vị trí. Thêm Include chồng lên tem trái vẫn chỉ có một detection cho tem đó trong chế độ đọc cả frame và có thể tra tất cả regionId liên quan. Lưu/mở recipe, dịch/xoay vật, pan/zoom ảnh rồi chạy lại. |

## QR, Data Matrix và barcode nhiều mã

**Đã xác nhận** đọc nhiều mã, trả vị trí và đối chiếu nội dung. Bản đầu hỗ trợ chín format là QR tiêu chuẩn, Data Matrix, Code 128, Code 39, EAN-13, EAN-8, UPC-A, UPC-E và PDF417. Chỉ QR tiêu chuẩn nằm trong phạm vi họ QR đã chọn. Micro QR và rMQR là các biến thể có đặc tính riêng. [DENSO WAVE — các loại QR](https://www.qrcode.com/en/codes/)

| Tool/cổng | Hành vi công khai |
|---|---|
| ReadCodes | Nhận Frame, RegionSet tùy chọn, tập format hoạt động và cấu hình tiền xử lý. Cho bật theo nhóm 2D/1D hoặc chọn từng format. Trả danh sách CodeDetection, Count, trạng thái đọc và thời gian. Khi ảnh hợp lệ không chứa mã, danh sách rỗng và Count=0 cho phép nhánh “thiếu tem” hoạt động. Lỗi decoder/định dạng ảnh trả Faulted. |
| CodeDetection | Mỗi mã có detectionId trong run, frameId, format trả về, text nguyên văn, raw bytes nếu decoder thực sự cung cấp (kèm nghĩa theo format), vị trí và regionIds. Hình học nêu rõ đó là finder points, đoạn điểm 1D, polygon ước lượng hoặc vùng định vị có căn cứ. Khi cần định vị mà decoder thiếu điểm, trả trạng thái GeometryUnavailable để phán định xử lý; không vẽ bốn góc giả. |
| Đọc nhiều tem | Giữ hai instance nếu payload giống nhau ở hai vị trí. Khi cùng một tem xuất hiện qua nhiều ROI/pass, gom bằng quan hệ không gian và bằng chứng cùng ký hiệu, giữ nguồn quan sát. Nếu không đủ vị trí để phân biệt, báo AmbiguousLocation; không loại trùng theo chuỗi. Nghiệm thu với hai QR trùng payload, hai mã khác payload, ảnh nhiều loại mã và đối chứng âm. |
| MatchCode / phán định | Nhận danh sách hoặc detection theo vùng, format mong đợi, chuỗi kỳ vọng, quy tắc “có ít nhất một”, “đúng một” hoặc “tất cả” cùng số lượng mong đợi. So ordinal giữ số 0 đầu, hoa/thường, dấu cách và Unicode. Tập rỗng không được pass điều kiện “tất cả đều đúng” của bài đòi có tem. Trả từng đối tượng sai/thiếu/thừa và verdict; người dùng nối sang If/OK/NG. |
| Hiển thị và xuất | Viewer đánh số lần xuất hiện, hiển thị format/text, vùng đọc và hình học trên ảnh gốc. Bấm dòng kết quả làm nổi đúng mã; bấm overlay chọn đúng dòng. Xuất bảng có file/frame, step, format, payload và định danh vị trí. Nội dung có dấu phẩy, dấu nháy và xuống dòng phải round-trip qua bảng xuất. |
| Điều kiện kiểm | Lưu mẫu của cả chín format, mẫu xoay, hai tem giống nhau, ảnh không mã, mã ngoài vùng, vùng cắt sát ký hiệu và ảnh lẫn 1D/2D. Với UPC-A/EAN-13 phải kiểm trường hợp có số 0 đầu và chính sách theo format được chọn; nếu không thể phân biệt đáng tin, lưu format quan sát được cùng cấu hình. Thử opt-in đảo polarity trên mẫu nền tối; mức sửa lỗi của QR không phải điểm chất lượng bản in. [DENSO WAVE — error correction](https://www.qrcode.com/en/about/error_correction.html) |

Trên thư viện đang dùng, spike đọc hai QR cùng payload trả **2** bằng QRCodeMultiReader, nhưng GenericMultipleBarcodeReader trả **1**. Phủ một ellipse Exclude lên tem bên phải cho đúng **1** mã bên trái. Fixture Data Matrix sát biên không đọc được trong đường xử lý hiện tại, thêm nền sáng quanh fixture thì được “DM2048”. Đây là bằng chứng cho ca âm/dương, chưa xác nhận khả năng đọc nhiều mã hỗn hợp của DBI trên dây chuyền.

## Phép đo hình học đã chọn

| Phép | Dữ liệu dạy và đầu vào runtime | Giá trị trả về và nghiệm thu |
|---|---|---|
| Chiều rộng cặp cạnh | Dải quét theo vật, hướng và polarity | Hai điểm cạnh, khoảng cách dọc hướng đo, px/mm, hình biểu diễn cặp. Dùng hai vạch liền kề để bắt lỗi lấy nhầm hai cạnh xa nhất. |
| Khoảng cách điểm–điểm | Hai điểm từ các tool trước trong cùng hệ | Độ dài Euclid, hai đầu mút. Điểm trùng nhau trả 0 nếu cả hai điểm thực sự được quan sát. |
| Khoảng cách điểm–đường | Điểm cần đo, đường thẳng qua hai điểm khác nhau hoặc kết quả fit đường | Khoảng cách vuông góc đến **đường thẳng**, chân chiếu và đơn vị. Điểm ngoài phần đoạn vẫn đo theo đường kéo dài; đường suy biến báo lỗi. |
| Góc | Hai đường có hướng do kỹ sư xác định bằng thứ tự điểm | Góc hiển thị theo độ, quy ước góc không hướng nhỏ giữa hai vectơ nằm trong [0°,180°]. Kiểm đường trùng hướng, vuông góc, ngược hướng. Độ dài vectơ bằng không báo lỗi. |
| Tâm và đường kính đường tròn | Chọn các điểm cạnh trên chu vi hoặc đặt dải tìm biên quanh đường tròn; fit trong cùng hệ đo | Trả tâm, bán kính/đường kính, số điểm sử dụng và sai số fit (RMS khoảng cách hướng kính tới vòng tròn), overlay của vòng fit. Ít hơn ba điểm phân biệt, các điểm thẳng hàng hoặc profile chưa hợp lệ cho mm báo rõ nguyên nhân. Kiểm trên hình có tâm/đường kính biết trước và mẫu khuyết cạnh. |

## Chạy lô và debug đã chọn

- **Ảnh/video.** Chọn frame, tua, tiến/lùi một frame, chạy frame đang xem hoặc chạy toàn lô. Một lô là manifest có thứ tự tệp và frame; triển khai giải mã tuần tự, giải phóng pixel sau khi xong lượt, ghi kết quả theo frame. UI giữ được liên kết tới ảnh/khung gây NG hoặc lỗi. Khi gặp file hỏng, ghi dòng lỗi và tiếp tục các file độc lập. Nếu clip hỏng giữa chừng, giữ các frame hoàn tất, ghi vị trí cuối và nguyên nhân có thể xác định. Hủy lô giữ bảng phần đã xong và trạng thái Cancelled.
- **Bảng xuất.** Đề xuất CSV UTF-8. Bảng lượt có batchId, source, frameIndex, frameId, recipeId/revision, verdict, diagnostic và thời gian. Bảng chi tiết có runId, stepId, objectId, tên trường, giá trị và đơn vị; mã có thêm format/text/vị trí. Join bằng runId, kể cả lượt không có đối tượng. Quote/re-import được dữ liệu có dấu, dấu nháy/ký tự xuống dòng. Save As báo lỗi ghi và giữ bản trước nếu thay thế thất bại.
- **Debug.** Bắt đầu phiên bằng snapshot recipe và frame cố định. Step chạy node sẵn sàng kế tiếp; Run to Node xử lý dependency cần thiết theo thứ tự hợp lệ; breakpoint dừng trước khi gọi tool. Continue thực thi mỗi node đúng một lần trong run, Stop kết thúc phiên. Node ở nhánh bị skip hiển thị lý do. Xem input/output và bật lớp overlay độc lập; sửa tham số đánh dấu kết quả hạ nguồn hết hiệu lực. Dừng lâu tại breakpoint vẫn phải trả buffer camera cho driver sau khi đã sở hữu frame sao chép.
