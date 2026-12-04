# RiseOn Data

Dành cho lập trình viên Unity: `com.riseon.data` lưu snapshot local theo typed key. Gói không phụ thuộc Auth, Data.Cloud, Play Games hoặc GameKit.

## Mục lục

- [Yêu cầu](#yêu-cầu)
- [Cài đặt](#cài-đặt)
- [Tổng quan](#tổng-quan)
- [Hướng dẫn nhanh](#hướng-dẫn-nhanh)
- [Migration và legacy](#migration-và-legacy)
- [Consumer](#consumer)
- [Công cụ](#công-cụ)
- [Thành phần](#thành-phần)
- [Kiểm thử](#kiểm-thử)
- [Lịch sử thay đổi](#lịch-sử-thay-đổi)
- [Giấy phép](#giấy-phép)

## Yêu cầu

Người tích hợp cần Unity 6000.3, Odin Inspector từ Asset Store, Bootstrapper 1.0.0, Debug 1.0.0, Utils 4.1.0, Serializables 2.3.0 và Newtonsoft JSON UPM 3.2.2. Manifest khai dependency UPM; Odin cài riêng. Thiếu Odin thì Requirements assembly báo lỗi rõ và các assembly còn lại không compile.

| Phụ thuộc | Cách có | Người tích hợp dùng cho |
|---|---|---|
| Unity 6000.3 | Unity Hub | Chạy pack |
| Odin Inspector | Asset Store, cài tay | Settings, typed Inspector và gate assembly |
| `com.riseon.bootstrapper` 1.0.0 | Tự cài theo package.json, registry RiseOn | BootStep local trước gameplay |
| `com.riseon.debug` 1.0.0 | Tự cài theo package.json, registry RiseOn | Status, snapshot và Flush explicit |
| `com.riseon.utils` 4.1.0 | Tự cài theo package.json, registry RiseOn | Settings controls, DeferredSave và CodeRename |
| `com.riseon.serializables` 2.3.0 | Tự cài theo package.json, registry RiseOn | SerType picker |
| `com.unity.nuget.newtonsoft-json` 3.2.2 | Tự cài theo package.json, Unity Registry | Codec JSON cố định |

Người đọc bảng hiểu “Tự cài” là Package Manager lấy version từ Unity Registry và registry trong manifest, kể cả khi cài Data qua Git.

## Cài đặt

Người dùng registry thêm `com.riseon` tại `https://upm.riseongamestudio.com`, `com.annulusgames` và `com.cysharp` tại `https://package.openupm.com`. Registry phải phục vụ các version trong manifest; checkout phát triển dùng local dependency chưa phát hành.

<!-- riseon:self-install -->
```json
{
  "scopedRegistries": [
    { "name": "RiseOn", "url": "https://upm.riseongamestudio.com", "scopes": ["com.riseon"] },
    { "name": "OpenUPM", "url": "https://package.openupm.com", "scopes": ["com.annulusgames", "com.cysharp"] }
  ],
  "dependencies": { "com.riseon.data": "1.0.0" }
}
```
<!-- /riseon:self-install -->

Người dùng Git thêm `https://github.com/riseongamestudio/Data.git?path=/Core` trong Package Manager; dependencies vẫn lấy theo version từ registry như ví dụ. Người phát triển local thêm `"com.riseon.data": "file:D:/Unity/Projects/Data/Core"` vào dependencies của manifest.

## Tổng quan

Người dùng gameplay chỉ đọc/ghi local qua DataSdk. Game sở hữu model, validation/migration, legacy importer và lịch checkpoint. Data sở hữu envelope/backup/recovery, FIFO writer và committed snapshot. Consumer quan sát/import/metadata bằng API công khai; Data không biết cloud hoặc owner.

Người tích hợp dùng DataSdk và các contract/key/result công khai. DataStore và Stage của DataBootStep là internal; Editor/tests của pack truy cập bằng friend assembly. Tool ngoài pack cần chuyển từ constructor store sang Boot/API DataSdk.

## Hướng dẫn nhanh

Người tích hợp mở **Project Settings > RiseOn > Data**, tạo settings, thêm key với tên C#, concrete model public có constructor public không tham số, schema từ 1 và contract/importer nếu cần. Model dùng fields/properties JSON thông thường; không cần attribute hay partial. Validator chặn graph chứa UnityEngine.Object, object/interface hoặc converter chưa được hỗ trợ. Dictionary dùng key string. Snapshot phải dùng đúng kiểu concrete đã khai tại root, member và phần tử collection; codec từ chối subtype bằng InvalidModel trước enqueue, không đổi file/version/checkpoint.

Người tích hợp bấm **Apply** để ghi `Assets/RiseOn/Data/Generated/DataKeys.g.cs`, `link.xml` và fingerprint; giữ artifact trong source control. Keys ở namespace `RiseOn.Data.Generated`. Preservation giữ ctor/member của model và graph lồng nhau. Import/build chỉ kiểm stale, không tự sinh lại.

Người viết gameplay khai `declaration.Requires(DataSdk.Boot)` trong BootStep, rồi gọi API trên Unity main thread sau boot. Một key = một object nguyên khối = một file chính; dữ liệu cần commit cùng nhau ở chung object.

```csharp
using RiseOn.Data;
using RiseOn.Data.Generated;

var read = DataSdk.Load(DataKeys.Progress);
if (read.Code is DataCode.Missing) {
    var saved = await DataSdk.SaveAsync(DataKeys.Progress, new PlayerProgress(), read.Version);
    // Check saved.IsSuccess before depending on durability.
} else if (read.IsSuccess) {
    var draft = read.Value;
    draft.Level++;
    var saved = await DataSdk.SaveAsync(DataKeys.Progress, draft, read.Version);
    // StaleLocal requires a new read and a gameplay decision.
}
```

Người gọi kiểm `Code`, `Phase`, `Slot`, `Error`, `Detail`. Getter/Awake không init. Load trả model detached; sửa model không đổi cache. Save encode/capture ngay lúc gọi, kiểm expected version khi đến lượt FIFO của slot, ACK CommittedLocal sau promote. Nhiều save cùng token có thể StaleLocal. Cùng schema/bytes giữ nguyên version/checkpoint. Cancel waiter không rút write đã nhận.

Người viết gameplay gọi và await checkpoint khi cần giữ tiến trình. Flush chờ write đã nhận trước lời gọi và trả lỗi của barrier; không đọc model mới, không sync mạng, không hứa đủ thời gian khi kill. Không timer autosave hoặc transaction nhiều slot.

## Migration và legacy

Chủ model viết `IDataContract<T>`: Migrate nhận schema cũ/JObject và trả JSON schema hiện tại; Validate ném lỗi khi model không hợp lệ. Các method không có side effect, chạy main thread. Schema tương lai chặn ghi và không rollback backup cũ. Thay tên/kiểu/ý nghĩa field cần schema/fixture cũ phù hợp.

Chủ game viết `IDataLegacyImporter<T>` với primary/backup relative trong persistentDataPath, ngoài thư mục Data. Data đọc bytes; importer giữ decoder cũ, khai `HasAuxiliaryData` để kiểm Prefs liên quan trên main thread, không sửa nguồn/phát thưởng. Khi cả hai file vắng nhưng nguồn phụ có dữ liệu, Data gọi Decode với bytes null để importer game tạo model từ nguồn phụ; nguồn phụ không che file legacy hỏng. Generate/Apply và build guard kiểm cả PrimaryPath/BackupPath (relative, không rỗng, không `.`/`..`, ngoài vùng `RiseOn/Data`) bằng cùng quy tắc runtime; chỉ dựng importer và đọc hai property path, không gọi Decode/HasAuxiliaryData hay đọc save. Importer gặp schema tương lai ném `DataSchemaException`. Data decode/validate primary rồi backup, commit/readback trước marker. Store hợp lệ ngăn reimport khi kill trước marker; marker có mà store/backup mất thì RecoveryRequired. File cũ/Prefs được giữ.

Người vận hành tìm file tại `persistentDataPath/RiseOn/Data/<guid>.data`, backup `.bak`; `.tmp` chưa promote không phải checkpoint. Envelope chứa slot/schema/codec/version/checkpoint/digest payload và toàn envelope. Hash phát hiện hỏng bytes, không chống cheat. Recovery giữ primary lỗi thành `.rejected-*`, repair giữ checkpoint. Denied/locked/migration lỗi không thành Missing/defaults. ResetAsync explicit giữ bytes cũ và commit Missing.

Người phát hành cần kiểm target: writer dùng File.Replace khi có đích, File.Move khi tạo mới, cùng filesystem, FileStream.Flush(true). Primitive không hỗ trợ trả WriteFailed; không delete-primary fallback. Các primitive không tự chứng minh directory fsync hoặc durability khi mất điện; xem evidence nghiệm thu riêng trước phát hành.

## Consumer

Người viết consumer dùng ObserveChanges để subscribe/replay committed state mới nhất; callback có slot/version/checkpoint/cause, không payload, chỉ sau promote trên main thread. Observer lỗi được báo qua ObserverError/log, không đổi ACK của write đã commit.

Người viết consumer dùng ReadCommittedBytes(key, expected) lấy immutable snapshot qua bản sao bytes/schema/digest/checkpoint/metadata. Missing có token/metadata nhưng không bytes. EncodeSnapshot/DecodeSnapshot dùng codec/migration/validation mà không ghi. ImportAsync commit qua FIFO và expected; cause/baseline giúp tránh echo.

Người viết consumer dùng UpdateMetadataAsync với namespace, bytes và expected MetadataVersion. Mỗi namespace có CAS riêng, lần đầu default. Metadata cùng envelope/writer, không đổi payload version, không phát payload event, không đè payload mới. Data không diễn giải bytes/namespace.

Người phát triển pack khai `[assembly: DataSlot("<guid N>", "State", typeof(StateModel))]` để sinh key tại `RiseOn.Data.Generated.<tên assembly thay dấu chấm bằng dấu gạch dưới>.DataKeys`. Generator đăng ký catalog; Apply Data sinh preservation cho graph consumer. Game không cần khai lại key.

## Công cụ

Người đổi tên key dùng Preview renames → Refactor usages and Apply. Preview kết hợp Utils CodeRename với Roslyn để hợp nhất reference semantic qua mọi tổ hợp `#if` trong mỗi file Assets/embedded package, kể cả script bị loại khỏi assembly hiện tại; Delete kiểm usages cùng đường này. Preview từ chối file có hơn 10 symbol điều kiện hoặc reference không resolve được, không sửa source khi chưa chứng minh được binding. Thay file/thêm script sau preview phải preview lại. Revert sau Apply dùng applied name → previous name, bỏ draft tên chưa Apply; GUID/file save giữ nguyên. Source read-only/stale hoặc ghi artifact lỗi trả lỗi và khôi phục source/settings đã sửa; lỗi khôi phục liệt kê đường dẫn cần xử lý. Không alias tương thích.

Người kiểm dữ liệu mở **RiseOn > Data > Inspector**, chọn Simulation/Runtime rõ ràng. Editor Boot dùng `Library/RiseOn/DataSimulation/Store`; fixture Inspector riêng dùng `Library/RiseOn/DataSimulation/Inspector/Store`, cùng engine/queue/Newtonsoft. Chọn Runtime dùng chính writer của DataSdk đang chạy; không mở writer thứ hai hoặc tự mở player save. Load draft giải mã typed object qua Odin; Save dùng token lúc đọc, stale/error giữ draft. Create draft explicit khi Missing, Save validate. Fixture có inject primary/backup hỏng, schema tương lai, disk-full, denied, gián đoạn promote/import marker và reset xác nhận. Runtime Debug xem status/version/schema/queue, đọc snapshot explicit và Flush; không tự log payload.

Người viết game nhận RODA001 semantic khi File/Stream/PlayerPrefs có thể bypass save API trong assembly tham chiếu Data. Literal root Assets/Packages/Library/Logs được bỏ qua; path động cần review. Importer hoặc IO ngoài save dùng pragma cục bộ kèm lý do. Analyzer và guard bytes/version có giới hạn, không phát hiện mọi writer ngoài process.

## Thành phần

Người đọc source xem [catalog/codec](Runtime/Catalog/README.md), [store](Runtime/Store/README.md), DataSdk, DataBootStep, Editor và Generator~.

## Kiểm thử

Người phát triển chạy EditMode `RiseOn.Data.Tests`, PlayMode `RiseOn.Data.PlayTests`; Roslyn harness qua `tools/test_generator.py --workdir <thư mục thử>`; rename semantic/nhánh điều kiện qua `tools/test_rename.py --workdir <thư mục thử>`. `tools/build_generator.py` tái tạo DLL deterministic bằng compiler Unity 6000.3.19f1, Roslyn 4.3.1, netstandard.library 2.0.3 trong NuGet cache. `tools/acceptance~` dành riêng cho project thử mobile/stripping, không tự chạy trong game.

## Lịch sử thay đổi

Người nâng cấp xem [CHANGELOG](CHANGELOG.md) để biết API và cách tích hợp.

## Giấy phép

Người phân phối xem [MIT](LICENSE.md).
