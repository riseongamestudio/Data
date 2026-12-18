# Catalog

Mỗi `DataKey<T>` có GUID, symbol, schema hiện tại, concrete model và validator `IDataContract<T>`. Generator tạo factory typed và linker artifact. Runtime đăng ký catalog khi load assembly, không tra type bằng dữ liệu ngoài catalog.

Model phải là class concrete có constructor public không tham số. JSON không cho phép `UnityEngine.Object`, interface, `object`, subtype hoặc converter không được hỗ trợ. Dictionary chỉ dùng key string. Validator chạy trước commit.
