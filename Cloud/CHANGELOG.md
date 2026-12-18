# Lịch sử thay đổi

Người tích hợp xem mục này để biết API và cách dùng package. Thay đổi theo Keep a Changelog.

## [5.0.5] - 2026-12-19

- Người chơi có thể đồng bộ thủ công lại sau khi chọn Để sau. Các lần đồng bộ nền vẫn chờ đến khi giải quyết xong xung đột.

## [3.0.1] - 2026-12-09

- Dev dùng theme control chung của Utils cho toàn bộ control con trong view giả lập, kể cả thanh cuộn khi nội dung tràn.

## [3.0.0] - 2026-12-08


### Thay đổi

- Dev cấu hình lịch boot theo profile của Bootstrapper 4.0.0; pack khai mặc định qua `CreateDefaults()` và giữ cấu hình nghiệp vụ riêng.
- Consumer nhận lỗi rõ khi chờ trước kích hoạt hoặc khi profile tắt step; dependency RiseOn khớp các version đã kiểm trong sandbox local.

## [2.0.2] - 2026-12-08

### Thay đổi

- Debug là module tùy chọn, bỏ dependency trực tiếp và tham chiếu Debug khỏi assembly lõi. Cài Debug major 3 để dùng lệnh/panel; trang settings luôn có trạng thái và Install, cảnh báo khi sai major. API chính và dữ liệu lưu giữ nguyên. Dùng Bootstrapper 3.1.0 và Data 2.0.3 đã kiểm cùng bản này.

- Dev tích hợp dùng Utils 6.0.0; compiler/scanner rename theo dõi tiến triển và hỗ trợ hủy theo contract của Utils.

## [2.0.1] - 2026-12-07

### Thay đổi

- Người bảo trì dùng lowerCamelCase cho field implementation và fixture; dev giữ nguyên API public, key JSON cloud/bookkeeping và định dạng metadata.

- Dev tích hợp cài `com.riseon.core` tối thiểu 5.1.3 theo bản registry đã served.

- Dev tích hợp dùng các bản cùng đợt: `com.riseon.data` 2.0.1, `com.riseon.auth` 2.0.1.

- Dev tích hợp cài `com.riseon.bootstrap` 3.0.1 theo bảng dependency trong README.

## [2.0.0] - 2026-12-06

### Thay đổi

- Dev tích hợp dùng `DataCloudSdk.Boot` thay `new DataCloudBootStep()` vì constructor chỉ còn internal; dev dùng Data 2.0.0.
- Dev chọn desktop/WebGL trong Editor vẫn nhận lỗi cấu hình conflict view/ordering và bindings; build Player unsupported bỏ qua native/common cloud validation để local Data tiếp tục chạy.

- Dev tạo settings mới có mốc Discard ngay từ lúc tạo; dev mở asset chưa có mốc cần Apply một lần.

- Dev nâng cấp chuyển settings từ `Assets/RiseOn/DataCloud/Resources/` sang `Assets/RiseOn/Data.Cloud/Resources/`, chuyển generated files sang `Assets/RiseOn/Data.Cloud/Generated/`, giữ `.meta`, rồi Apply bindings; không giữ bản sao generated ở đường dẫn cũ. Thay đổi đường dẫn artifact yêu cầu major.
- Dev tìm trang con tại **Project Settings > RiseOn > Data > Cloud**, dùng Discard cho sửa bindings chưa Apply và chọn Apply/Discard khi rời trang.
- Dev kiểm desktop/WebGL nhận Unsupported và Boot NotApplicable có lý do; local data/thành tựu tiếp tục dùng được.
- Dev boot Auth cancel/LocalOnly cùng zero binding nhận Degraded có nguồn hợp lệ; Boot hoàn tất. Dev dùng custom conflict view mặc định 32760 trong dải decision 30000–32767; validator báo cấu hình tự che. Dev xóa binding bằng icon X chung của Utils.
- Dev Apply bindings nhận generated source có Odin gate, kể cả khi catalog không rỗng.
- Dev mở Debug thấy caption bắt đầu bằng động từ; Debug cùng đợt nhóm theo displayName của package.
- Dev cài các dependency đúng version trong package.json từ registry; dev cài Odin riêng trước khi dùng pack.

## [1.0.0] - 2026-12-05

### Thêm

- Dev chọn key từ catalog Data và Apply binding typed với GUID bền, budget toàn envelope, debounce/maximum wait.
- Game dùng DataCloudSdk.Boot sau Data/Auth, SyncAsync ở checkpoint an toàn và ObserveChanges có replay; local save tiếp tục qua DataSdk.
- Người chơi chọn nguyên bản local/cloud trong native dialog Android/iOS, UI Toolkit simulation hoặc prefab UIDocument; Defer chặn key trong cả phiên.
- Dev có metadata pending/receipt qua writer Data, lineage/preflight, stale import, owner/iCloud guard và outcome riêng khi mất ACK/receipt lỗi.
- Dev có fixture Editor theo Auth simulation, Debug decoded candidates, analyzer RODC001 và bộ kiểm EditMode/PlayMode.

### Sửa

- Người chơi tạo save sau khi reconcile slot trống giữ binding owner/iCloud qua offline và restart; đổi iCloud không gửi save cũ sang tài khoản mới.
- Dev import package nhận metadata Unity hợp lệ và analyzer Cloud được nạp vào compiler.
- Người chơi đổi iCloud khi read/write/chọn bản nhận kết quả kết thúc request; write đã dispatch giữ UnknownOutcome và pending, callback muộn không ACK.
- Người chơi mất mạng iOS sau reconcile giữ dirty và tự đẩy khi reconnect; lỗi giữ domain/code vendor.
- Dev phân biệt các key trên settings 300–360 px; tên dài thu gọn cùng hàng với budget và nút xóa.

### Integration

- Dev cần đặt gameplay/scene activation sau Data.Cloud trong boot plan vì Bootstrapper hiện không có public API để tự chèn hàng rào này vào mọi gameplay step.
- Dev iOS thêm Apple GameKit/Core trên Mac và chọn container trong chính Apple Build Settings; Windows dùng dependency Google và Editor simulation.
