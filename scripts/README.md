# Công cụ vận hành Soul Pilates

Các đường dẫn bên dưới tính từ thư mục gốc repository.

| Đường dẫn | Mục đích |
|---|---|
| [deploy-prod.sh](deploy-prod.sh) | Cập nhật nhánh `main` và triển khai production tại `/opt/soulpilates`. |
| [deploy-staging.sh](deploy-staging.sh) | Triển khai staging từ checkout riêng, mặc định dùng nhánh `develop`. |
| [sync-staging-catalog.sh](sync-staging-catalog.sh) | Đồng bộ có chọn lọc dữ liệu danh mục lên staging. Kiểm tra trước với `--dry-run`. |
| [storage/bootstrap-buckets.sh](storage/bootstrap-buckets.sh) và [bản PowerShell](storage/bootstrap-buckets.ps1) | Khởi tạo bucket và cấp quyền đọc công khai cho nội dung bucket. |

Xem [triển khai staging](../STAGING-SETUP.md) và [cấu hình storage](../STORAGE.md).

## Công cụ dữ liệu

- [CSV mẫu](../Tools/SoulPilates.Migration/Samples/) dùng cho [Migration CLI](../Tools/SoulPilates.Migration/). Kiểm tra database bằng `dotnet run --project Tools/SoulPilates.Migration -- ping` trước khi nhập.
- [Demo seed](../Tools/Demo/demo-seed.js) **xóa database `soulpilates` trước khi tạo dữ liệu**. Chỉ dùng trên MongoDB thử nghiệm biệt lập.
- [Data fixes](../Tools/Archive/data-fixes/) và [Washout](../Tools/Archive/washout/) lưu các script cũ để đối chiếu. Một số script ghi trực tiếp vào MongoDB. Kiểm tra môi trường và schema trước khi dùng lại.
