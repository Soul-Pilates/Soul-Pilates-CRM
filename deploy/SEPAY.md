# VietQR qua SePay

Trên cả staging và production, nếu SePay gửi thời gian có giây bằng 00 trong đúng phút tạo QR, CRM chấp nhận mốc đầu phút đó. Các thời điểm khác giữ dung sai 1 giây. QR vẫn phải còn hiệu lực khi xử lý webhook. Giao dịch sai thời gian trên đơn đang chờ được ghi nhận với lý do `INVALID_TRANSACTION_TIME`.

## Chạy thử ở staging

Với bản ghi thử đã bị từ chối, tạo giao dịch mô phỏng mới vì CRM giữ kết quả theo ID giao dịch. Nếu QR hết hạn, mở lại phần thu còn lại để lấy mã mới.

1. Trong Test mode của SePay, chọn tài khoản nhận thử. Vào **Công ty → Cấu hình chung → Cấu trúc mã thanh toán**, bật tiền tố `SP`, loại **Số nguyên**, tối thiểu và tối đa đều 13 chữ số. Kiểm tra thử `SP1234567890123`. Dùng tài khoản chuyển khoản thường, không dùng VA riêng cho từng đơn.
2. Áp dụng riêng khối `location = /api/payment/sepay/webhook` trong [staging.conf](nginx/staging.conf) vào vhost HTTPS của staging. Giữ giới hạn IP với các đường dẫn khác. Kiểm tra bằng `sudo nginx -t && sudo systemctl reload nginx`. Production đã proxy /api/.
3. Tạo webhook **Tiền vào** cho đúng tài khoản, URL `https://staging.soulpilates.com.vn/api/payment/sepay/webhook`, chọn HMAC-SHA256, bật **Dùng để xác thực thanh toán**, retry lỗi máy chủ và cảnh báo lỗi. Không lọc mã để có thể đối soát cả giao dịch thiếu mã.
4. Sau khi deploy, vào **Admin → Settings → Payments → VietQR · SePay**. Nhập tên ngân hàng đúng trường `gateway` của webhook, BIN 6 chữ số, số tài khoản đúng trường `accountNumber` (giữ số 0 đầu), tên chủ tài khoản và tiền tố. Tiền tố mặc định là SP, cho phép 2–6 chữ cái A–Z. Trên SePay phải cấu hình cùng tiền tố và đúng 13 chữ số.
5. **Xem trước QR** tạo mẫu 10.000 ₫ với mã kết thúc bằng 0, không tạo đơn. Chỉ kiểm tra thông tin, không chuyển tiền. Nhập khóa HMAC vào **Khóa ký webhook**, bật tạo mã mới và bấm **Lưu cấu hình SePay**. Bật và lưu cả tùy chọn thanh toán trực tuyến chung. Tải lại trang để kiểm tra. Để trống khóa trong lần lưu tiếp theo sẽ giữ khóa đã mã hóa. Chỉ Admin được sửa. Không cần thêm biến SePay trên VPS hoặc khởi động lại backend khi cập nhật.
6. Tạo đơn đặt cọc. Kiểm tra ngân hàng, chủ tài khoản, số tiền và nội dung khi quét QR, không chuyển tiền thật trên staging. Dùng **Mô phỏng giao dịch** trong Test mode với đúng nội dung SP và số tiền. Xác nhận booking, hóa đơn và số dư. Gửi lại webhook và kiểm tra chỉ có một khoản thu. Thử thanh toán đủ, mua gói, mở lại QR phần còn lại, đổi sang tiền mặt và hoàn tác. Thử sai tiền và mã đã hủy, kiểm tra không có khoản thu tự động.

## Chuyển sang live

1. Chờ các QR payOS đang mở hoàn tất hoặc hết hạn. Giữ khóa payOS và webhook cũ để đối soát. Không đổi tên collection PayOsAttempts. Xem Provider để phân biệt kênh.
2. Lặp lại cấu hình trên với tài khoản live trong Admin production, khóa riêng và URL https://soulpilates.com.vn/api/payment/sepay/webhook. Kiểm tra bằng một đơn nhỏ trước khi mở rộng. Không thay tài khoản nhận khi QR còn hiệu lực.
3. Mỗi ca đối chiếu giao dịch SePay với SePayEvents (khóa _id là id giao dịch dạng chuỗi), PaymentReviews và Payments.SettlementReference (SEPAY:<id>). Nếu thiếu webhook, kiểm tra lịch sử gửi trên SePay và gửi lại. Chưa có tiến trình kéo giao dịch từ API SePay. Không thu tiền lần nữa khi chưa đối soát.
4. Hủy QR chỉ đóng đơn nội bộ. Ảnh đã lưu vẫn có thể chuyển khoản. Chỉ tự ghi nhận tiền vào đúng ngân hàng, tài khoản, mã và số tiền khi đơn còn chờ và chưa hết hạn. Sai tiền, thiếu mã, chuyển lần hai hoặc webhook đến sau khi đóng đơn đều cần kiểm tra thủ công. Không tự hoàn tiền. Khi cần tạm dừng, tắt thanh toán online và giữ webhook cho các đơn đang mở.

[Tích hợp webhook](https://developer.sepay.vn/vi/sepay-webhooks/tich-hop-webhook) · [Chữ ký HMAC](https://developer.sepay.vn/vi/sepay-webhooks/xac-thuc)


## Quản trị

Cấu hình nằm trong SePaySettings của từng môi trường. Script đồng bộ danh mục không sao chép collection này. Không sao chép toàn bộ database production sang staging. Khóa được mã hóa bằng SettingsEncryptionHelper với JwtSettings:Secret. Trước khi xoay khóa JWT, hoàn tất các đơn đang mở và chuẩn bị nhập lại khóa webhook. Bản export JSON của CRM không chứa khóa này.

Khi còn QR hiệu lực hoặc đơn đang ghi nhận, có thể tắt tạo QR mới nhưng chưa thể đổi BIN, ngân hàng, số tài khoản, tiền tố hoặc khóa ký. Việc tắt tạo QR không tắt tiếp nhận webhook. Khi chuyển tài khoản, đợi hết giao dịch chờ và kiểm tra lại cấu hình webhook phía SePay.
