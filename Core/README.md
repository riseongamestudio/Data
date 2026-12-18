# RiseOn Data

`com.riseon.data` lưu snapshot local theo typed key trên Unity 6000.7.0f1. Pack chỉ đọc và ghi schema hiện tại của từng key. Dữ liệu có schema khác sẽ được báo `UnsupportedSchema` và không bị thay thế.

## API

Game tạo catalog trong **Project Settings > RiseOn > Data**, khai model concrete public, GUID ổn định, symbol C#, schema hiện tại và validator `IDataContract<T>`. Apply sinh `Assets/RiseOn/Data/Generated/DataKeys.g.cs` cùng `link.xml`.

```csharp
var read = DataSdk.Load(DataKeys.Progress);
if (read.Code == DataCode.Missing) {
    var result = await DataSdk.SaveAsync(DataKeys.Progress, new PlayerProgress(), read.Version);
}
```

`DataSdk` cung cấp `Load`, `SaveAsync`, `FlushAsync`, `ObserveChanges`, `ReadCommittedBytes`, `EncodeSnapshot`, `DecodeSnapshot`, `ImportAsync`, `UpdateMetadataAsync` và `ResetAsync`. Mọi API chạy trên Unity main thread. Snapshot được kiểm tra concrete type, validator và expected version trước khi đưa vào FIFO writer.

## Lưu trữ

File nằm tại `persistentDataPath/RiseOn/Data/<guid>.data`, cùng backup `.bak`. Writer dùng temporary file, kiểm tra bytes, promote và checkpoint. Primary hỏng được phục hồi từ backup; nếu cả hai không hợp lệ thì trả `Corrupt` hoặc `RecoveryRequired`. `ResetAsync` là thao tác chủ động để tạo trạng thái Missing.

## Cài đặt

```json
{
  "scopedRegistries": [
    { "name": "RiseOn", "url": "https://upm.riseongamestudio.com", "scopes": ["com.riseon"] }
  ],
  "dependencies": { "com.riseon.data": "5.0.4" }
}
```

Unity tối thiểu là 6000.7.0f1. Odin, Bootstrap, Core, Serialization và Newtonsoft JSON dùng các phiên bản trong `package.json`.

## Công cụ

Mở **RiseOn > Data > Inspector** để kiểm simulation store hoặc store đang chạy. Build guard chặn catalog chưa Apply, model không hợp lệ và artifact stale. Không tự động sửa source hay asset.

## Kiểm thử

Chạy EditMode `RiseOn.Data.Tests` và PlayMode `RiseOn.Data.PlayTests`. Build Android/IL2CPP phải được kiểm trên Unity 6000.7.0f1 trước khi phát hành.

Xem [LICENSE](LICENSE.md).
