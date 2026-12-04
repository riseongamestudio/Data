# Local store

Dành cho người bảo trì writer: chỉ promote thành công mới thay committed cache và phát payload event. Temp/backup nằm cùng filesystem với primary. Backup chỉ nhận primary đã qua envelope/decode/validate; recovery giữ backup tới khi primary sửa thành công. Không delete primary rồi move để mô phỏng replace.

Dành cho người viết consumer: payload version và metadata version là token opaque. Metadata-only envelope vẫn có thể biểu diễn Missing. Store yêu cầu Unity main thread/SynchronizationContext; chỉ IO chạy worker, codec/importer/validation và callback chạy main thread. Một store có writer riêng từng slot; không mở hai store cùng thư mục. Guard so sánh bytes trước ghi phát hiện một số thay đổi bên ngoài, không thay thế quyền sở hữu writer.

Dành cho người viết test: StoreFiles.Fault là điểm inject nội bộ cho phase đọc/ghi/verify/backup/promote/repair/marker. Test tạo thư mục fixture riêng và giữ evidence dưới Library. Power loss, directory fsync và crash của hệ điều hành cần kiểm riêng trên target.
