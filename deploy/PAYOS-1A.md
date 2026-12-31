# Đưa payOS vào vận hành tại Soul Pilates

Bản 1A chuyển đơn trực tuyến mới sang payOS khi phát hành API mới. Tài khoản công ty nhận tiền tại MB. Khách mua gói trả đủ. Khách đặt lớp có thể trả đủ, đặt cọc hoặc dùng các lựa chọn tại studio đang bật. Khi đã cọc, khách trả số dư qua payOS trong **Lịch tập của tôi**, quét QR payOS tại quầy hoặc trả tiền mặt. Cổng thẻ mới và QR cho các loại bán hàng khác thuộc các đợt sau.

## Kiểm tra trên Docker Desktop

Để thử đặt cọc, tất toán và mua gói mà không chuyển tiền, dùng [bản giả lập riêng ở cổng 4322](PAYOS-TEST.md). Các lệnh bên dưới dành cho bản chuẩn ở cổng 4321.

Từ thư mục gốc, chạy các lệnh sau trên macOS để tạo bí mật riêng cho lần cài đầu tiên và chạy bản local.

```sh
if [ ! -e payos.local.env ]; then
  (umask 077; printf 'JwtSettings__Secret=%s\nAdminSeed__Password=%s\n' "$(openssl rand -hex 48)" "$(openssl rand -hex 14)" > payos.local.env)
fi
docker compose -f docker-compose.local.yml up -d --build
docker compose -f docker-compose.local.yml ps
```

Mở [website](http://localhost:4321/) hoặc [trang quản trị](http://localhost:4321/admin/login/). API ở `http://localhost:5080`. Tài khoản `admin@studio.test` được tạo khi khởi động với mật khẩu trong dòng `AdminSeed__Password` của `payos.local.env`. Tệp này nằm ngoài Git. Giữ lại tệp khi khởi động lại vì thay nội dung tệp không đổi mật khẩu của tài khoản đã tồn tại.

MongoDB dùng volume riêng, ban đầu chưa có dữ liệu lớp và gói của studio. Bản local không kèm dịch vụ lưu trữ ảnh RustFS, Redis hoặc bộ mô phỏng ngân hàng. Để payOS tắt khi thử giao diện. Chạy các bài kiểm thử cô lập bên dưới để thử luồng thu tiền mà không dùng khóa thật.

Dùng `docker compose -f docker-compose.local.yml down` để dừng và giữ lại dữ liệu.

## Trước khi chuyển phiên bản

- Chỉ định người có quyền triển khai API, website và khôi phục phiên bản. Xác minh bản sao lưu MongoDB và bí mật dùng để giải mã cấu hình. Giữ bí mật ngoài Git, ảnh chụp màn hình và nhật ký. Việc đổi `JwtSettings:Secret` ảnh hưởng khóa cổng đã mã hóa, kể cả khi vẫn chấp nhận JWT cũ. Chuẩn bị nhập lại khóa khi đổi bí mật.
- Đối chiếu pháp nhân và tài khoản thụ hưởng MB trên kênh payOS của công ty. Kiểm tra hạn mức. Cọc QR và tất toán QR là hai khoản thu.
- Thống kê hóa đơn cũ, lượt đặt lịch Stripe đang chờ, tiền thu và số dư tại thời điểm chuyển. Công ty chưa có Stripe Dashboard. Phân công người có thẩm quyền liên hệ [Stripe](https://support.stripe.com/questions/change-the-owner-of-a-stripe-account) hoặc chủ tài khoản để đối soát, xử lý yêu cầu hoàn tiền và tranh chấp. Không coi việc cập nhật CRM là bằng chứng tiền đã được hoàn.
- Không dùng công tắc Stripe của phiên bản cũ để chuyển cổng. Đặt website vào thời gian bảo trì thanh toán ngắn hoặc chuẩn bị cụm mới tách biệt. Không trộn API cũ với giao diện mới. Bản mới không tạo phiên Stripe kể cả khi payOS chưa bật. Duy trì URL thông báo Stripe cũ và khóa ký cho giao dịch đang chờ. Không quay lại luồng Stripe ngoài quyền kiểm soát của công ty.

## Kiểm thử cô lập

Chạy từ thư mục gốc với .NET 10 và Docker dùng cho Testcontainers MongoDB. Có thể đặt `MONGO_TEST_URI` trỏ đến MongoDB 7 **dành riêng cho kiểm thử**. Các fixture tạo nhiều cơ sở dữ liệu thử. Hủy môi trường Mongo tạm sau khi chạy.

```sh
dotnet test SoulPilates.Tests --filter 'FullyQualifiedName~PayOs|FullyQualifiedName~PaymentServiceWebhook|FullyQualifiedName~MerchandiseStockTests|FullyQualifiedName~StripeRoutingTests|FullyQualifiedName~InvoiceCategorySnapshotTests'
dotnet test SoulPilates.Tests
(cd SoulPilates.Astro && npm ci && npm run build)
```

Các test tự động dùng dữ liệu mô phỏng cho dịch vụ thanh toán. [payOS không có sandbox riêng](https://payos.vn/docs/moi-truong-test/). Chỉ thử chuyển tiền thật với phê duyệt riêng, trên kênh công ty, xác minh số tiền và người hưởng trước khi xác nhận. Không thay webhook của kênh đang hoạt động bằng URL thử nghiệm.

### Kết quả kiểm thử cục bộ ngày 26/12/2026

| Phạm vi | Đạt | Lỗi | Bỏ qua |
|---|---:|---:|---:|
| Mã ứng dụng gốc `9d826bb` sau khi cập nhật các lớp hỗ trợ kiểm thử để biên dịch | 300 | 32 | 0 |
| Toàn bộ bộ kiểm thử sau khi triển khai 1A | 327 | 32 | 0 |
| Nhóm thanh toán, Stripe cũ, phân loại hóa đơn và tồn kho nằm trong kết quả trên | 61 | 0 | 0 |

Đối chiếu từng tên bài kiểm thử cho thấy cùng 32 lỗi ở cả hai lần chạy. Các nhóm lỗi gồm CORS (2), khuyến mãi (7), khung giờ lớp (4), thu nhập huấn luyện viên (4), phân tích (4), phân bổ cuối kỳ (3), xếp hạng khách hàng (3), sản phẩm freelance (3), bảng lương (1) và phân nhóm khách hàng (1). Cần xử lý các lỗi báo cáo hiện hữu trước khi dựa vào báo cáo tổng hợp để đối soát doanh thu. NuGet cũng báo cảnh báo bảo mật ở các gói phụ thuộc hiện có. Cần rà soát trước khi phát hành.

- Các [bài kiểm thử HTTP](../SoulPilates.Tests/Integration/PayOsHttpTests.cs) chạy qua API ASP.NET Core, xác thực JWT và MongoDB 7 thật trong môi trường thử. Máy chủ payOS được mô phỏng. Hai yêu cầu giữ chỗ đồng thời chỉ sử dụng một chỗ. Sau cọc 300.000đ và tất toán 700.000đ, cả hai API phục vụ website và POS trả số dư 0 trên cùng hóa đơn. Kiểm thử mua gói bao gồm thông báo lặp, chữ ký sai, tham số trả về giả và tắt tiếp nhận đơn mới khi còn giao dịch chờ.
- Các [bài kiểm thử dịch vụ](../SoulPilates.Tests/Services/PayOsTests.cs) kiểm tra cả lớp 500.000đ, cọc 150.000đ, số dư 350.000đ, tranh chấp giữa tiền mặt và chuyển khoản, hủy, đổi lịch và hoàn tiền trong sổ thu. [Kiểm thử cổng](../SoulPilates.Tests/Services/PayOsGatewayTests.cs) kiểm tra chữ ký và định dạng yêu cầu.
- Astro dựng thành công 63 trang. Kiểm tra Chrome dùng API mô phỏng cho đặt lịch, mua gói, Lịch tập của tôi, trang kết quả, cấu hình quản trị và thu ở POS. Chưa xác minh giao dịch thật, sao kê MB hoặc webhook công khai.

## Kích hoạt có kiểm soát

1. Cấu hình `PUBLIC_API_URL` cho bản build Astro. Xác nhận cả trang trả về và API đều qua HTTPS, CORS cho phép đúng tên miền website. Máy chủ cần kết nối ra `https://api-merchant.payos.vn`.
2. Trong **Admin → Cài đặt → Thanh toán**, lưu Client ID, API Key và Checksum Key của cùng kênh payOS. URL trả về là `https://<tên-miền-website>/payment-result/`. Để trống các ô khóa khi chỉ thay trạng thái. Không gửi khóa cho trình duyệt của khách.
3. Đăng ký webhook `https://<tên-miền-API>/api/payment/payos/webhook` trên payOS. Đảm bảo proxy chuyển nguyên nội dung POST. [Thông báo mẫu khi đăng ký](https://payos.vn/docs/api/) phải nhận phản hồi thành công mà không tạo hóa đơn. Kiểm tra bản ghi đối soát mã đơn lạ trước khi kết luận đó là dữ liệu mẫu.
4. Bật payOS và tùy chọn thanh toán online, đặt cọc 30%, trả đủ và trả tại studio theo chính sách đã duyệt. Kiểm tra Việt/Anh, điện thoại và máy tính trước khi mở công khai. Giao diện trả về chỉ hiển thị trạng thái. Chỉ tin giao dịch được máy chủ kiểm chứng.
5. Đối chiếu một khoản thử được phê duyệt giữa payOS, MB, CRM. Kiểm tra đúng hóa đơn, chỗ đặt, email và báo cáo. Mở lại website khi khớp. Xác nhận không tạo phiên Stripe mới sau mốc chuyển đổi.

## Kiểm tra thu tiền tại studio

Với lớp 1.000.000đ và cọc 300.000đ, mở cùng lịch trên tài khoản khách và màn hình lễ tân. Cả hai phải cùng thấy 700.000đ, dùng cùng yêu cầu thanh toán còn hiệu lực. Khi thu đủ, hóa đơn gốc có hai khoản thu tổng cộng 1.000.000đ, số dư bằng 0. Không tạo lịch hay hóa đơn thứ hai.

- Khi đóng nhầm cửa sổ, chọn **Mở lại khoản thu** trên POS trong cùng tab. Nếu đã đóng tab hoặc đổi máy, vào **Invoices**, tìm hóa đơn thanh toán một phần và chọn **Mở / tạo VietQR phần còn lại**. Kiểm tra đúng khách và số tiền trước khi đưa mã cho khách.
- QR còn hiệu lực được dùng lại. Nếu payOS xác nhận mã hết hạn hoặc đã hủy và hóa đơn còn dư, hệ thống có thể cấp mã mới. Không quét lại ảnh đã lưu của mã cũ.
- Nếu lỡ chọn tiền mặt và **chưa nhận tiền**, chính nhân viên đã chọn tiền mặt mở lại khoản thu, chọn **Quay lại VietQR** rồi xác nhận. Nếu đã nhận tiền hoặc chưa rõ trạng thái, dừng để đối soát.
- Trên hóa đơn, **Đổi phương thức → payOS** chỉ sửa phương thức của khoản đã ghi nhận. Thao tác này không tạo QR, không xác minh chuyển khoản và không thay đổi số dư.
- Với tiền mặt, chờ hệ thống kiểm tra và hủy QR chưa trả trước khi nhận tiền. Đúng nhân viên chuẩn bị thu phải xác nhận sau khi nhận tiền. Nếu trạng thái chưa rõ, kiểm tra với người phụ trách đối soát trước khi thu lại.
- Khi khách đã chuyển, không dùng nút xác nhận tiền mặt để xử lý chậm thông báo. Đợi tác vụ tra cứu hoặc đối chiếu với MB. QR thu số dư hết hạn không hủy lịch đã đặt.
- Nếu có giao dịch trùng, thiếu, thừa, đến muộn hoặc không khớp đơn, giữ chứng từ và chuyển đối soát. Hoàn tiền thực tế là thao tác riêng cần được xác nhận.

### Hoàn tác xác nhận tiền mặt nhầm

Chỉ dùng khi quầy đã bấm xác nhận thu phần còn lại nhưng thực tế **chưa nhận tiền mặt**. Nếu khách đã chuyển khoản, có tranh chấp hoặc quầy đã nhận tiền, hãy dừng và đối soát trước.

1. Admin hoặc Accountant mở màn hình vừa xác nhận ở POS hoặc vào Invoices và chọn hóa đơn gốc.
2. Chọn **Hoàn tác thu tiền mặt**. Kiểm tra tên khách, số hóa đơn và số tiền, rồi nhập lý do.
3. Chọn **Hoàn tác và mở VietQR** để thu lại qua payOS hoặc **Chỉ hoàn tác** để giữ số dư chờ thu.
4. Kiểm tra hóa đơn trở lại PARTIAL. Khoản cọc và buổi học vẫn còn. Dòng CASH gốc được đánh dấu đã hoàn tác và có một dòng âm tương ứng. Sau khi payOS xác nhận, hóa đơn trở lại PAID và số dư bằng 0.

Nếu không mở được QR sau khi hoàn tác, tải lại hóa đơn và kiểm tra số dư trước khi mở lại VietQR. Không sửa thủ công nhãn CASH thành PAYOS để thay thế bước thu tiền. Việc hoàn tác không thu hồi biên nhận khách đã nhận trước đó và không gửi tiền ra ngoài.

### Thời hạn sử dụng

- QR đặt lịch hết hạn theo thời gian giữ chỗ và muộn nhất là lúc lớp bắt đầu. QR mua gói và trả số dư có hạn 15 phút. CRM trả lại kết quả mua gói vừa thành công trong vòng 2 phút nếu cùng khách gửi lại yêu cầu mua cùng gói.
- Sau khi chuẩn bị thu tiền mặt, lễ tân có 3 phút để xác nhận. Nếu quá hạn, mở lại hóa đơn và kiểm tra tình trạng thu. Nếu đã nhận tiền mà giao diện báo lỗi, đối soát trước khi tiếp tục.
- Tác vụ nền kiểm tra giao dịch đang chờ mỗi 30 giây. Giao dịch vẫn chưa xác minh được sau 5 phút kể từ khi hết hạn cần đối soát. Trang kết quả chỉ hiển thị dữ liệu máy chủ đã ghi nhận.

## Xử lý sự cố

Tắt nhận đơn payOS mới, giữ nguyên khóa để tiếp nhận và kiểm tra khoản chờ. Duy trì đặt lịch bằng gói hoặc trả tại studio khi được phép. Nếu cần tạm ngừng bán gói trực tuyến thì hướng khách tới lễ tân. Khôi phục website và API tương thích trong chế độ không nhận thanh toán trực tuyến nếu cần.

Quản trị viên có thể kiểm tra các trang tính `OnlineOrders`, `PaymentReviews` và `PaymentRecords` trong bản xuất dữ liệu nghiệp vụ. Đội vận hành kiểm tra các bộ sưu tập MongoDB bằng quyền đọc. Đối chiếu theo mã đơn, mã giao dịch ngân hàng và hóa đơn. Không coi bản ghi chờ là đã thu.

| Dữ liệu | Mục đích |
|---|---|
| PayOsAttempts | Theo dõi yêu cầu, số tiền, thời hạn và trạng thái xử lý |
| PaymentReferences | Kiểm tra một giao dịch đã được gắn với đơn nào |
| PaymentReviews | Theo dõi ngoại lệ cần đối soát của payOS và Stripe cũ |
| Invoices, Payments, Attendances, ClientPackages | Đối chiếu hóa đơn, tiền, lịch và gói thực sự được cấp |
| PaymentLocks | Kiểm tra thao tác đang xử lý theo phạm vi đơn hoặc hóa đơn |

MongoDB độc lập có thể ghi dở nhiều bản ghi khi tiến trình dừng đột ngột. Nếu khóa tồn tại bất thường, ngừng các tiến trình ghi liên quan, kiểm tra thao tác đang chạy, sao lưu và đối chiếu toàn bộ chứng từ trước khi quản trị viên xử lý đúng khóa bỏ dở. Không xóa hàng loạt khóa, đặt trạng thái đã thu thủ công hoặc phát lại giao dịch chưa được đối soát. Ghi nhật ký quyết định và kiểm tra lại từ cả hai màn hình trước khi mở thu trở lại.
