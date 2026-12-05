# Adapter native

Người bảo trì Android dùng network enumeration và manual conflict; copy managed candidates rồi đóng handles trước view, refetch context trước ghi. Commit/resolve không dùng lại contents đã consumed. Native cap được lấy từ SnapshotsClient.

Người bảo trì iOS giữ các object qua completion blocks với ARC và đăng ký GKSavedGameListener tới shutdown. Foundation token opaque được archive local, revision binding không upload; GC singleton thuộc hệ điều hành. Fetch thành công có provenance enumeration, freshness mạng vẫn unknown. UIKit sở hữu giao diện light/dark của dialog.

Người bảo trì iOS hoàn tất mỗi request đúng một lần khi identity đổi: StaleContext trước dispatch, UnknownOutcome sau dispatch. Native registry bỏ callback khi domain teardown; callback muộn chỉ giải phóng object ARC. Read phân loại lỗi kết nối Foundation/GameKit thành Offline, giữ nguyên domain/code vendor và giữ Unavailable cho lỗi khác. Dev đối chiếu [GameKit communication errors](https://developer.apple.com/documentation/gamekit/gkerror/code) và [Foundation URL errors](https://developer.apple.com/documentation/foundation/1448136-nserror-codes).
