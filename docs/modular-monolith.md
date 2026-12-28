# Modular Monolith trong Soul Pilates CRM

## Quyết định kiến trúc

Backend .NET 10 chạy trong một tiến trình ASP.NET Core và dùng chung MongoDB. Mỗi module sở hữu nghiệp vụ và các collection của mình. API Host cấu hình JWT, middleware, logging, Swagger và đăng ký module. Astro tiếp tục gọi HTTP API hiện hành. Migration vẫn là CLI riêng.

Giai đoạn 1 đã tách Equipment. Giai đoạn 2 đã tách Media, Catalog, Administration và phần truy vấn của StudioRentals. Giai đoạn 3 đã tách Identity, Clients và Staff. Giai đoạn 4 đã tách Memberships, Scheduling và phần hóa đơn phục vụ đặt lịch, thuê phòng. Giai đoạn 5 đã tách các luồng hóa đơn và thanh toán vào Billing và Payments. Giai đoạn 6 đã tách Accounting, Payroll và phần đối tác, đánh giá của Marketing. Giai đoạn 7 đã hoàn thiện Marketing, tách Notifications và Reporting. Giai đoạn 8 đã chuyển toàn bộ 22 lệnh Migration sang các hợp đồng nhập dữ liệu, theo dõi và bảo trì. Giai đoạn 9 chuyển PDF về Billing và kết nối MongoDB vào BuildingBlocks. Solution có 22 project gồm API, 17 module, 2 Building Block, CLI và test.

## Equipment

- API Host gọi `AddEquipmentModule()` để đăng ký MVC Application Part, service và repository theo request.
- EquipmentController nhận EquipmentDto. EquipmentService quản lý ID, thời điểm tạo, cập nhật và quy tắc giữ ảnh. MongoEquipmentRepository sở hữu collection `Equipment` và index `ix_active_sort_created` trên IsActive, SortOrder, CreatedAt.
- `GET /api/equipment/public` cho phép khách xem thiết bị đang hoạt động. Danh sách sắp theo SortOrder rồi CreatedAt tăng dần. CRUD tại `/api/equipment` và `/api/equipment/{id}` yêu cầu Admin.
- MediaController giữ `POST` và `DELETE /api/media/equipment-image/{equipmentId}`. Controller dùng IEquipmentService để lấy thông tin và đổi URL. Gửi URL trống khi sửa thiết bị giữ ảnh cũ. Xóa qua Media mới đặt URL về null.
- ClassBlueprint và Attendance tiếp tục lưu ID hoặc tên thiết bị tại thời điểm ghi nhận. Xóa thiết bị không sửa dữ liệu lịch sử.
- Migration chưa có lệnh riêng cho Equipment. Dữ liệu hiện có dùng nguyên BSON ObjectId và tên trường. Có thể quay lại image backend trước đó mà không đổi database.

## Giai đoạn 2

| Module | Công việc trong module | Phụ thuộc bên ngoài |
| --- | --- | --- |
| Media | Controller quản lý ảnh và IMediaStorage, cấu hình S3, xử lý WebP | Equipment qua IEquipmentService. IMediaTargets chuyển yêu cầu ảnh nhân viên và lớp học đến Staff và Scheduling |
| Administration | Settings, cấu hình Stripe, mẫu email, cấu hình lịch, phân bổ theo tháng và AuditLogs | IStripeOwnerQuery đếm chủ sở hữu nhận thanh toán. Hai route payos-keys thuộc Payments từ giai đoạn 5 |
| Catalog | CRUD sản phẩm, SKU, kiểm tra và cập nhật tồn kho, cảnh báo tồn thấp, phiếu nhập | IAuditLogger từ Administration. ISkuInvoiceQuery kiểm tra hóa đơn trước khi xóa SKU. ILowStockNotifier chuyển thông báo cho hệ thống cũ |
| StudioRentals | Dashboard, danh sách lớp, giảng viên, số dư gói, công nợ và cấu hình cho thuê | IProductNameQuery từ Catalog, ISettingsService từ Administration và các truy vấn thuê phòng ở giai đoạn 4 |

StudioRentals dùng IStaffService để tạo giảng viên và IRentalStaffQuery để tra cứu hồ sơ. Controller StudioRentalOperations thuộc Scheduling từ giai đoạn 4.

Các model Product, MerchandiseSku, GlobalSettings và AuditLog trong Contracts giữ định dạng BSON và JSON cũ để những chỗ đọc dữ liệu, snapshot hóa đơn và Migration tiếp tục dùng được. Từ giai đoạn 7, Core chỉ tham chiếu SharedKernel trong solution. Các module không tham chiếu ngược về Core. Reporting đọc Products để lập báo cáo. Seed, simulator và Migration còn truy cập riêng phục vụ nhập dữ liệu. SettingsService hiện ghi Settings và MonthlyAllocationOverrides. Tên GlobalSettings trong một số lệnh Migration cũ được giữ nguyên.

## Giai đoạn 3

| Module | Nghiệp vụ đã tách | Tích hợp |
| --- | --- | --- |
| Identity | Đăng nhập nhân viên, đăng ký và đăng nhập khách hàng, Google OAuth, mật khẩu, JWT, quyền truy cập, hồ sơ tài khoản, bố cục dashboard, khởi tạo Admin và liên kết tài khoản lúc khởi động | IStaffDirectory, IClientDirectory và ISettingsService. Host giữ cấu hình xác thực JWT và giới hạn tốc độ. IAccountEmail dùng dịch vụ email hiện có |
| Clients | Hồ sơ CRM, ghi chú, phân loại VIP, tùy chọn nhận email, tra cứu và đồng bộ hồ sơ | IClientAccounts do Identity triển khai. IClientActivity đọc lịch sử điểm danh. IClientCredits đọc số buổi còn lại. IClientNotifier chuyển thông báo đến hệ thống cũ |
| Staff | Nhân viên, hồ sơ giảng viên, ca làm, lịch sử mức lương và điều chỉnh hoa hồng tháng | IStaffLogins do Identity triển khai. IClientDirectory liên kết hồ sơ thuê phòng. IAuditLogger ghi lịch sử thay đổi |

Identity tham chiếu Staff và Clients. Staff tham chiếu Clients. Các yêu cầu ngược chiều đi qua interface do module gọi khai báo, được đăng ký khi khởi động. Các service đồng bộ hồ sơ sử dụng directory riêng để tránh phụ thuộc vòng qua hàm khởi tạo.

Các route đặt lịch của khách hàng vẫn nằm dưới `/api/customer`. CustomerBookingService xử lý xem gói, hủy, đổi lịch, điều chỉnh hóa đơn và danh sách chờ. IRescheduleHistory trong Identity đọc và cập nhật lịch sử đổi lịch trên tài khoản. InstructorService dùng IStaffDirectory để lấy hồ sơ đã lọc trường, IInstructorSchedule để truy vấn lịch và sĩ số, và chuyển sang Payroll cùng nghiệp vụ tính thu nhập ở giai đoạn 6.

Migration dùng trực tiếp PhoneSplitter và PasswordHasher từ Contracts, đã bỏ ProjectReference tới Services. Từ giai đoạn 8, các lệnh nhập dữ liệu gọi module sở hữu collection. Không đổi tên collection, định dạng BSON hay yêu cầu chuyển dữ liệu.

Các test PeopleHttpTests chạy với JWT thật do API kiểm thử cấp. Email và thông báo được thay bằng dịch vụ giả. Trước khi triển khai, kiểm tra thêm luồng Google OAuth, gửi email và khởi động với cấu hình staging.

## Giai đoạn 4

| Module | Phạm vi | Phụ thuộc |
| --- | --- | --- |
| Memberships | WalletController, cấp và chuyển gói, trừ và hoàn buổi, đóng băng, lịch sử, tác vụ hết hạn | Clients, Catalog, Administration. IPackageSessions do Scheduling triển khai để tra cứu thông tin lớp từ sổ giao dịch |
| Scheduling | Lớp mẫu, lịch, giữ chỗ, đặt và đổi lịch, điểm danh, danh sách chờ, chốt lớp thuê phòng, các tác vụ tạo lịch, dọn chỗ và hoàn tất lớp | Memberships, Billing, Staff, Identity, Clients, Catalog, Administration |
| Billing (một phần) | Kiểu dữ liệu hóa đơn, thanh toán, chia khoản thu, IInvoiceService, IBookingInvoices và IRentalBilling | Catalog cung cấp Product cho bản chụp sản phẩm trên hóa đơn. InvoiceService chuyển sang Billing ở giai đoạn 5 |

Scheduling gọi IWalletService và IBookingPackages. Memberships không tham chiếu project Scheduling. IPackageSessions xử lý cả mã điểm danh trực tiếp, mã thu tại quầy `pos-collect-…` và mã lớp `pos-walkin-…`. Dòng lịch sử không có mã hợp lệ vẫn hiển thị với thông tin lớp để trống. Không ghi lại sổ giao dịch cũ.

Media gọi Staff và Scheduling qua contract để cập nhật ảnh. StudioRentals lấy dữ liệu qua IRentalSchedule, IRentalPackages và IRentalBilling. IBookingPayments chuyển yêu cầu khóa và tính giá lớp đôi sang Payments từ giai đoạn 5. Payroll triển khai IInstructorPayout từ giai đoạn 6. Notifications gửi email và thông báo từ giai đoạn 7. Host đăng ký AddSessionCompletionWorker sau các tác vụ khởi tạo.

BookingCreditHttpTests kiểm tra thu buổi, hủy hai lần chỉ hoàn một lần, đôn khách chờ, lịch sử giao dịch, đóng băng gói và đổi lịch kèm liên kết hóa đơn. Đối chiếu với giai đoạn 3 cho thấy lỗi 500 ở truy vấn lịch sử có mã tại quầy, đã sửa ở bước đọc. Khi thu buổi cho lượt đặt hiện có bằng PACKAGE_CREDIT, API kiểm tra ClassBlueprintId trước khi đổi số ghế hoặc trừ buổi vì ProductId trên hóa đơn yêu cầu ObjectId. Lớp thiếu mã vẫn trả HTTP 400, số dư và số ghế được giữ nguyên.

## Giai đoạn 5

| Module | Trách nhiệm | Tích hợp |
| --- | --- | --- |
| Billing | InvoiceController, tạo và đánh số hóa đơn, phân bổ khoản thu, hoàn tiền, hủy hóa đơn, nội dung biên nhận, kiểm tra SKU đã bán | IInvoicePayments do Payments triển khai. IInvoiceBookings do Scheduling triển khai. Catalog cung cấp sản phẩm và tồn kho, Clients cập nhật giá trị vòng đời, Memberships cấp gói |
| Payments | PaymentController, PackagePurchaseController, PayOsSettingsController, PaymentService, PaymentLock, PayOsGateway, xử lý webhook Stripe và PayOS, tác vụ đối soát | ICheckoutBookings của Scheduling cập nhật đặt lịch theo điều kiện. Billing cung cấp IInvoiceService và IBookingInvoices. Administration giữ cấu hình Stripe và nhật ký kiểm toán |
| Memberships | IPackageProvisioning cấp từng gói theo số lượng và buổi riêng tặng kèm | Nhận dòng hàng đã quy đổi, dùng sản phẩm chụp tại thời điểm mua nếu có. Giữ thời điểm cấp gói khi thu lần đầu một phần hoặc toàn bộ |

### Luồng xử lý

1. Host gọi AddPaymentsModule để đăng ký IPaymentService và IPayOsService dùng cùng một PaymentService trong mỗi scope. Bản STANDARD gọi AddPayOsGateway. Bản PAYOS_SIMULATOR dùng LocalSimulator của host, chỉ có trong bản build thử nghiệm.
2. Payments tham chiếu Scheduling và Billing. Chiều ngược lại đi qua IBookingPayments và IInvoicePayments. Billing sở hữu Invoices. Payments sở hữu các thao tác ghi sổ Payments. Kiểu Payment vẫn trong Billing.Contracts vì là một phần của IInvoiceService.
3. Giữ các khóa MongoDB theo mã lượt đặt, hóa đơn và cấp số. Lệnh xác nhận chỗ chỉ chuyển từ RESERVED sang BOOKED khi khớp phương thức, số ghế và lớp. Webhook và đối soát dùng lại cơ chế kiểm tra tham chiếu giao dịch và trạng thái đơn hàng. Không tự xóa khóa tồn đọng sau khi tiến trình dừng bất thường. Đối chiếu giao dịch trước khi xử lý.
4. Payroll triển khai IInvoiceReferrals để tính hoa hồng giới thiệu từ giai đoạn 6. Billing đăng ký IReceiptRenderer để dựng PDF. Notifications triển khai IReceiptEmail từ giai đoạn 7. Báo cáo, seed và Migration tiếp tục đọc các model BSON qua Contracts. Không cần chuyển đổi dữ liệu.

### Kiểm thử thanh toán

InvoiceHttpTests chạy với MongoDB thử nghiệm. Các ca kiểm tra bao gồm chia khoản thu, yêu cầu thu đồng thời, cấp gói theo số lượng, quyền hoàn tiền, số dư đặt lịch và đảo khoản thu khi hủy hóa đơn. PayOsHttpTests dùng HTTP giả lập phía ngân hàng. PayOsTests, PayOsGatewayTests và PaymentServiceWebhookTests kiểm tra chữ ký, sự kiện lặp, đối soát và khóa khi đổi lịch. Không cần dùng thông tin tài khoản thật.

```sh
dotnet test SoulPilates.Tests --filter 'FullyQualifiedName~Architecture|FullyQualifiedName~Integration|FullyQualifiedName~PayOs|FullyQualifiedName~PaymentServiceWebhookTests|FullyQualifiedName~InvoiceCategorySnapshotTests|FullyQualifiedName~MerchandiseStockTests'
```

## Giai đoạn 6

| Module | Trách nhiệm | Tích hợp |
| --- | --- | --- |
| Accounting | Chi phí, hoàn ứng, đầu tư, tổng kết tháng, khóa sổ, phân bổ, công nợ và khoản vay giữa chủ sở hữu | IPayrollSummary đọc bảng lương. IBonusService quản lý thưởng qua các route cũ dưới `/api/accounting/bonuses`. Administration tiếp tục lưu MonthlyAllocationOverrides qua ISettingsService |
| Payroll | Tính lương, thu nhập giảng viên, thưởng, hoa hồng giới thiệu và KPI lễ tân | Staff cung cấp hồ sơ và mức hưởng. Scheduling cung cấp lịch và lượt tham gia. Accounting triển khai IMonthLock, ISalaryExpenses và IStaffPayables trong Payroll.Contracts để tránh tham chiếu vòng |
| Marketing | Đối tác và đánh giá đã tải lên | IPartnerService cung cấp thông tin đối tác. IApprovedReviews đếm đánh giá đã duyệt cho KPI |

Giữ riêng các cách tính doanh thu. Hoa hồng theo doanh thu dùng hóa đơn PAID theo ngày phát hành và trừ phí trực tuyến. Tổng kết tháng dùng khoản thực thu theo ngày thanh toán và phân bổ phí tương ứng. KPI lễ tân dùng kỳ từ đầu tháng đến trước đầu tháng kế tiếp. Billing cung cấp IFinanceInvoices và Payments cung cấp ICollectedPayments.

FinanceHttpTests kiểm tra các mốc tháng, chạy lại bảng lương khi tổng kết, phân quyền và khóa thưởng, hai lần trả nợ đồng thời và số ghế tính KPI. Chạy cùng các kiểm thử kiến trúc trên MongoDB thử nghiệm.

```sh
dotnet test SoulPilates.Tests --filter 'FullyQualifiedName~Architecture|FullyQualifiedName~FinanceHttpTests'
```

## Giai đoạn 7

### Marketing

Marketing quản lý khuyến mãi, voucher, ưu đãi, thống kê truy cập, Meta và TikTok. Khi dùng voucher hoặc mã khuyến mãi, Marketing tăng bộ đếm có điều kiện và lưu lần sử dụng. Billing gắn mã lần sử dụng vào hóa đơn qua IInvoiceRedemptions. Đây vẫn là các thao tác riêng biệt như trước. Identity cung cấp nguồn đăng ký qua ISignupSources. Scheduling trả mã ưu đãi của các lượt đặt đủ điều kiện qua IOfferBookings.

### Notifications

Host gọi AddNotificationsModule trước Scheduling và AddPushWorkers sau Accounting để giữ thứ tự khởi động. Năm tác vụ email xử lý nhắc lịch, khách lâu chưa quay lại, mời đánh giá, sinh nhật và VIP. Một hàng đợi dùng chung chuyển thông báo đến PushDispatcherService. ClassReminderJob nhắc giảng viên. NotificationSeederHostedService tạo quy tắc mặc định khi khởi động.

- Identity cung cấp INotificationUsers để đọc người nhận và lưu lựa chọn của tài khoản đang đăng nhập.
- Clients cung cấp IEmailClients để lọc người nhận và lưu trạng thái email. Memberships cung cấp IRetentionPackages để duyệt theo lô các gói đủ điều kiện.
- Scheduling cung cấp IReminderSchedule để lọc lớp, kiểm tra lần tham dự đầu tiên, đếm buổi và đánh dấu đã xử lý. Staff cung cấp hồ sơ giảng viên.

### Reporting

AnalyticsService chỉ đọc Invoices, Payments, Attendances, CalendarSessions, ClassBlueprints, Clients, ClientPackages, Products, StaffPayables, OwnerDistributions và Expenses. IPayrollService tính tổng hoa hồng cho báo cáo. ExportService đọc danh sách collection nghiệp vụ để xuất XLSX, CSV hoặc JSON. Bản sao lưu đầy đủ vẫn đọc tất cả collection. Cả hai API xuất dữ liệu chỉ dành cho Admin.

### Kiểm thử

OutreachHttpTests kiểm tra tranh chấp khi dùng voucher cuối, nguồn đăng ký theo kỳ, tùy chọn thông báo, hủy nhận email, doanh thu sau phí và quyền xuất dữ liệu. NotificationWorkerTests kiểm tra đăng ký tám tác vụ nền và chạy khởi tạo quy tắc hai lần trên MongoDB thử nghiệm. Không gửi email hoặc push thật.

```sh
dotnet test SoulPilates.Tests --filter 'FullyQualifiedName~Architecture|FullyQualifiedName~Integration|FullyQualifiedName~ReminderServiceTests|FullyQualifiedName~BookingReminderBackgroundServiceTests'
```

## Giai đoạn 8

Migration vẫn là CLI độc lập. Program.BuildCommandTable tạo các dịch vụ nhập dữ liệu qua CreateImport của 11 module. CLI đọc CSV, chuẩn hóa dữ liệu, điều phối thứ tự thao tác và lập báo cáo. Các module thực hiện truy vấn, cập nhật và giữ nguyên tên collection. CLI không khởi động API, tác vụ nền, email hay cổng thanh toán.

| Lệnh | Phạm vi |
| --- | --- |
| `clients`, `sb-clients`, `split-phones` | Clients quản lý hồ sơ, bổ sung thông tin và tách số điện thoại |
| `products`, `merch-products`, `merch-link-fix` | Catalog quản lý sản phẩm và SKU. Billing cập nhật liên kết trên hóa đơn |
| `packages`, `attendances`, `sb-bookings` | Memberships lưu gói và sổ giao dịch. Scheduling liên kết lượt đặt với khách hàng và gói |
| `incomes`, `merch`, `expenses` | Identity tra cứu tài khoản, Catalog tra sản phẩm, Billing ghi hóa đơn, Payments ghi khoản thu, Accounting ghi chi phí |
| `staff-seed`, `blueprints`, `schedule-seed` | Staff, Identity, Scheduling, Administration và Accounting tạo dữ liệu ban đầu. Giữ riêng GlobalSettings của staff-seed và Settings của schedule-seed |
| `session-synth`, `diag-sessions`, `washout-all` | Tạo và kiểm tra lịch sử lớp, tính lương qua dữ liệu lịch sử và khóa sổ từ tháng 11/2025 đến tháng 5/2026. Payroll lưu bảng lương, Accounting lưu tổng kết và phân bổ |
| `nhi-merge`, `consolidate-staff-contracts` | Chuyển các liên kết nhân viên và hợp đồng cũ qua Staff cùng các module liên quan. Hợp đồng thiếu nhân viên gây lỗi và giữ lại collection nguồn |
| `ping`, `wipe` | Kiểm tra đích và số bản ghi. Chỉ wipe nhận quyền bảo trì toàn database. Chạy wipe với --commit sẽ xóa tất cả collection |

### Vận hành và kiểm tra

Biến môi trường MongoDbSettings__ConnectionString và MongoDbSettings__DatabaseName được ưu tiên hơn hai file JSON của API. Kiểm tra đích bằng ping và xem trước khi ghi.

```sh
dotnet run --project Tools/SoulPilates.Migration -- ping
dotnet run --project Tools/SoulPilates.Migration -- clients --csv ./data/clients.csv --dry-run
dotnet test SoulPilates.Tests --filter 'FullyQualifiedName~Migration|FullyQualifiedName~Architecture'
```

Mặc định CLI chỉ xem trước. Các lệnh nhập CSV đối chiếu cặp CollectionName và ExternalKey trong MigrationImportLog để bỏ qua dòng đã nhập thành công. Chạy tuần tự. Ghi dữ liệu và ghi nhật ký là các thao tác riêng. Nếu bị gián đoạn khi ghi, cần đối chiếu dữ liệu với nhật ký trước khi chạy lại. Các lệnh seed, gộp và khóa sổ có quy tắc riêng.

MSBuild chỉ cho phép Migration tham chiếu các module và hai Building Block, đồng thời kiểm tra mã trong Commands để phát hiện truy cập MongoDB trực tiếp. MigrationBoundaryTests kiểm tra phụ thuộc của constructor. MigrationCommandTests và MigrationSeedTests dùng MongoDB thử nghiệm.

## Giai đoạn 9

- API đăng ký AddMongoPersistence và giữ cấu hình CORS. Billing tự đăng ký IReceiptRenderer và triển khai QuestPDF nội bộ.
- BuildingBlocks/SoulPilates.Persistence.MongoDB cung cấp MongoDbSettings, MongoDbContext và IMongoDatabase dùng chung. API và CLI vẫn đọc MongoDbSettings. Tên database, collection và cấu trúc BSON được giữ nguyên.
- SharedKernel chứa BaseEntity, PagedResult, SettingsEncryptionHelper và các ngoại lệ dùng chung. Hai Building Block độc lập với nhau và không tham chiếu project khác.
- Đã bỏ các project Core, Infrastructure và Services. Các script bên ngoài repository cần đổi đường dẫn project CLI thành Tools/SoulPilates.Migration. Tên assembly và tham số lệnh giữ nguyên. Chạy ping để kiểm tra database đích trước khi nhập.

## Bản đồ chuyển đổi

Cả tám giai đoạn đã được triển khai. Bảng sau ghi nhận module sở hữu dữ liệu và những trường hợp đọc liên module.

| Đợt | Module | Collection hoặc nguồn dữ liệu chính |
| --- | --- | --- |
| 1 | Equipment | Equipment |
| 2 | Media | Kho đối tượng. URL thuộc bản ghi của module nghiệp vụ |
| 2 | StudioRentals | Đọc Staff, CalendarSessions, ClientPackages, Invoices, Payments, Products qua các hợp đồng truy vấn |
| 2 | Catalog | Products, MerchandiseSkus, StockReceipts, LowStockAlerts |
| 2 | Administration | Settings, GlobalSettings, AuditLogs, MonthlyAllocationOverrides |
| 3 | Identity | Users, CustomerAccounts, RoleModuleDefinitions, DashboardLayouts |
| 3 | Clients | Clients |
| 3 | Staff | Staff, StaffShifts, StaffRateRevisions, MonthlyCommissionOverrides |
| 4 | Memberships | ClientPackages, PackageFreezes, PackageLedgerLogs |
| 4 | Scheduling | CalendarSessions, Attendances, ClassBlueprints, Waitlist |
| 5 | Billing | Invoices |
| 5 | Payments | Payments, PaymentRecords, PaymentLocks, PaymentReferences, PaymentReviews, PayOsAttempts, PayOsSettings, StripeProcessedEvents |
| 6 | Accounting | Expenses, CapitalInvestments, MonthlyWashouts, OwnerProfiles, OwnerDistributions, OwnerLoans, OwnerLoanPayments, ReimbursementSettleBatches, PartnerPayables, StaffPayables |
| 6 | Payroll | PayrollRuns, Bonuses, RefereePayouts, ReceptionistDailyCustomTasks, ReceptionistDailyTaskLogs, ReceptionistKpiMonthOverrides |
| 6 | Marketing | Partners, ReviewUploads |
| 7 | Marketing | Promotions, PromoRedemptions, VoucherBatches, VoucherRedemptions, VoucherTrafficLogs, VisitorEvents |
| 7 | Notifications | EmailLogs, NotificationRules, PushSubscriptions |
| 7 | Reporting | Đọc dữ liệu nghiệp vụ và xuất báo cáo, không sở hữu collection riêng |
| 8 | Migration | MigrationImportLog và lệnh nhập dữ liệu qua contract của từng module |
| 9 | Hoàn tất chuyển đổi | Billing sở hữu PDF, kết nối MongoDB dùng chung, CLI trong Tools |

Khi thay đổi luồng thanh toán, kiểm tra lại webhook lặp, khóa thanh toán và cả hai cấu hình build. Khi cập nhật script vận hành, dùng đường dẫn CLI dưới Tools.

## Cách thêm module

1. Ghi nhận route, phân quyền, JSON, BSON, index, tác vụ nền và các nơi đang ghi dữ liệu. Chạy test HTTP trên mã cũ để có kết quả đối chiếu.
2. Tạo project net10.0 trong `Modules/SoulPilates.Modules.<Tên>`. Thêm vào solution, project host, test và bước COPY trước restore của Dockerfile.
3. Đặt DTO và interface công khai trong Contracts. Dùng internal cho Domain, Application và Infrastructure. Presentation chỉ công khai controller. Đăng ký module bằng một extension method. Chỉ project test được truy cập internals.
4. SharedKernel không tham chiếu project khác. Module chỉ tham chiếu SharedKernel hoặc module khác qua Contracts. MSBuild kiểm tra ProjectReference và chặn vòng phụ thuộc. Thêm test cho bề mặt public và danh sách phụ thuộc cho phép của từng module.
5. Chuyển từng nơi gọi, kể cả CLI và tác vụ nền nếu có. Xóa implementation cũ sau khi kiểm tra mọi nơi sử dụng. Không đổi định dạng dữ liệu trong PR tách module.
6. Chạy các lệnh dưới đây với .NET 10 và Docker. MongoFixture dùng Testcontainers mặc định hoặc MONGO_TEST_URI trỏ tới MongoDB kiểm thử. Fixture tạo và xóa database riêng.

```sh
dotnet build SoulPilates.slnx
dotnet run --no-build --project Tools/SoulPilates.Migration -- --help
dotnet test SoulPilates.Tests --filter 'FullyQualifiedName~Architecture|FullyQualifiedName~Modules.Equipment|FullyQualifiedName~Integration'
dotnet test SoulPilates.slnx
docker build -f SoulPilates.API/Dockerfile --build-arg PAYMENT_BUILD=STANDARD .
docker build -f SoulPilates.API/Dockerfile --build-arg PAYMENT_BUILD=PAYOS_SIMULATOR .
```

Khi triển khai staging, kiểm tra danh sách thiết bị và gói tập công khai, thao tác ảnh với kho S3 thử nghiệm, tồn kho và lịch sử tặng hàng, cấu hình Admin và công nợ thuê phòng. Theo dõi lỗi 5xx, lỗi tạo index và lỗi phân quyền trên các nhóm route đã tách. Nếu phát hiện hồi quy, triển khai lại image trước đó.
