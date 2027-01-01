# Sao lưu và kiểm tra hóa đơn trước phát hành

Chưa triển khai bản có chỉ mục duy nhất nếu còn số hóa đơn trùng. Không xóa hóa đơn, không sửa bằng điều kiện chỉ dựa vào InvoiceNumber. Dùng quyền đọc và không chia sẻ dữ liệu khách hàng.

## 1. Tạo bản sao lưu độc lập

Nếu đã cài [backup định kỳ](README.md), chạy `sudo bash deploy/backup/run-nightly.sh` từ thư mục ứng dụng trên VPS. Kiểm tra manifest thành công trên B2 và chạy `sudo bash deploy/backup/drill-restore.sh`. Đọc cấu hình trước khi chạy vì pipeline còn đồng bộ RustFS và áp dụng chính sách lưu trữ. Nếu chưa cài hoặc chỉ muốn sao lưu database trước phát hành, làm theo các bước bên dưới.

MongoDB production đang chạy standalone. Chọn cửa sổ bảo trì, chờ hết QR đang mở và tạm ngừng mọi nguồn ghi, kể cả worker, trong lúc dump. Đảm bảo có người theo dõi webhook cần gửi lại. Không dừng MongoDB. Một bản dump trong lúc đang ghi có thể không nhất quán giữa các collection.

Trên Mac, dùng SSH có quyền Docker trên VPS. Cần có `age` (có thể cài bằng `brew install age`). Chạy trong Bash. Thay tên máy SSH khi cần. Dùng mật khẩu mã hóa mạnh và lưu vào kho mật khẩu ngoài máy. Dữ liệu được chuyển qua SSH và mã hóa trên Mac.

```bash
set -eo pipefail
umask 077
host=root@srv2265408
mkdir -p "$HOME/soulpilates-backups"
archive="$HOME/soulpilates-backups/soulpilates-$(date -u +%Y%m%dT%H%M%SZ).archive.gz.age"
ssh -T "$host" 'docker exec -i soulpilates-prod-mongo sh -s' <<'REMOTE' | age -p -o "$archive.partial"
set -eu
exec mongodump --quiet --db soulpilates --archive --gzip \
  --authenticationDatabase admin --username "$MONGO_INITDB_ROOT_USERNAME" \
  --password "$MONGO_INITDB_ROOT_PASSWORD"
REMOTE
test -s "$archive.partial"
mv "$archive.partial" "$archive"
shasum -a 256 "$archive" > "$archive.sha256"
shasum -a 256 -c "$archive.sha256"
printf '%s\n' "$archive"
```

Chỉ khi lệnh thành công mới coi tệp là bản sao lưu. Mở lại nguồn ghi khi kết thúc cửa sổ bảo trì và kiểm tra các giao dịch đến trong thời gian đó. Lưu thêm một bản ở nơi khác. Sao lưu riêng `prod.env` trong kho bí mật (cần JWT_SECRET để giải mã cấu hình), Nginx và RustFS. Lệnh trên chỉ sao lưu database soulpilates, không gồm người dùng MongoDB trong admin.

## 2. Khôi phục thử trên Mac

Từ thư mục gốc repo trong cùng phiên Bash, dùng MongoDB tạm không mở cổng. Đảm bảo đủ dung lượng và Docker đang chạy. Nếu ở phiên khác, gán lại biến archive và bật `set -eo pipefail`.

```bash
(
  drill=$(docker run -d --rm --network none mongo:8)
  trap 'docker rm -fv "$drill" >/dev/null' EXIT
  for i in {1..45}; do
    docker exec "$drill" mongosh --quiet --eval 'db.adminCommand({ping:1})' >/dev/null 2>&1 && break
    sleep 1
  done
  age -d "$archive" | docker exec -i "$drill" mongorestore --archive --gzip --stopOnError
  docker exec "$drill" mongosh --quiet soulpilates --eval 'printjson({invoices:db.Invoices.countDocuments(),payments:db.Payments.countDocuments()})'
  docker exec -i "$drill" mongosh --quiet soulpilates < deploy/backup/inspect-duplicate.js
)
```

Đối chiếu số lượng với nguồn tại thời điểm sao lưu. Kiểm tra kết quả khôi phục không có tài liệu lỗi. Không dùng container production hoặc staging làm đích khôi phục thử.

## 3. Xử lý SP-INV-260703-0007

Đối chiếu hai _id với chứng từ đã gửi, phiếu thu, lượt học, gói tập, tồn kho, hoa hồng và sao kê. Phân biệt hai trường hợp trước khi thao tác.

- **Hai giao dịch khác nhau**. Giữ số gốc cho hóa đơn có chứng từ xác nhận. Với hóa đơn kia, kiểm tra quy định nội bộ và tình trạng phát hành. Nếu được phép đổi số CRM, chọn số chưa dùng sau số lớn nhất ngày 03/07/2026, kiểm tra cả InvoiceCounters và số đã giữ cho QR. Không mặc định 0008 còn trống. Giữ nguyên _id và các liên kết. Không tự sửa số chứng từ thuế đã phát hành.
- **Một nghiệp vụ bị ghi hai lần**. Xác định bản đúng, đối soát các bút toán và các quyền lợi đã cấp. Dùng quy trình hủy hoặc điều chỉnh được phê duyệt. Chỉ hủy trạng thái vẫn chưa đủ vì chỉ mục bao gồm cả VOIDED. Sau khi xử lý nghiệp vụ, cấp số CRM riêng cho bản trùng nếu được phép. Không tạo khoản hoàn tiền nếu thực tế chỉ thu một lần.

Thử trên bản khôi phục trước. Khi sửa thật, tạm ngừng ghi, sao lưu mới, chỉ cập nhật theo cả _id đã xác minh và số cũ, kiểm tra đúng một bản ghi thay đổi và lưu dấu vết người thực hiện, lý do, số cũ và mới. Chạy lại truy vấn trong [hướng dẫn SePay](../SEPAY.md) trên production. Chỉ triển khai khi kết quả là mảng rỗng.

Tham khảo [mongodump](https://www.mongodb.com/docs/database-tools/mongodump/) và [mongorestore](https://www.mongodb.com/docs/database-tools/mongorestore/).
