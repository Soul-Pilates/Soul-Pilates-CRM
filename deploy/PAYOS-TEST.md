# Kiểm thử thanh toán trên máy cá nhân

## Giả lập không chuyển tiền

Chạy từ thư mục gốc với Docker Desktop, OpenSSL và shell.

```sh
sh scripts/run-payment-demo.sh
```

Mở [đăng nhập khách](http://localhost:4322/login/) bằng `guest@studio.test` hoặc [đăng nhập quản trị](http://localhost:4322/admin/login/) bằng `admin@studio.test`. Hai tài khoản mẫu dùng chung mật khẩu ngẫu nhiên của môi trường này trong dòng `AdminSeed__Password` ở `payos.mock.env`. Trên macOS, có thể sao chép riêng mật khẩu bằng lệnh sau.

```sh
sed -n 's/^AdminSeed__Password=//p' payos.mock.env | tr -d '\n' | pbcopy
```

Dùng đúng tên máy `localhost`, kể cả khi quay lại trang thanh toán. Chỉ dùng thông tin thử. Không nhập khóa payOS. Bản giả lập chạy riêng ở cổng 4322 và 5081, dùng MongoDB riêng, không dùng khóa JWT của bản 4321. Khi khởi động, API bổ sung lớp Demo Pilates lúc 10 giờ trong bảy ngày tiếp theo. Không công khai bản này ra Internet.

1. Vào [Đặt lớp](http://localhost:4322/booking/), chọn Demo Pilates ngày mai. Chọn cọc qua VietQR, kể cả khi tài khoản đã có gói. Với lớp 1.000.000đ, kiểm tra trang giả lập ghi đúng 300.000đ.
2. Chọn thành công hoặc gửi hai thông báo. Mở [Lịch tập của tôi](http://localhost:4322/my-bookings/), kiểm tra còn 700.000đ. Chọn thanh toán phần còn lại hoặc mở cùng hóa đơn từ [quản trị](http://localhost:4322/admin/invoices/) để thu tại POS. Chọn QR để mở trang giả lập, hoặc chuyển sang tiền mặt và xác nhận sau khi hệ thống cho phép.
3. Kiểm tra một hóa đơn có hai khoản thu, số dư 0. Nếu chọn chờ tự tra cứu, đợi khoảng 30 giây. Nếu chọn thất bại hoặc hết hạn, xác nhận không tăng số đã thu. Lỗi thanh toán được mô phỏng bằng trạng thái CANCELLED.
4. Vào [Mua gói](http://localhost:4322/packages/), chọn gói và thanh toán. Kiểm tra [Gói của tôi](http://localhost:4322/my-package/) tăng đúng một gói. Chọn gói khác nếu vừa mua cùng gói trong vòng hai phút.

Chạy kiểm thử tự động với Node.js 22 bằng `node scripts/test-payment-demo.mjs`. Mỗi lần chạy sử dụng một lớp mẫu chưa đặt, ghi một hóa đơn thử và thử lại cùng liên kết sau khi kết thúc. Các trường hợp gồm thất bại, hết hạn, lặp thông báo, hai yêu cầu số dư cùng lúc và tác vụ tra cứu khi không có webhook. Dữ liệu được giữ lại khi dừng bằng `docker compose -f docker-compose.mock.yml down`.

Mã giả lập chỉ biên dịch khi chỉ định `PaymentBuild=PAYOS_SIMULATOR`. Nó thay cổng thanh toán bằng dữ liệu thử, dùng chung logic ghi sổ và xử lý thông báo. Nó không kiểm tra kết nối ngân hàng hay chữ ký payOS thật. Các kiểm thử HTTP có chữ ký mô phỏng ở [hướng dẫn 1A](PAYOS-1A.md).

## Kiểm tra HTTPS với kênh thật khi được phép

Chỉ áp dụng cho [bản local chuẩn](PAYOS-1A.md) ở cổng 4321. Chỉ dùng kênh riêng được công ty cho phép, tránh đổi webhook đang phục vụ khách. Không sử dụng thông tin thật trong bản giả lập.

```sh
docker compose -f docker-compose.local.yml -f docker-compose.live-test.yml up -d callbacks
```

Proxy ở `127.0.0.1:5082` chỉ nhận POST webhook và GET trang trả về. Khi có phê duyệt, trỏ tunnel HTTPS vào đúng cổng đó. Không trỏ vào cổng web, API hay MongoDB. Với tên miền HTTPS được cấp, cấu hình như sau.

- Trong CRM, nhập Return URL `https://<tên-miền>/payment-result/`. Proxy chuyển trình duyệt về localhost:4321 trên cùng máy, giữ mã đơn và mã liên kết. Kiểm thử trên máy đang chạy Docker.
- Trong payOS, đăng ký `https://<tên-miền>/api/payment/payos/webhook`. Địa chỉ localhost hiển thị ở Admin chỉ dùng được từ máy cá nhân.
- Trước khi chuyển tiền thật, kiểm tra người nhận và hạn mức. Sau thử nghiệm, tắt nhận đơn mới, xác nhận không còn giao dịch chờ, gỡ cấu hình webhook thử và ngừng tunnel. Dừng proxy bằng `docker compose -f docker-compose.local.yml -f docker-compose.live-test.yml stop callbacks`.
