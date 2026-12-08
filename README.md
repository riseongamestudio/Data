# Data

Dành cho người tích hợp: [Core](Core/README.md) chứa `com.riseon.data`, lõi lưu snapshot local; [Cloud](Cloud/README.md) chứa `com.riseon.data.cloud`, đồng bộ snapshot với Saved Games của nền tảng qua Auth. Game chỉ dùng local cài Core độc lập.


Người bảo trì chạy các script trong `tools/` cần checkout Utils 6 đặt cạnh Data
(`../Utils/tools/process_progress.py`), hoặc đặt `RISEON_UTILS_TOOLS` trỏ tới thư
mục `tools` của checkout Utils tương ứng trong môi trường của lệnh. Các script
dùng chung supervisor từ Utils: tiếp tục khi CPU/output/file log tiến triển,
báo treo sau 300 giây không hoạt động, Ctrl+C dừng và thu hồi cây tiến trình.
Giới hạn này là khoảng im lặng, không phải deadline của compiler/generator.
Probe Apple gửi cùng supervisor lên host để đo CPU công việc ở đúng host; SSH
vẫn dùng chính sách phát hiện kết nối chết của OpenSSH. Không đổi biến môi
trường tài khoản hoặc PATH để chạy các script này.

Người bảo trì CI dùng workflow `Generator source parity`: job tự checkout
`riseongamestudio/Utils` tại commit `3070f8bab312090f45632fb0fdf00380252ef610`
vào `.ci-utils` và truyền `RISEON_UTILS_TOOLS` cho cả entrypoint lẫn compiler/test
con. Job không cần có sẵn checkout Utils bên cạnh Data. Người phát hành phải đưa
commit Utils đã pin lên remote trước khi đưa workflow Data lên remote; khi hòa
nhánh hoặc đổi pin, kiểm lại parity DLL và test generator với đúng commit đó.
Lịch sử CI/tooling nằm trong [CHANGELOG](CHANGELOG.md) ở gốc repo; các package
vẫn giữ lịch sử riêng trong thư mục của chúng.

Người bảo trì dùng [ma trận Debug](tools/README.md) để kiểm module khi có/vắng Debug, sai major và không Odin trên project riêng.
