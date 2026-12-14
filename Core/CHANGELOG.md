# Lịch sử thay đổi

Dành cho lập trình viên tích hợp và người bảo trì gói.

## [Unreleased]

### Sửa lỗi

- Thử lại tối đa ba lần khi thao tác thay thế file atomic trên Windows báo lỗi tạm thời không xóa được file cũ; lỗi kéo dài vẫn được trả về, giữ nguyên quy tắc bảo toàn dữ liệu và định dạng save.

## [3.0.1] - 2026-12-09

- README gọi đúng tên thao tác Refactor usages and apply catalog and preservation.

## [3.0.0] - 2026-12-08

- Người bảo trì preview rename chỉ phân tích assembly chứa key và các assembly tham chiếu, vẫn hợp nhất Editor/Player và scripts bị loại bởi điều kiện; không tạo Roslyn compilation cho mọi package không liên quan.

### Sửa lỗi

- Người bảo trì dùng fixture acceptance với profile Bootstrapper riêng cho Data; setup không còn phản chiếu vào lịch đã xóa của settings Data. Probe chờ readiness trong Start sau Auto activation và ghi đúng platform đang chạy.


### Thay đổi

- Dev cấu hình lịch boot theo profile của Bootstrapper 4.0.0; pack khai mặc định qua `CreateDefaults()` và giữ cấu hình nghiệp vụ riêng.
- Consumer nhận lỗi rõ khi chờ trước kích hoạt hoặc khi profile tắt step; dependency RiseOn khớp các version đã kiểm trong sandbox local.

## [2.0.3] - 2026-12-08

### Thay đổi

- Debug là module tùy chọn, bỏ dependency trực tiếp và tham chiếu Debug khỏi assembly lõi. Cài Debug major 3 để dùng lệnh/panel; trang settings luôn có trạng thái và Install, cảnh báo khi sai major. API chính và dữ liệu lưu giữ nguyên.

## [2.0.2] - 2026-12-08

### Sửa

- Người bảo trì dùng Utils 6.0.0 cho helper test và điều phối rename dùng chung; không còn bản sao FileGuard hoặc compiler runner trong pack.


### Sửa

- Tài liệu package lõi chỉ hướng dẫn snapshot local và contract công khai; bỏ tên pack mở rộng khỏi phần giới thiệu. Danh mục package ở README gốc repo giữ nguyên.
- Cài Bootstrapper 3.1.0, Debug 3.0.1 và Serializables 3.0.1 đã được kiểm cùng bản này; API và định dạng save không đổi.

## [2.0.1] - 2026-12-07

### Thay đổi

- Dev Preview/Refactor/Undo rename dùng một lượt phân tích symbol cho Editor, Player và nhánh điều kiện; runner bỏ khởi tạo metadata ở assembly không có source ứng viên, giữ kiểm snapshot trước khi ghi. Người bảo trì dùng lowerCamelCase cho field nội bộ, giữ nguyên định dạng envelope và API công khai.

- Dev tích hợp cài `com.riseon.utils` tối thiểu 5.1.3 để rename trong settings (Preview/Refactor/Undo qua CodeRename) chạy tiến trình phân tích bằng GC workstation, không vượt giới hạn 60 giây ở lần chạy đầu.

- Dev tích hợp cài `com.riseon.bootstrapper` 3.0.1, `com.riseon.serializables` 3.0.0 theo bảng dependency trong README.
- Dev cấu hình catalog bằng serialization Unity; dev lưu snapshot Data dùng model JSON concrete theo contract Data và không gắn converter SerRef/EnumMap.

## [2.0.0] - 2026-12-06

### Thay đổi

- Dev tích hợp dùng `DataSdk.Boot`; constructor `DataBootStep` chỉ còn internal. Dev bỏ mọi `new DataBootStep()` và dùng instance SDK; thu hẹp API public yêu cầu major.
- Dev Apply hoặc Discard toàn bộ draft catalog trước khi Undo applied rename and usages; rename đang sửa cần Preview/Refactor trước. Tool từ chối trước mọi ghi nếu còn draft, giữ nguyên settings, usages và artifact.

- Dev tạo settings mới có mốc Discard ngay từ lúc tạo; dev mở asset chưa có mốc cần Apply một lần.

- Dev dùng nút Apply ghi catalog theo đúng phạm vi, Discard để bỏ authoring chưa Apply, và hộp Apply/Discard khi rời trang. Dev đảo rename đã Apply bằng nút riêng có xác nhận và kiểm source riêng với asset Undo.
- Dev Apply catalog không rỗng rồi bỏ Odin chỉ nhận lỗi Requirements; generated key được bọc `ODIN_INSPECTOR`.
- Dev mở Debug thấy caption bắt đầu bằng động từ; Debug cùng đợt nhóm theo displayName của package.
- Dev cài các dependency đúng version trong package.json từ registry; dev cài Odin riêng trước khi dùng pack.

## [1.0.0] - 2026-12-05

### Thêm

- Lõi local `DataSdk`/DataBootStep, typed key/catalog và Newtonsoft JSON; không phụ thuộc Auth/native service SDK.
- Envelope có digest, checkpoint và version; writer FIFO, temp verification, backup, promote, recovery giữ bytes lỗi và explicit reset.
- Snapshot detached, CAS payload, import có version, observer replay và opaque metadata với CAS riêng.
- Legacy importer của game; commit/readback trước marker và ngăn nhập lại sau khi store đã tồn tại.
- Settings, typed factory/link.xml/fingerprint, CodeRename, Data Inspector và simulation fixture.
- Consumer slot generator, analyzer RODA001 và bộ kiểm EditMode/PlayMode/Roslyn.

### Sửa

- Người tích hợp nhận InvalidModel trước ghi nếu snapshot chứa subtype ở root/member/collection; không còn ACK rồi mất member riêng khi Load.
- Người đổi tên key được kiểm cả nhánh Player/platform/define và script ngoài cấu hình hiện tại; Revert lấy tên đã Apply dù draft đã sửa tiếp. Delete dùng cùng kiểm usages.
- Người cấu hình importer nhận SettingsIssue/build block cho cả hai legacy path sai; runtime giữ cùng guard.
- Người bảo trì có DataStore/Stage internal, helper static local và so hằng theo quy ước pack.

### Tích hợp

- Người dùng mới khai keys tại Project Settings > RiseOn > Data, Apply artifact, khai gameplay Requires(DataSdk.Boot), rồi dùng Load/SaveAsync/FlushAsync.
- Người chuyển save cũ cần viết importer của game, giữ nguồn legacy và bỏ writer cũ trong lần tích hợp game; pack không tự sửa game.

Người dùng API DataStore/Stage bên ngoài pack cần chuyển sang DataSdk/contract/key/result công khai; thay đổi thu hẹp API cần major khi phát hành từ bản đã có consumer.
