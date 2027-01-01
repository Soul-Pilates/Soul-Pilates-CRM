# VietQR qua SePay

Trên cả staging và production, nếu SePay gửi thời gian có giây bằng 00 trong đúng phút tạo QR, CRM chấp nhận mốc đầu phút đó. Các thời điểm khác giữ dung sai 1 giây. QR vẫn phải còn hiệu lực khi xử lý webhook. Giao dịch sai thời gian trên đơn đang chờ được ghi nhận với lý do `INVALID_TRANSACTION_TIME`.

## Chạy thử ở staging

Với bản ghi thử đã bị từ chối, tạo giao dịch mô phỏng mới vì CRM giữ kết quả theo ID giao dịch. Nếu QR hết hạn, mở lại phần thu còn lại để lấy mã mới.

1. Trong Test mode của SePay, chọn tài khoản nhận thử. Vào **Công ty → Cấu hình chung → Cấu trúc mã thanh toán**, bật tiền tố `SP`, loại **Số nguyên**, tối thiểu và tối đa đều 13 chữ số. Kiểm tra thử `SP1234567890123`. Dùng tài khoản chuyển khoản thường, không dùng VA riêng cho từng đơn.
2. Áp dụng riêng khối `location = /api/payment/sepay/webhook` trong [staging.conf](nginx/staging.conf) vào vhost HTTPS của staging. Giữ giới hạn IP với các đường dẫn khác. Kiểm tra bằng `sudo nginx -t && sudo systemctl reload nginx`. Production đã proxy /api/.
3. Tạo webhook **Tiền vào** cho đúng tài khoản, URL `https://staging.soulpilates.com.vn/api/payment/sepay/webhook`, chọn HMAC-SHA256, bật **Dùng để xác thực thanh toán**, retry lỗi máy chủ và cảnh báo lỗi. Không lọc mã để có thể đối soát cả giao dịch thiếu mã.
4. Sau khi deploy, vào **Admin → Settings → Payments → VietQR · SePay**. Nhập tên ngân hàng đúng trường `gateway` của webhook, BIN 6 chữ số, số tài khoản đúng trường `accountNumber` (giữ số 0 đầu), tên chủ tài khoản và tiền tố. Tiền tố mặc định là SP, cho phép 2–5 chữ cái A–Z. Trên SePay phải cấu hình cùng tiền tố và đúng 13 chữ số.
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

## Số hóa đơn và mã chuyển khoản

Ví dụ hóa đơn `SP-INV-261231-0002` có mã đặt cọc `SP2612310002001` và mã thu phần còn lại `SP2612310002002`. Giữ cấu hình SePay gồm tiền tố của studio và 13 chữ số. Sau tiền tố là ngày giữ số theo giờ Việt Nam (yyMMdd), thứ tự hóa đơn trong ngày (4 chữ số), rồi lần tạo QR (3 chữ số). Mở lại QR đang chờ không tăng số lần. QR hủy hoặc hết hạn không được cấp lại cho giao dịch khác. Thu tiền mặt không tiêu thụ hậu tố QR.

Hệ thống giữ số khi tạo QR và chỉ tạo hóa đơn online khi xác nhận thanh toán. Ngày trên số có thể khác ngày phát hành nếu thanh toán qua nửa đêm. Đơn bỏ dở có thể để trống số. Mỗi ngày có tối đa 9.999 số, mỗi hóa đơn có tối đa 999 hậu tố. Khi hết số hệ thống dừng cấp, không quay vòng. Hóa đơn nhập từ ngoài không có định dạng chuẩn vẫn dùng mã QR độc lập. Không đổi số hóa đơn hay mã QR đã tạo trước khi triển khai.

Trong Admin → Invoices, tìm bằng mã SePay đầy đủ hoặc mã tham chiếu ngân hàng của giao dịch thành công. Chi tiết khoản thu hiển thị mã QR và mã ngân hàng nếu có dữ liệu. Mã QR đã hủy liên kết với hóa đơn không chứng minh rằng khách đã thanh toán.

### Trước khi triển khai

Kiểm tra dữ liệu cũ trong mongosh trên từng môi trường. Nếu truy vấn sau trả về dòng, cần đối soát các số trùng trước khi triển khai vì MongoDB sẽ từ chối tạo chỉ mục duy nhất. Không tự đổi số hóa đơn đã phát hành.

```javascript
db.Invoices.aggregate([
  { $match: { InvoiceNumber: { $gte: "SP-INV-", $lt: "SP-INV." } } },
  { $group: { _id: "$InvoiceNumber", count: { $sum: 1 } } },
  { $match: { count: { $gt: 1 } } }
])
```

Triển khai đồng bộ các backend để tránh chạy song song hai cách cấp số. MongoDB tự tạo chỉ mục `ux_studio_invoice_number` và collection `InvoiceCounters`. Bộ đếm ngày khởi tạo từ số lớn nhất đang có trong ngày đó. Sao lưu và khôi phục InvoiceCounters cùng Invoices và PayOsAttempts, không xóa bộ đếm khi dọn đơn hết hạn.

## Hoàn tác thu tiền mặt

Nếu quầy xác nhận nhầm và chưa nhận tiền mặt, Admin hoặc Accountant mở hóa đơn gốc, chọn **Hoàn tác thu tiền mặt** và nhập lý do. Chọn **Hoàn tác và mở VietQR** để thu lại qua SePay hoặc **Chỉ hoàn tác** để giữ số dư chờ thu. Kiểm tra hóa đơn trở lại PARTIAL, giữ nguyên khoản cọc và có dòng âm bù cho khoản thu nhầm. Việc đổi nhãn phương thức thanh toán không thay thế bước thu tiền. Nếu khách đã chuyển khoản, hãy đối soát trước khi thu thêm.

## Đối soát giao dịch

Trước khi triển khai, [sao lưu, khôi phục thử và kiểm tra số hóa đơn trùng](backup/BEFORE-RELEASE.md).

1. Trong **Admin → Settings → Payments → VietQR · SePay**, cấu hình token API có quyền đọc giao dịch và UUID của tài khoản nhận từ [danh sách tài khoản SePay](https://developer.sepay.vn/vi/sepay-api/v2/tai-khoan-ngan-hang/danh-sach). UUID khác số tài khoản ngân hàng. Dùng token riêng cho từng môi trường, chọn Sandbox khi thử và bỏ chọn khi dùng Live. Khóa HMAC chỉ dùng cho webhook. Nếu chưa cấu hình API, vẫn có thể xem hồ sơ do webhook tạo.
2. Admin hoặc Accountant vào **Invoices → Đối soát SePay** (`/admin/reconciliation`). Chạy thủ công để kiểm tra tiền vào trong 24 giờ gần nhất. Nếu bật tự động, hệ thống chạy mỗi 15 phút, bỏ qua 2 phút mới nhất để chờ webhook. Mỗi lần đọc tối đa 100 trang, mỗi trang 100 giao dịch. Nếu đồng bộ lỗi, kiểm tra lại trước khi kết luận đã đối soát đủ.
3. Đối chiếu mã, số tiền và tham chiếu ngân hàng với hóa đơn và phiếu thu. UUID trong [API giao dịch](https://developer.sepay.vn/vi/sepay-api/v2/giao-dich/danh-sach) khác ID webhook. Nếu thiếu webhook, kiểm tra sao kê và lịch sử nhận trước khi yêu cầu gửi lại. Giao dịch đã bị từ chối cần kiểm tra thủ công.
4. Ghi lý do khi đóng hoặc mở lại hồ sơ. Thao tác này chỉ cập nhật hồ sơ đối soát. Việc đồng bộ không tự ghi tiền, hoàn tiền hay sửa hóa đơn. Kiểm tra riêng các phiếu thu CRM thiếu trên sao kê và các giao dịch ngoài cửa sổ 24 giờ.
