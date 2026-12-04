# Catalog và codec

Dành cho người tích hợp game: key có GUID bền; symbol chỉ là tên code. Apply sinh typed factory và preservation; runtime không tra type bằng reflection để đăng ký. Newtonsoft thực thi JSON serialization theo contract của nó; settings codec riêng không kế thừa JsonConvert.DefaultSettings của game.

Dành cho chủ model: schema/migration/validation/importer thuộc game. Load decode lại từ bytes committed để không chia sẻ model mutable với cache. Migration không ghi file và không phát thưởng. Consumer slot attribute là đầu vào generator; Data không tham chiếu consumer.
