# RiseOn Data.Cloud

Dev tích hợp dùng package này để đồng bộ nguyên snapshot của `com.riseon.data` với Play Games Saved Games trên Android và GameKit Saved Games trên iOS. Gameplay tiếp tục gọi `DataSdk.Load`, `SaveAsync`, `FlushAsync` để lưu local.

## Mục lục

- [Yêu cầu](#yêu-cầu)
- [Cài đặt](#cài-đặt)
- [Tổng quan](#tổng-quan)
- [Hướng dẫn nhanh](#hướng-dẫn-nhanh)
- [Chọn bản lưu](#chọn-bản-lưu)
- [Kết quả và giới hạn](#kết-quả-và-giới-hạn)
- [Kiểm và mô phỏng](#kiểm-và-mô-phỏng)
- [Thành phần](#thành-phần)
- [Lịch sử thay đổi](CHANGELOG.md)
- [Giấy phép](LICENSE.md)

## Yêu cầu

Dev cài các dependency theo bảng; UPM resolve version trong package.json. Dev cài Odin riêng trước khi dùng pack.

| Package hoặc công cụ | Version tối thiểu | Cách có | Dev dùng cho |
|---|---|---|---|
| Unity | 6000.3 | Unity Hub | Chạy Editor và Player |
| Odin Inspector | Bản hỗ trợ Unity 6000.3 | Asset Store, cài tay | Mở Settings và bật gate assembly `ODIN_INSPECTOR_4_1` |
| `com.riseon.data` | 3.0.0 | UPM, registry RiseOn | Lưu snapshot, backup, import và metadata local |
| `com.riseon.auth` | 3.0.0 | UPM, registry RiseOn | Dùng phiên Play Games hoặc Game Center |
| `com.riseon.bootstrap` | 4.0.0 | UPM, registry RiseOn | Đăng ký bước khởi tạo và kết quả boot |
| `com.riseon.core` | 6.1.0 | UPM, registry RiseOn | Dùng Settings controls, DeferredSave và CodeRename |
| `com.riseon.debug`, tùy chọn | >=3.0.0 <4.0.0 | UPM, cài riêng | Lệnh/panel trong Editor hoặc DEBUG_TOOLS; không cần cho API chính |
| `com.google.play.games` | 2.3.0 | UPM, registry RiseOn | Gọi Play Games Android; bridge dùng games-v2 22.1.0 |
| `com.unity.nuget.newtonsoft-json` | 3.2.2 | UPM, Unity Registry | Đọc và ghi snapshot JSON |
| `com.unity.modules.uielements` | 1.0.0 | UPM, Unity Registry | Hiển thị UIDocument tương tác |
| `com.unity.modules.androidjni` | 1.0.0 | UPM, Unity Registry | Gọi bridge Android |
| `com.apple.unityplugin.gamekit` | 4.1.0 | Dev iOS cài trên macOS theo Auth | Gọi Game Center hoặc saved-game container |
| `com.apple.unityplugin.core` | 3.3.0 | Dev iOS cài trên macOS theo Auth | Dùng Apple Build Settings và native libraries |

Dev Windows chạy Editor simulation và Android mà không cần Apple SDK. Dev iOS cài Apple packages và native libraries trên Mac theo [Auth](https://github.com/riseongamestudio/Auth#cài-đặt), rồi cấu hình entitlement/container trong Apple Build Settings.

Dev cài các dependency trong bảng từ registry. Người phát triển checkout local có thể override bằng `file:` trong project thử riêng.

## Cài đặt

Dev tích hợp thêm registry và dependency sau vào manifest của project:

```json
{
  "scopedRegistries": [
    {
      "name": "RiseOn",
      "url": "https://upm.riseongamestudio.com",
      "scopes": ["com.riseon", "com.google.play.games", "com.apple.unityplugin"]
    },
    {
      "name": "OpenUPM",
      "url": "https://package.openupm.com",
      "scopes": ["com.google", "com.cysharp", "com.annulusgames"]
    }
  ],
  "dependencies": {
    "com.riseon.data.cloud": "3.0.1"
  }
}
```

Dev dùng Git có thể chọn `https://github.com/riseongamestudio/Data.git?path=/Cloud`; các dependency vẫn cần registry tương ứng. Dev iOS trên Mac thêm `com.apple.unityplugin.gamekit` 4.1.0 và `com.apple.unityplugin.core` 3.3.0; artifact Apple phải chứa native libraries đã build. Xem [Auth](https://github.com/riseongamestudio/Auth#cài-đặt) và [vendor Apple](https://github.com/apple/unityplugins/tree/27.0).

Dev dùng phiên bản registry theo entry sau; khi phát triển local, thay version bằng `file:D:/Unity/Projects/Data/Cloud`.

<!-- riseon:self-install -->
```json
{ "dependencies": { "com.riseon.data.cloud": "3.0.1" } }
```
<!-- /riseon:self-install -->

## Tổng quan

Dev tích hợp dùng một key Data cho một snapshot local và một saved game cloud. Package giữ owner/baseline/receipt qua metadata Data; Boot kéo và đối chiếu trước safe gameplay, commit local kích hoạt upload gộp. Game vẫn dùng API Data để lưu và tải.

## Hướng dẫn nhanh

1. Dev hoàn tất Data và Auth, mở **Project Settings > RiseOn > Data > Cloud**, tạo settings.
2. Dev thêm key từ catalog Data, đo và nhập budget **toàn bộ remote envelope**, chọn debounce/maximum wait, bấm **Apply bindings**. Giá trị delay 0 gửi committed snapshot mới nhất ở update kế tiếp; delay cụ thể thuộc lịch checkpoint của game vì vendor không quy định interval chung.
3. Dev kiểm boot plan: `DataCloudSdk.Boot` là instance duy nhất để tích hợp, constructor `DataCloudBootStep` chỉ dành cho nội bộ pack; instance được catalog Bootstrapper đăng ký tự động và `Requires(DataSdk.Boot, AuthSdk.Boot)`. **Dev cần đặt gameplay/scene activation sau Data.Cloud trong boot plan hiện tại.** Bootstrapper chưa có API công khai để package chèn dependency này vào mọi bước gameplay có sẵn. Gameplay chỉ cần Data phải vẫn chờ cloud step khi game bật cloud.
4. Dev để View Prefab trống để dùng native dialog. Muốn thay view, chọn prefab UI Toolkit có đúng một `IDataCloudConflictView`, `UIDocument` và `PanelSettings`.
5. Game gọi `DataCloudSdk.SyncAsync` ở Home/settings khi Connect hoặc nhận `NeedsSafeSync` giữa phiên: ngừng mutation trong lúc await, rồi Load lại Data trước khi tiếp tục. Package chỉ kéo/import ở Boot hoặc lời gọi Sync này; upload sau commit không mở view hay import nền.

Dev đổi tên key tại Data và dùng quy trình refactor của Data; binding giữ GUID và saved-game filename. Dev Apply lại nếu trang cloud báo artifact stale. Dev xoá binding chỉ ngừng đồng bộ key đó, giữ file cloud. Dev đổi type/schema cần migration Data và fixture cũ.

## Chọn bản lưu

Người chơi thấy native `AlertDialog` / `UIAlertController` theo giao diện và light/dark của hệ điều hành; Editor hiển thị `UIDocument` theo skin ở sorting order mặc định 31000. Mỗi bản có thời gian lưu và tên thiết bị; thiếu metadata hiển thị “Không rõ”. View hiển thị mọi candidate, kể cả bản lỗi; bản lỗi không chọn được để import.

Người chơi chọn **Máy này**, **Đám mây** hoặc **Để sau**. Để sau, đóng view hoặc lỗi view giữ local và chặn upload nền, reconnect và pause của key. Khi người chơi chủ động gọi lại `DataCloudSdk.SyncAsync` trong cùng phiên, package đọc lại bản local và cloud hiện tại, kiểm tra lại Auth/identity và hỏi lựa chọn mới nếu còn xung đột. Chỉ reconciliation thành công qua đầy đủ guard mới bỏ trạng thái trì hoãn. Retry bị hủy, lỗi hoặc stale vẫn chặn tác vụ nền; package không dùng lại lựa chọn hay preview cũ.

Dev viết view theo contract nhỏ dưới đây; package instantiate/đóng prefab và quản lý PanelSettings riêng. View chỉ trả lựa chọn, không lưu hoặc gọi remote. View tự animate vào/ra; EventSystem không cần cho UI Toolkit. Dev giữ sorting order custom view trong dải decision 30000–32767; mặc định 32760 theo Bootstrapper. Dev chọn desktop/WebGL trong Editor vẫn nhận lỗi cấu hình view để kiểm simulation; prebuild Player unsupported bỏ qua cloud validation. Validator báo view dưới dải này vì có thể bị lớp che boot 10000–19999 hoặc Debug 20000–29999 che.

```csharp
public interface IDataCloudConflictView {
    UnityEngine.UIElements.UIDocument Document { get; }
    System.Threading.Tasks.Task<DataCloudChoice> ChooseAsync(
        DataCloudConflict conflict, System.Threading.CancellationToken token);
}
```

Dev trả `DataCloudChoice.KeepLocal`, `.UseCloud(index)` hoặc `.Defer`. `DataCloudConflict` chỉ đưa metadata và tình trạng candidate cho view. Disable/destroy prefab hoặc hủy waiter trả Defer; package không tự tạo EventSystem. Dev giữ prefab/UIDocument bật và chọn sorting order cao hơn boot cover khi cần.

## Kết quả và giới hạn

Game đọc outcome từng key trong `SyncResult.Keys`, hoặc subscribe `ObserveChanges` sau Boot và dispose subscription khi không dùng. Change replay dirty, pending, invalidation và lỗi; callback về Unity main thread. Result giữ code, phase, slot, platform và vendor domain/code. Getter không khởi tạo SDK.

Game coi `AcceptedBySdk` là SDK đã nhận snapshot; kết quả này không chứng minh một máy khác đã tải bản đó. `ReceiptFailed` có `RemoteAccepted=true` để phân biệt remote đã nhận với bookkeeping local lỗi. Hủy sau dispatch, đổi identity hoặc mất ACK có thể trả `UnknownOutcome`; lần Sync sau đối chiếu pending commit/digest trước khi quyết định ghi lại. Metadata receipt chỉ xác nhận checkpoint đã gửi, giữ dirty nếu local đã có checkpoint mới.

Dev Android đo cả envelope và kiểm cap thực từ `SnapshotsClient.getMaxDataSize()`. Google công bố 3 MB data/snapshot; package không quy đổi thành 3 MiB. Dev iOS đặt budget theo dữ liệu game và dung lượng iCloud; package không áp cap PGS/KVS lên GameKit. Google preflight dùng `load(true)` và từ chối stale cache. Apple fetch thành công là provenance enumeration, **freshness mạng của Apple vẫn unknown** vì API không cung cấp bảo đảm network-read.

Game phải xử lý snapshot như một bản nguyên khối: hai nhánh khác nhau yêu cầu chọn một bản, thay đổi của bản bỏ sẽ mất. Preflight và lineage không tạo CAS/transaction server hoặc nhất quán tuyệt đối đa thiết bị. Dev dùng server có thẩm quyền nếu cần bảo đảm số dư/giao dịch; quyền mua IAP phải khôi phục qua store, không cấp từ cờ trong snapshot.

Dev iOS quản lý iCloud riêng Game Center: nil/đổi ubiquity identity làm mất binding, giữ local và chặn upload sai owner. Token iCloud opaque chỉ nằm trong local preferences native; token không đi vào remote envelope hoặc log. Owner thay đổi không xoá local.

## Kiểm và mô phỏng

Dev chạy Editor dùng Auth simulation hiện có; Data.Cloud không tạo SignedIn riêng. Remote fixture nằm tại `Library/RiseOn/DataCloudSimulation`, tách theo account/iCloud mô phỏng; local snapshot thuộc Data simulation. Dev dùng **Add cloud copy from committed local**, sửa local qua Data Inspector, rồi **Sync at safe checkpoint** để kiểm view và nhiều candidates. Dev có thể chọn Offline, Quota, UnknownAfterWrite, đổi iCloud giả lập hoặc reset fixture khi đã dừng Play Mode.

Dev mở Debug nhóm **Data.Cloud**, mục **Inspect cloud saves** để đọc dirty/pending/lỗi và inspect candidates đã decode bằng codec Data; chỉ bấm Sync khi đã dừng mutation. Công cụ không ghi payload/token vào log.

Dev dùng `RODC001` để phát hiện semantic calls trực tiếp PGS Saved Games/GameKit Saved Games từ assembly tham chiếu Data.Cloud. Assembly của package/adapters/vendor được miễn theo identity, namespace game không được miễn. Dev có lý do riêng dùng pragma cục bộ `#pragma warning disable RODC001` kèm giải thích; JNI/PInvoke tự viết vẫn cần review vì analyzer C# không biết nội dung native.

Dev bảo trì dùng [runner acceptance](https://github.com/riseongamestudio/Data/blob/com.riseon.data.cloud/2.0.0/tools/cloud_acceptance.py) với [fixture](https://github.com/riseongamestudio/Data/blob/com.riseon.data.cloud/2.0.0/tools/cloud-acceptance~/README.md) trong project riêng để chạy EditMode/PlayMode, compile Player Android/iOS, và dùng project thiếu Odin để kiểm Requirements. [Script analyzer](https://github.com/riseongamestudio/Data/blob/com.riseon.data.cloud/2.0.0/tools/cloud_analyzer.py) dùng compiler path explicit, Roslyn 4.3.1 và netstandard 2.0.3; `--check` đối chiếu DLL với source. Dev phát hành vẫn phải kiểm IL2CPP, cloud có tài khoản, hai thiết bị, quota và switch account/iCloud trên môi trường test; Editor không chứng minh delivery.

Nguồn cho dev tích hợp native: [SnapshotsClient](https://developers.google.com/android/reference/com/google/android/gms/games/SnapshotsClient), [Google Saved Games](https://developer.android.com/games/pgs/android/saved-games), [Apple fetch Saved Games](https://developer.apple.com/documentation/gamekit/gklocalplayer/fetchsavedgames(completionhandler:)).

Dev dùng **Discard unapplied binding edits** để khôi phục bindings về lần Apply hoặc lúc tạo settings; cấu hình Boot, view và simulation được giữ. Dev rời trang khi còn sửa bindings sẽ chọn Apply hoặc Discard. Dev đặt settings tại `Assets/RiseOn/Data.Cloud/Resources/`, giữ code Apply tại `Assets/RiseOn/Data.Cloud/Generated/`, rồi đưa asset và generated files vào source control.

Dev build desktop/WebGL nhận một lỗi khởi tạo rõ và kết quả `Unsupported`; Boot trả `NotApplicable` cho cloud, cho phép phần local tiếp tục. Validator không chặn Player chỉ vì nền tảng ngoài Android/iOS.

Dev cho phép Auth LocalOnly vẫn nhận Data.Cloud `Degraded` với nguồn/lý do và postcondition cho phép bước sau chạy, kể cả khi danh sách binding rỗng. Dev xử lý lỗi cấu hình thật qua Boot failure.

Dev mở asset có sẵn nhưng chưa có mốc Discard cần Apply bindings một lần; dev tạo settings mới có mốc Discard ngay từ lúc tạo.

## Thành phần

| Thư mục | Người bảo trì dùng cho |
|---|---|
| `Runtime/Sync`, `Bindings` | Reconcile, debounce, metadata CAS và typed codec qua API Data |
| `Runtime/Platforms` | Android SnapshotsClient và bridge Foundation/GameKit/UIKit iOS |
| `Runtime/View` | Contract UIDocument và lifecycle prefab/native dialog |
| `Editor` | Settings, Apply deterministic, build validation, fixture và UI Toolkit simulation |
| `Generator~`, `Analyzer` | Source, kiểm semantic và DLL `RODC001` |
| `Tests` | Race/dirty/receipt/owner, codec envelope, PlayMode UIDocument |

## Lịch sử thay đổi

Dev nâng cấp đọc [CHANGELOG](CHANGELOG.md).

## Profile khởi động

Dev cấu hình bật/tắt, chặn/nền, predecessor, weight, text, action lỗi và ngưỡng chậm trong **Project Settings > RiseOn > Bootstrapper**, theo từng profile. Pack chỉ khai `CreateDefaults()` và dependency bắt buộc; settings nghiệp vụ vẫn thuộc pack này.

Auto mặc định kích hoạt boot một lần từ scene đầu tiên (scene chưa gán dùng Default). Dev muốn kích hoạt chủ động tắt Auto và gọi `BootSdk.Start(BootProfiles.Gameplay)` sau khi Apply profile keys; hàm trả ngay cùng `BootRun` khi gọi lại cùng profile. Dev `await BootSdk.Completed` để chờ bước chặn hoặc gọi `WhenReady()` trên BootStep tương ứng của pack để đọc kết quả bước. Chờ trước kích hoạt hoặc bước bị tắt báo lỗi rõ; profile khác sau kích hoạt bị từ chối. Dev đọc Snapshot/Report để xem cả bước nền.

## Giấy phép

Dev phân phối đọc [MIT](LICENSE.md).

Người phát triển xem **Debug commands** trên trang settings của chính pack. Thiếu Debug có **Install**; sai major có cảnh báo và **Install supported Debug** đầu trang. Module riêng hỗ trợ `[3.0.0,4.0.0)`, không có asset hay trang settings riêng; chỉ thực hiện lệnh khi được gọi.

Người bảo trì chạy `tools/test-debug-module.py` tại gốc repo với Unity/Odin/HiddenDesk. Profile Core kiểm có/vắng Debug thật; Cloud kiểm Debug được hỗ trợ, fixture metadata sai major và fixture Auth loại lệnh/dependency Debug trong bản chép để cô lập module vắng Debug. Auth hiện vẫn kéo Debug bắt buộc, nên consumer Cloud chưa thể vắng Debug hoàn toàn.
