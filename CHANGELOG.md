# Lịch sử CI và tooling

Dành cho người bảo trì repo; lịch sử package nằm trong từng thư mục package.

## [Unreleased]

### Sửa

- Workflow kiểm generator tự checkout Utils tools tại revision cố định và truyền đường dẫn cho entrypoint cùng các tiến trình con, để parity DLL và test chạy được từ checkout Data sạch. Người phát hành đưa commit Utils đã pin lên remote trước workflow Data.
