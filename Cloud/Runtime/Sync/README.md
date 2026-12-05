# Đồng bộ và checkpoint

Người bảo trì dùng CloudManager làm owner duy nhất của state cloud theo key. DataSdk là đường đọc snapshot, codec, import và metadata duy nhất; không truy cập file hoặc internal của Data.

Người bảo trì giữ Defer theo phiên, giữ pending trước dispatch và chỉ receipt đúng checkpoint. Callback cũ phải qua generation/context guard; kết quả remote được SDK nhận không đồng nghĩa thiết bị khác đã nhận. Import chỉ ở safe Sync; upload nền chỉ preflight và ghi khi đã reconcile.

Người bảo trì persist owner/iCloud ngay khi reconcile thành công slot trống, trước khi save đầu tiên có thể xuất hiện. Binding nằm trong metadata Data qua restart; slot có payload không tự adopt identity khác. Invalidation hủy token của view đang chờ và giữ kết quả write đã dispatch ở UnknownOutcome.
