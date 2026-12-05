# Changelog

Người tích hợp xem mục này để biết API và cách dùng package. Thay đổi theo Keep a Changelog.

## [Unreleased]

## [1.0.0] - 2026-12-05

### Added

- Dev chọn key từ catalog Data và Apply binding typed với GUID bền, budget toàn envelope, debounce/maximum wait.
- Game dùng DataCloudSdk.Boot sau Data/Auth, SyncAsync ở checkpoint an toàn và ObserveChanges có replay; local save tiếp tục qua DataSdk.
- Người chơi chọn nguyên bản local/cloud trong native dialog Android/iOS, UI Toolkit simulation hoặc prefab UIDocument; Defer chặn key trong cả phiên.
- Dev có metadata pending/receipt qua writer Data, lineage/preflight, stale import, owner/iCloud guard và outcome riêng khi mất ACK/receipt lỗi.
- Dev có fixture Editor theo Auth simulation, Debug decoded candidates, analyzer RODC001 và bộ kiểm EditMode/PlayMode.

### Fixed

- Người chơi tạo save sau khi reconcile slot trống giữ binding owner/iCloud qua offline và restart; đổi iCloud không gửi save cũ sang tài khoản mới.
- Dev import package nhận metadata Unity hợp lệ và analyzer Cloud được nạp vào compiler.
- Người chơi đổi iCloud khi read/write/chọn bản nhận kết quả kết thúc request; write đã dispatch giữ UnknownOutcome và pending, callback muộn không ACK.
- Người chơi mất mạng iOS sau reconcile giữ dirty và tự đẩy khi reconnect; lỗi giữ domain/code vendor.
- Dev phân biệt các key trên settings 300–360 px; tên dài thu gọn cùng hàng với budget và nút xóa.

### Integration

- Dev cần đặt gameplay/scene activation sau Data.Cloud trong boot plan vì Bootstrapper hiện không có public API để tự chèn hàng rào này vào mọi gameplay step.
- Dev iOS thêm Apple GameKit/Core trên Mac và chọn container trong chính Apple Build Settings; Windows dùng dependency Google và Editor simulation.
