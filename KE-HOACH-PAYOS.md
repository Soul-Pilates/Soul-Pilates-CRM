# Kế hoạch thay Stripe bằng payOS và cổng thẻ quốc tế tại Soul Pilates

Soul Pilates sẽ dùng payOS cho VietQR và một cổng thanh toán Việt Nam cho thẻ phát hành ở nước ngoài. Công ty đang dùng MB và dự kiến thu trực tuyến khoảng 50 lần mỗi tháng, tính cả hai kênh.

## Phạm vi đã xác định

- **Giai đoạn 1A — Website và thu phần còn lại sau đặt cọc.** Mở VietQR cho [đặt lịch tập](SoulPilates.Astro/src/pages/checkout.astro) (đặt cọc hoặc trả đủ) và [mua gói tập trực tuyến](SoulPilates.Astro/src/pages/packages/checkout.astro). Ngừng tạo phiên Stripe mới ngay khi chuyển sang payOS. Khách đã cọc 30% được trả 70% còn lại qua payOS trên website hoặc tại quầy. Lễ tân cũng có thể thu tiền mặt.
- **Giai đoạn 1B — Thẻ quốc tế trên website.** Bổ sung một cổng thẻ Việt Nam sau khi duyệt hồ sơ và kiểm thử. Việc lựa chọn cổng thẻ có thể diễn ra song song với 1A.
- **Giai đoạn 2 — Mở rộng payOS cho các giao dịch POS khác.** Mở rộng QR sang các giao dịch khác tại quầy, ví dụ bán gói mới và thu công nợ ngoài luồng đặt cọc.
- Công ty quản lý tài khoản dịch vụ và khóa kết nối. Ưu tiên nhận tiền từ cả hai kênh về tài khoản MB của công ty.

## Thu 70% còn lại ngay trong giai đoạn 1A

Ví dụ lớp giá 1.000.000đ, khách đã cọc 300.000đ. CRM hiển thị 700.000đ còn phải thu trên hóa đơn gốc. Máy chủ tính lại số dư từ tổng phải trả và các khoản đã ghi nhận trước khi thu, kể cả khi tỷ lệ cọc hoặc giá niêm yết thay đổi.

| Lựa chọn | Cách thanh toán | Khi nào hóa đơn được ghi nhận đã trả đủ |
|---|---|---|
| Tiền mặt | Lễ tân chọn [Thu tại POS](SoulPilates.Astro/src/pages/admin/invoices.astro#L476), nhận 700.000đ và xác nhận. | CRM lưu khoản tiền mặt với người thu và thời điểm thu. |
| payOS trên website | Khách đăng nhập, vào [Lịch tập của tôi](SoulPilates.Astro/src/pages/my-bookings.astro#L1404), chọn **Thanh toán phần còn lại** và trả 700.000đ qua payOS trước khi đến studio. | Máy chủ xác minh khoản chuyển tiền và cập nhật cả website lẫn POS. |
| payOS tại quầy | Lễ tân mở QR cho số dư 700.000đ trên cùng hóa đơn. Khách quét mã để chuyển về MB. | CRM tự ghi nhận sau khi máy chủ xác minh khoản chuyển tiền. |

**Đồng bộ website và POS.** Đề xuất máy chủ kiểm tra quyền của khách với [lịch đã đặt](SoulPilates.Services/CustomerAuthService.cs#L263) hoặc quyền thu của nhân viên. Hai màn hình dùng chung một yêu cầu payOS còn hiệu lực cho cùng số dư. Nếu QR hết hạn, kiểm tra lại giao dịch cũ và số dư trước khi cấp mã mới. Hết hạn QR thu số dư không làm mất chỗ đã đặt. Khi đã thu đủ, hai màn hình hiển thị “Đã thanh toán” và dừng cho phép thu thêm.

**Đổi phương thức.** Nếu đã tạo QR mà khách muốn trả tiền mặt, kiểm tra trạng thái và hủy yêu cầu QR chưa trả trước khi nhận tiền. Khi chưa rõ tiền đã chuyển chưa, hiển thị chờ đối soát. Nếu tiền đến muộn sau khi thu đủ, lưu riêng khoản thừa để xử lý.

**Nghiệm thu.** Kiểm tra cả ba cách trả, khách và lễ tân cùng mở QR, khách đóng trình duyệt sau khi chuyển tiền, QR hết hạn, hai nhân viên cùng mở hóa đơn, thông báo payOS gửi lặp và trường hợp đổi sang tiền mặt. [Luồng POS](SoulPilates.Astro/src/pages/admin/pos.astro#L2641) chỉ được ghi nhận khoản thu một lần. Tổng đã thu trên hóa đơn là 1.000.000đ, số dư bằng 0, lịch tập giữ nguyên và không phát sinh hóa đơn thứ hai.

## Chuyển đổi khi công ty chưa truy cập được Stripe

Công ty có quyền Admin CRM và mã nguồn, chưa có quyền vào Stripe Dashboard. Chưa xác minh được chủ tài khoản Stripe, nơi nhận tiền, số dư và quyền hoàn tiền. Việc triển khai website cần người có quyền phát hành phiên bản API và giao diện lên máy chủ thực tế.

**Trong thời gian chờ cổng thẻ.** Khách không dùng được QR có thể đặt lớp và trả tại studio hoặc dùng buổi đã mua. Khách muốn mua gói bằng thẻ được hướng dẫn liên hệ lễ tân để mua tại quầy. Hiển thị hướng dẫn bằng tiếng Việt và tiếng Anh, ẩn lựa chọn thẻ trực tuyến và không cấp gói chỉ vì khách chọn trả tại quầy.

**Phiên Stripe đã tạo.** Tách việc chặn đơn mới khỏi việc nhận kết quả của phiên cũ. [Công tắc Stripe hiện tại](SoulPilates.Services/PaymentService.cs#L819) cũng chặn webhook và [luồng mua gói](SoulPilates.API/Controllers/PackagePurchaseController.cs#L182) còn có chế độ giả lập. Khi triển khai, chặn tạo phiên ở cả API và giao diện, vô hiệu hóa xác nhận giả lập trên production. Chỉ xử lý tự động kết quả đã xác minh và khớp phiên cũ. [Luồng mua gói](SoulPilates.Services/PaymentService.cs#L1287) có thể thiếu mã phiên trong CRM. Đối soát khoản chưa rõ trước khi yêu cầu khách thanh toán lần nữa.

**Đối soát và hoàn tiền cũ.** Ghi mốc dừng, lưu danh sách mã giao dịch, hóa đơn, số tiền, trạng thái và phiên còn chờ từ CRM. Đối chiếu với chứng từ và báo cáo Stripe khi có quyền. Nếu tài khoản thuộc công ty, đại diện được ủy quyền có thể [yêu cầu Stripe xem xét chuyển quyền](https://support.stripe.com/questions/change-the-owner-of-a-stripe-account). Nếu thuộc bên khác, làm việc với chủ tài khoản để lấy báo cáo và xử lý hoàn tiền, tranh chấp. [Ghi nhận hoàn tiền trên CRM](SoulPilates.Services/InvoiceService.cs#L909) chưa chứng minh tiền đã về thẻ. Theo dõi riêng đến khi có xác nhận.

## Chi phí và lựa chọn cổng thẻ

**Ưu tiên cổng thẻ không thu phí duy trì.** Công ty chưa có số liệu doanh thu thẻ nước ngoài. Dùng trường hợp cả tháng không có giao dịch thẻ để đánh giá từng báo giá. Ghi riêng phí duy trì tháng hoặc năm, phí tối thiểu nếu không đạt doanh số và phí khởi tạo một lần. Chưa xác nhận nhà cung cấp nào có chi phí cố định bằng 0 cho hợp đồng này.

[payOS hỗ trợ MB doanh nghiệp](https://payos.vn/payos-ho-tro-ngan-hang-nao-bang-ngan-hang-cho-ca-nhan-doanh-nghiep-va-goi-mien-phi/). Cần xác minh tên pháp nhân, điều kiện liên kết và phí ngân hàng của tài khoản thực tế.

Nếu công ty nhận đủ [600 lượt miễn phí](https://payos.vn/tong-hop-cac-goi-giao-dich-mien-phi-tren-payos/), ưu đãi [dùng đến hết lượt](https://payos.vn/bang-gia-payos-2026-goi-mien-phi-goi-pro-va-cach-tinh-phi-tung-giao-dich/). Dự toán riêng lượt cọc và lượt trả số dư qua payOS. Nếu mỗi tháng có 50 lượt cọc QR và thêm 25 lần trả số dư qua QR, 600 lượt đủ khoảng 8 tháng. Nếu 50 lượt đã gồm cả hai lần thu, không cộng thêm. Tiền mặt không dùng lượt payOS.

**Đề xuất lấy báo giá OnePAY trước và đối chiếu VNPAY.** Chỉ chọn một cổng thẻ. Điều kiện lựa chọn là chấp nhận thẻ phát hành ngoài Việt Nam khi khách đặt lớp hoặc mua gói trên website, quyết toán về MB và có quy trình đối soát, hoàn tiền, xử lý tranh chấp. So sánh tổng chi phí năm đầu và năm tiếp theo, gồm tích hợp, khởi tạo, duy trì, mức thu tối thiểu, phí mỗi lần thu, phí theo doanh số và thuế.

| Ứng viên | Căn cứ để xem xét |
|---|---|
| [OnePAY](https://onepay.vn/documents/payment/guideVN.jsp?logos=v) | Hướng dẫn nêu rõ hỗ trợ thẻ do ngân hàng nước ngoài phát hành. Cần báo giá riêng cho studio. |
| [VNPAY](https://vnpay.vn/vnpay-co-mat-phi-khong-0n1c8gu53a8) | Phí đăng ký cổng trực tuyến tham khảo từ 2 triệu đồng. Cần xác nhận phí và phạm vi thẻ nước ngoài cho kênh website. |
| [SePay](https://sepay.vn/assets/SePay-Company-Profile.pdf?v=3.1#page=11) | Hồ sơ dịch vụ chỉ nêu thẻ do ngân hàng tại Việt Nam phát hành. Cần xác nhận bằng văn bản trước khi đưa vào so sánh giá. |

## Lộ trình đề xuất và tiêu chí kiểm tra

### Giai đoạn 1A — Website và thu phần còn lại sau đặt cọc

1. **Chuẩn bị vận hành.** Xác minh quyền triển khai và khôi phục bản phát hành, sao lưu MongoDB, kiểm tra tài khoản MB thụ hưởng và cấu hình khóa payOS trên máy chủ do công ty quản lý. Xác nhận đường dẫn HTTPS nhận thông báo của payOS hoạt động. Trong lúc chờ, đối chiếu tiền Stripe đang về đâu và báo ngay cho quản lý nếu phát hiện chênh lệch.
2. **Tạo mã QR trên website.** Trong [dịch vụ thanh toán](SoulPilates.Services/PaymentService.cs), tách nhà cung cấp khỏi lựa chọn đặt cọc hoặc trả đủ. Lưu giá, giảm giá, phụ phí và tiền cần thu tại thời điểm tạo đơn. Không tự áp phụ phí Stripe cho QR. Mỗi lần thử có mã riêng liên kết với đơn gốc. Dùng [API payOS](https://payos.vn/docs/api/) để tạo liên kết, đặt hạn QR cọc khớp hạn giữ chỗ, cấp hạn riêng cho QR thu số dư của lịch đã xác nhận và tra cứu giao dịch khi cần.
3. **Ghi nhận tiền đúng một lần.** Máy chủ xác minh chữ ký thông báo, trạng thái, mã đơn và số tiền. Trang khách quay lại chỉ hiển thị kết quả. Chống ghi trùng khi thông báo đến nhiều lần hoặc cùng lúc. Khi khách đóng trình duyệt, CRM vẫn phải ghi nhận tiền. Tiền sai số, trả hai lần hoặc đến sau khi hết chỗ được chuyển sang đối soát, không tự cấp thêm buổi hoặc bán vượt chỗ.
4. **Kiểm thử từ đặt lịch đến kế toán.** Với lớp 500.000đ, cọc 30% phải ghi nhận 150.000đ và còn 350.000đ trên cùng hóa đơn khi không có phụ phí. Kiểm tra trả đủ, [hủy và đổi lịch](SoulPilates.Services/CustomerAuthService.cs#L680), thu tiếp bằng tiền mặt hoặc payOS theo các tình huống ở trên, cấp gói đúng một lần, hoàn tiền và đối chiếu doanh thu với sao kê. [payOS không có sandbox riêng](https://payos.vn/docs/moi-truong-test/). Dùng mô phỏng trước, sau đó thử khoản thật nhỏ có phê duyệt và đối chiếu tiền về MB.
5. **Mở payOS và ngừng Stripe cho đơn mới.** Chỉ chuyển sau khi các kiểm tra trên đạt và phương án thu tại studio đã sẵn sàng. Xác nhận các luồng đặt lớp, mua gói và trả số dư đều không tạo thêm phiên Stripe. Theo dõi giao dịch chờ, lệch số tiền và trùng hóa đơn. Nếu payOS lỗi, dừng tạo QR mới, giữ xử lý khoản đang chờ và chuyển khách sang thu tại quầy. Không tự động bật lại Stripe.

### Giai đoạn 1B — Thẻ quốc tế trên website

Sau khi công ty duyệt báo giá, tích hợp trang thanh toán do cổng thẻ cung cấp vào cùng quy trình ghi nhận tiền. Kiểm thử thẻ phát hành ngoài Việt Nam, thanh toán thành công, bị từ chối, hủy giữa chừng, đổi từ QR sang thẻ và hoàn tiền. Chỉ mở cho khách khi kiểm tra được số tiền, phí và khoản quyết toán về MB. Nếu cổng thẻ gặp sự cố, giữ payOS và phương án thu tại studio.

### Giai đoạn 2 — Mở rộng payOS cho các giao dịch POS khác

Áp dụng quy trình tạo QR, xác nhận và đối soát của giai đoạn 1A cho những giao dịch tại quầy khác. Kiểm tra riêng việc cấp gói một lần khi bán gói mới.
