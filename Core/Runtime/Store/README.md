# Local store

Store quản lý một file `<guid>.data` và backup `.bak` cho mỗi key. Writer kiểm bytes hiện tại, ghi temporary cùng filesystem, validate envelope, ghi backup rồi promote primary. Chỉ sau promote thành công cache và observer mới được cập nhật.

Store yêu cầu Unity main thread và một writer duy nhất cho mỗi thư mục. `StoreFiles.Fault` chỉ dành cho fixture test. File thay đổi ngoài writer trả `ExternalChange`; file hỏng trả `Corrupt` hoặc `RecoveryRequired`. `ResetAsync` tạo trạng thái Missing sau khi lưu trữ bản bytes hiện tại.
