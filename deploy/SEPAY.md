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

## SePay Gateway · Thẻ và NAPAS VietQRPay

Thẻ và NAPAS được tắt mặc định. Cả hai dùng chung [form POST do backend ký](https://developer.sepay.vn/vi/cong-thanh-toan/API/don-hang/form-thanh-toan) và [IPN](https://developer.sepay.vn/vi/cong-thanh-toan/IPN) riêng. Không dùng khóa webhook VietQR, API Token đối soát hoặc khóa Stripe cho cổng thẻ. Không cần thư viện mới hoặc biến môi trường riêng. Kiểm tra `PUBLIC_APP_URL` trong tệp env của môi trường đang dùng trỏ tới đúng website HTTPS. Bảo quản khóa mã hóa JWT riêng với bản sao lưu MongoDB.

### Phân biệt hai loại QR

- **VietQR chuyển khoản** hiển thị QR trực tiếp trên website và nhận webhook ngân hàng như trước.
- **NAPAS VietQRPay** chuyển khách đến SePay bằng form ký với `payment_method=NAPAS_BANK_TRANSFER`. Khách quét QR do cổng cung cấp. Không cần bật thẻ hoặc VietQR chuyển khoản. Dùng chung Merchant ID, hai khóa và đường dẫn IPN `/api/payment/sepay/card/ipn` với thẻ. Nếu đã thiết lập IPN thẻ, không tạo IPN thứ hai. Khi IPN sai phương thức, CRM chỉ tạo hồ sơ đối soát.
- Trước khi bật Live, kiểm thử NAPAS trong Sandbox cho từng luồng và kiểm tra IPN thực tế có đúng phương thức, trạng thái và tiền tệ. Nếu khác, giữ kênh tắt và kiểm tra hồ sơ đối soát.

### Thử nghiệm staging

1. Đăng ký phương thức cần dùng tại SePay. Kiểm tra trạng thái CARD và NAPAS_BANK_TRANSFER trên merchant đúng môi trường bằng giao diện SePay hoặc `sepay pg merchant get`. Trong [Sandbox](https://developer.sepay.vn/vi/cong-thanh-toan/sandbox), lấy Merchant ID và Merchant Secret Key ở phần thông tin đơn vị.
2. Vào **Admin → Settings → Payments → SePay Gateway · Thẻ và NAPAS**. Giữ Sandbox được chọn. Sao chép URL IPN. Ở staging, thêm khối `location = /api/payment/sepay/card/ipn` từ [staging.conf](nginx/staging.conf) vào server HTTPS của staging. Giữ giới hạn IP cho các trang khác. Chạy `sudo nginx -t && sudo systemctl reload nginx`. Vẫn giữ endpoint webhook của VietQR.
3. Trong **Cổng thanh toán → Cấu hình → IPN**, chọn `SECRET_KEY`. Đặt một khóa IPN ngẫu nhiên riêng, ví dụ tạo bằng `openssl rand -hex 32`. Dùng cùng khóa này ở ô IPN Secret Key trong CRM. Nhập Merchant ID và Merchant Secret Key. Bật thẻ hoặc NAPAS VietQRPay hoặc cả hai, lưu và bật tùy chọn thanh toán trực tuyến chung. Hai khóa được mã hóa trong SePayCardSettings. Để trống cả hai khi giữ cấu hình. Đợi đơn thẻ đang xử lý kết thúc trước khi đổi khóa hoặc môi trường.
4. Dùng tài khoản thử đặt cọc, trả đủ, thu số dư qua **Lịch tập của tôi** và mua gói. Xác nhận chuyển đến pay-sandbox.sepay.vn, dùng phương thức thử của SePay cho kênh đã chọn. Nếu dùng CLI để chuyển IPN Sandbox về máy phát triển, xem `sepay pg ipn listen --help` và trỏ `--forward` đến `localhost:5080/api/payment/sepay/card/ipn`. Đảm bảo địa chỉ trả về của website cũng dùng HTTPS.
5. Kiểm tra mỗi giao dịch hợp lệ chỉ có một phiếu thu. Thử riêng NAPAS khi đã tắt thẻ và VietQR chuyển khoản. Thử đóng tab trước khi IPN đến, lỗi thẻ, hủy, IPN lặp, sai số tiền, hai giao dịch cùng đơn và IPN đến sau khi hết hạn. Trang trả về phải đợi trạng thái từ backend. Lệnh kiểm thử tự động với MongoDB thử nghiệm là `dotnet test SoulPilates.Tests --filter FullyQualifiedName~OnlinePaymentHttpTests`.

### Vận hành

- Mã đơn thẻ bắt đầu bằng SPC, NAPAS bằng SPN, theo sau là 13 chữ số. Trường GatewayMethod lưu CARD hoặc NAPAS_BANK_TRANSFER. CRM ghi kênh SEPAY với tham chiếu `SEPAY:CARD:<id>` hoặc `SEPAY:NAPAS:<id>` và lưu kết quả IPN trong SePayCardEvents. Không nhập hoặc lưu số thẻ, CVV hay tên chủ thẻ tại CRM.
- Kiểm tra **Đối soát SePay** cho giao dịch sai số tiền, trùng, quá hạn hoặc bị hủy. IPN TRANSACTION_VOID mở hồ sơ kiểm tra, không tự động hoàn tiền hoặc đảo hóa đơn. Đối soát tài khoản VietQR không truy vấn giao dịch thẻ. Khi thiếu IPN, so sánh lịch sử trên SePay Gateway và yêu cầu gửi lại IPN trước khi thu thêm.
- Quay về từ SePay không tự hủy đơn. Với gói và số dư đang chờ, dùng lại kênh đã chọn hoặc đợi hết hạn trước khi đổi kênh. Không thanh toán lại nếu ngân hàng đã trừ tiền.
- Trước khi bật Live, xác nhận merchant được nhận thẻ phát hành ở các nước cần hỗ trợ. Cấu hình IPN production riêng và bỏ chọn Sandbox trên production với bộ khóa Live. Kiểm tra một giao dịch thật có kiểm soát trước khi mở rộng. Để ngừng tạo đơn mới, tắt kênh tương ứng và giữ IPN hoạt động cho đơn cũ.

### Minh họa mua gói trên điện thoại

| Thẻ quốc tế | NAPAS VietQRPay |
| --- | --- |
| ![Thanh toán bằng thẻ](images/sepay-card.png) | ![Thanh toán NAPAS](images/sepay-napas.png) |
