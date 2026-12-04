# Lịch sử thay đổi

Dành cho lập trình viên tích hợp và người bảo trì gói.

## [Unreleased]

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

Người dùng API DataStore/Stage bên ngoài pack cần chuyển sang DataSdk/contract/key/result công khai; thay đổi thu hẹp API cần major khi phát hành từ bản đã có consumer. Manifest giữ version khởi tạo tới bước phát hành.
