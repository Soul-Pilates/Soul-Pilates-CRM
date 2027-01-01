# Tự động deploy Staging từ develop

Sau khi merge workflow, mỗi push lên `develop` sẽ build và publish hai image. Khi bật `STAGING_AUTO_DEPLOY`, job `deploy-staging` yêu cầu VPS triển khai đúng SHA vừa publish. Job chỉ chạy sau khi kiểm tra deploy, Nginx, biên dịch .NET và publish thành công. Lỗi test nghiệp vụ .NET vẫn là cảnh báo trên Staging. Production vẫn deploy thủ công và yêu cầu test đạt.

PR, nhánh tính năng, main và nút **Run workflow** không kích hoạt deploy. **Re-run jobs** của push develop có thể chạy lại deploy nếu SHA vẫn là đầu nhánh. Nếu VPS đã thấy commit mới hơn, job cũ báo lỗi và dừng trước khi gọi Docker.

## 1. Chuẩn bị VPS

Áp dụng sau khi merge vào develop. Dùng checkout riêng đã chạy được [deploy thủ công](GITHUB-ACTIONS.md#staging). Tài khoản SSH triển khai cần quyền ghi checkout, đọc Git origin, chạy Docker và đã đăng nhập GHCR bằng quyền đọc package. Kiểm tra Git và GHCR hoạt động không cần nhập mật khẩu trong phiên SSH mới. Không dùng khóa đăng nhập cá nhân làm secret CI. Tài khoản có quyền Docker trên VPS dùng chung có quyền rất lớn. Chỉ merge code được tin cậy vào develop, đặc biệt là script và Compose.

Trên VPS, dưới tài khoản triển khai, chạy các lệnh sau khi xác nhận checkout sạch. Cần quyền sudo cho lệnh install. File cài đặt độc lập với nhánh đang checkout. Cài lại khi thay đổi `deploy/staging-ssh`.

```bash
cd /opt/soulpilates-staging
git status --short
git switch develop
git pull --ff-only origin develop
command -v flock
sudo install -o root -g root -m 0755 deploy/staging-ssh /usr/local/sbin/soulpilates-staging-deploy
sudo cat /etc/ssh/ssh_host_ed25519_key.pub
```

Ghi lại khóa **công khai** của máy chủ qua phiên quản trị tin cậy. Runner cần kết nối SSH trực tiếp tới VPS qua IP hoặc DNS trỏ thẳng tới VPS. Không dùng địa chỉ proxy HTTP của Cloudflare. Giữ nguyên giới hạn truy cập website Staging trong Nginx.

## 2. Tạo khóa CI riêng trên Mac

```bash
ssh-keygen -t ed25519 -N '' -C soulpilates-staging-ci -f ~/.ssh/soulpilates_staging_ci
cat ~/.ssh/soulpilates_staging_ci.pub
```

Trên VPS, thay phần giữa dấu nháy bằng **toàn bộ dòng .pub** vừa tạo. Chỉ thêm khóa một lần, kèm đầy đủ tùy chọn giới hạn. Không dùng ssh-copy-id cho khóa này.

```bash
public_key='ssh-ed25519 AAAA... soulpilates-staging-ci'
mkdir -p ~/.ssh
chmod 700 ~/.ssh
printf '\nrestrict,command="/usr/local/sbin/soulpilates-staging-deploy" %s\n' "$public_key" >> ~/.ssh/authorized_keys
chmod 600 ~/.ssh/authorized_keys
```

[OpenSSH](https://man.openbsd.org/sshd.8#AUTHORIZED_KEYS_FILE_FORMAT) buộc khóa này đi qua script giới hạn lệnh. Script chỉ chấp nhận `deploy-staging SHA` với SHA đầy đủ trùng origin/develop. Kiểm tra trên Mac bằng lệnh bên dưới. Phải nhận thông báo `Expected deploy-staging and one full commit SHA.` và mã thoát 2. Nếu nhận kết quả của `whoami`, gỡ khóa và sửa cấu hình trước khi tiếp tục.

```bash
ssh -T -o IdentitiesOnly=yes -i ~/.ssh/soulpilates_staging_ci -p 22 USER@HOST whoami
```

## 3. Cấu hình GitHub

Trong **Settings → Environments**, tạo [environment](https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments) tên `staging`. Chọn **Selected branches and tags** và chỉ cho phép branch `develop`. Không thêm required reviewer nếu muốn tự động hoàn toàn. Giới hạn quyền push lên develop và review thay đổi workflow. Nếu gói GitHub không hỗ trợ cấu hình này, giữ CD tắt cho đến khi có biện pháp kiểm soát phù hợp.

Thêm các **Environment secrets** sau vào staging.

| Tên | Giá trị |
|---|---|
| STAGING_SSH_HOST | IP IPv4 hoặc DNS trực tiếp, không kèm giao thức hoặc port |
| STAGING_SSH_PORT | Port SSH, có thể bỏ qua nếu dùng 22 |
| STAGING_SSH_USER | Tên tài khoản đã cài public key |
| STAGING_SSH_KEY | Nội dung private key CI nhiều dòng, gồm cả dòng đầu và cuối |
| STAGING_KNOWN_HOSTS | Một dòng `HOST ssh-ed25519 AAAA...` từ khóa máy chủ ở bước 1. Nếu dùng port khác 22, dùng `[HOST]:PORT ssh-ed25519 AAAA...` |

Trên Mac có thể đưa private key thẳng vào GitHub, không cần in ra terminal. Không gửi private key qua chat hoặc commit vào repo. Không đưa staging.env, prod.env hoặc PAT của VPS lên Actions.

```bash
gh secret set STAGING_SSH_KEY --env staging < ~/.ssh/soulpilates_staging_ci
```

Sau khi hoàn tất các bước trên, bật **Repository variable** trong Settings → Secrets and variables → Actions → Variables, hoặc chạy từ checkout trên Mac.

```bash
gh variable set STAGING_AUTO_DEPLOY --body true
```

## 4. Kiểm tra và vận hành

Theo dõi push tiếp theo trong **Actions → CRM images → deploy-staging**. Có thể chạy lại toàn bộ workflow của push develop hiện tại để kiểm tra ngay. Job chỉ thành công khi lệnh SSH hoàn tất và VPS nhận API 401, website 200 trên loopback. Kiểm tra thêm HTTPS từ IP được phép và đối chiếu tag của cả hai container với SHA trên GitHub.

```bash
docker inspect --format '{{.Config.Image}}' soulpilates-staging-backend soulpilates-staging-frontend
```

Để tạm dừng trước khi đồng bộ dữ liệu hoặc thử nhánh khác, chạy trên VPS và chờ job đang chạy kết thúc. Job mới sẽ báo lỗi khi có file tạm dừng. Xóa file khi muốn tiếp tục.

```bash
cd /opt/soulpilates-staging
touch .git/pause-staging-deploy
# Sau khi bảo trì xong
rm .git/pause-staging-deploy
```

Để tắt hẳn job mới, đặt biến repository `STAGING_AUTO_DEPLOY=false`. Biến này không hủy job đã bắt đầu. Nếu kiểm tra HTTP thất bại, container có thể đã được thay thế. Xem log và [rollback thủ công](GITHUB-ACTIONS.md#xem-phiên-bản-và-rollback) bằng SHA đã hoạt động. Không tự động rollback dữ liệu.
