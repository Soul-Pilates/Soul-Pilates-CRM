# Build trên GitHub và triển khai từ GHCR

Workflow [CRM images](../.github/workflows/build-images.yml) chạy kiểm thử Compose, script release, Nginx và .NET với MongoDB tạm. Runner Linux x86-64 build cả hai Dockerfile bằng BuildKit. Frontend nhận PUBLIC_API_URL ngay khi build. Không đưa file env của VPS vào GitHub.

| Sự kiện | Kết quả khi kiểm thử và build thành công |
|---|---|
| PR vào develop hoặc main | Kiểm tra build, không publish |
| Push nhánh ci/* | Chỉ publish staging-SHA khi commit cuối có `[publish-staging]` |
| Push hoặc merge vào develop | Publish staging-SHA và tự động deploy khi đã bật [Staging CD](STAGING-CD.md) |
| Push hoặc merge vào main | Publish production-SHA |
| Run workflow trên một nhánh | main dùng production, các nhánh khác dùng staging |

Staging yêu cầu kiểm tra deploy, Nginx, biên dịch test và cả hai Docker build thành công. Nếu bước chạy test .NET lỗi, đọc cảnh báo và log trong Summary trước khi kiểm thử. Main và PR vào main bắt buộc test .NET thành công. Khi test lỗi, workflow vẫn thử build để lấy log nhưng chặn phát hành Production.

SHA là toàn bộ 40 ký tự của commit. Xem tag trong phần Summary của lần chạy thành công. Cả hai image dùng cùng tag. Chờ cả hai lần push hoàn tất. Việc chạy lại workflow cùng SHA có thể ghi đè tag. Chỉ push develop được phép tự động deploy sau khi cấu hình [Staging CD](STAGING-CD.md).

## Chuẩn bị một lần

1. Kiểm tra kiến trúc VPS bằng `uname -m`. Workflow hiện build cho x86_64. Cần Docker Compose v2 và quyền đọc Git origin.
2. Sau khi merge vào develop, kiểm tra Actions → CRM images và Packages của Soul-Pilates. Xác nhận quyền tạo package của tổ chức và quyền ghi của repo cho cả crm-backend và crm-frontend nếu package đã có sẵn. Workflow dùng GITHUB_TOKEN. Không cần lưu PAT vào GitHub Actions.
3. Với package private, đăng nhập dưới đúng user chạy Docker trên VPS bằng `docker login ghcr.io -u TEN_GITHUB`. Khi được hỏi mật khẩu, nhập PAT classic có read:packages của tài khoản có quyền đọc package. Dùng credential helper và cấp quyền SSO nếu tổ chức yêu cầu. Không gửi token qua chat hay đặt trong Git.
4. Kiểm tra ổ đĩa, giữ lại các bản cần rollback. Tải image mới cần thêm dung lượng trong lúc bản cũ còn chạy.

## Staging

Làm theo [hướng dẫn tạo checkout và staging.env](../STAGING-SETUP.md). Với checkout đã tồn tại, cập nhật script trước lần chuyển đổi đầu tiên. Chỉ chạy trên checkout sạch dành riêng cho staging.

```bash
cd /opt/soulpilates-staging
git switch develop
git pull --ff-only origin develop
scripts/deploy-staging.sh
```

Script lấy SHA từ origin/develop và tải cả hai image trước khi chạy Compose. Lần đầu khởi động cả stack, gồm MongoDB, Redis và RustFS. Kiểm tra HTTP nội bộ cần API trả 401 và website trả 200. Kiểm tra tiếp qua HTTPS từ địa chỉ được phép trong Nginx. Kiểm thử với dữ liệu giả. Không kết nối tới database thật.

Để thử một nhánh đã có workflow và file Compose mới, chọn Actions → CRM images → Run workflow trên nhánh đó, chờ thành công rồi chạy `scripts/deploy-staging.sh feature/x`. Chỉ triển khai code đã review. Nếu nhánh cũ thiếu script mới, cập nhật nhánh từ develop trước.

Giới hạn mỗi container staging được đặt trong docker-compose.staging.yml. Tổng 2.25 GiB RAM và 2.15 CPU cho năm dịch vụ thường trực. Đây là giới hạn riêng từng container, không dành riêng CPU cho production. Theo dõi `docker stats --no-stream` và lỗi OOM sau khi chạy thử.

## Production sau khi nghiệm thu Staging

Giữ quy trình production hiện tại cho tới khi có bản phát hành trên main và đã xác nhận tương thích dữ liệu. Xác minh hạ tầng theo [runbook](RUNBOOK.md) trước khi chạy. Lệnh GHCR thay cả hai app, giữ nguyên dependencies.

```bash
cd /opt/soulpilates
git switch main
git pull --ff-only origin main
scripts/deploy-prod.sh --ghcr
```

Sau khi chuyển đổi, luôn dùng --ghcr hoặc --version. Lệnh deploy-prod.sh không tham số và các tùy chọn backend, frontend vẫn build local để giữ tương thích trong giai đoạn chuyển tiếp. Không chạy compose up cho ứng dụng chỉ với file base vì nó chọn lại image local. Nginx được quản lý độc lập.

## Xem phiên bản và rollback

Ghi lại tag trước mỗi lần phát hành, thay staging bằng prod để kiểm tra production.

```bash
docker inspect --format '{{.Config.Image}}' soulpilates-staging-backend soulpilates-staging-frontend
```

Nếu pull lỗi, script dừng trước khi gọi up. Nếu smoke test lỗi, container có thể đã được thay. Xem log trước khi chọn rollback.

```bash
docker logs --tail 100 soulpilates-staging-backend
docker logs --tail 100 soulpilates-staging-frontend
```

Để dùng lại bản đã biết hoạt động, truyền **chỉ SHA**, bỏ tiền tố môi trường. Chạy đúng lệnh trong checkout tương ứng.

```bash
scripts/deploy-staging.sh --version FULL_SHA
# Chỉ trên production
scripts/deploy-prod.sh --version FULL_SHA
```

--version giữ nguyên checkout, file Compose, env và dữ liệu. Kiểm tra tương thích của những thành phần này với image cũ trước. Chỉ dùng khi cả hai image vẫn có trong GHCR. Lần chuyển đổi đầu tiên từ image local chưa có bản GHCR cũ để rollback, cần giữ bản sao image local, cấu hình và backup dữ liệu.

Kiểm thử rollback trên Staging bằng hai SHA đã publish. Deploy A, deploy B, trở lại A, xác minh tag qua docker inspect và thử đăng nhập, tải ảnh, đọc dữ liệu. Sau đó trả về bản cần kiểm thử.
