import { local, balance, review, checkout } from "./payos.js";
const api = import.meta.env.PUBLIC_API_URL;
const vnd = amount => amount.toLocaleString("vi-VN") + " ₫";

// A corrected payment label must not change how a deposit is collected.
export function isDeposit(inv) {
  return inv.isOnlineDeposit ?? (inv.lines.some(l => l.attendanceId) &&
    inv.payments.some(p => ["PAYOS", "STRIPE"].includes(p.paymentMethod)));
}

export async function loadInvoice(id, token) {
  const response = await fetch(api + "/api/invoice/" + encodeURIComponent(id), {
    headers: { Authorization: "Bearer " + token }, cache: "no-store"
  });
  if (!response.ok) throw new Error();
  return response.json();
}

export async function collectDeposit(id, token, onPaid, { openQr = false, onOpen } = {}) {
  const inv = await loadInvoice(id, token);
  if (inv.status === "PAID") {
    alert(local("Paid", "Đã thanh toán"));
    await onPaid();
    return;
  }
  if (!["PARTIAL", "UNPAID", "PENDING"].includes(inv.status) || !(inv.balanceDue > 0)) throw new Error();
  const attendance = inv.lines.find(l => l.attendanceId)?.attendanceId;
  if (!attendance || !isDeposit(inv)) {
    if (openQr) throw new Error();
    return inv;
  }
  if (inv.status !== "PARTIAL" || inv.payments.some(p => p.amountPaid < 0)) throw new Error();

  if (document.querySelector("dialog.sp-deposit[open]")) return;
  onOpen?.(inv);
  const dialog = document.createElement("dialog");
  dialog.className = "sp-deposit";
  dialog.style.cssText = `
    position: fixed; inset: 0; margin: auto; box-sizing: border-box;
    width: min(420px, 90vw); max-height: 90dvh; overflow: auto;
    border: none; border-radius: 20px; padding: 28px;
    color: var(--color-text); background: var(--color-surface, white);
  `;
  dialog.innerHTML = `
    <style>dialog.sp-deposit [hidden] { display: none !important; }</style>
    <small></small><h2 style="margin:12px 0"></h2>
    <p role="status" style="margin-bottom:16px"></p>
    <div style="display:flex;gap:10px;flex-wrap:wrap">
      <button class="btn btn-primary">VietQR · payOS</button>
      <button class="btn btn-secondary">${local("Switch to cash", "Chuyển sang tiền mặt")}</button>
      <button class="btn btn-ghost">${local("Close", "Đóng")}</button>
    </div>`;
  const [qr, cash, close] = dialog.querySelectorAll("button");
  const lifetime = new AbortController();
  const message = dialog.querySelector("p");
  const title = dialog.querySelector("h2");
  dialog.querySelector("small").textContent = inv.invoiceNumber + " · " + inv.clientName;
  title.textContent = local("Remaining ", "Còn phải thu ") + vnd(inv.balanceDue);
  message.textContent = local("Select a method before accepting payment.", "Hãy chọn phương thức trước khi nhận tiền.");
  document.body.append(dialog);
  dialog.showModal();
  close.onclick = () => dialog.close();
  let busy = false, stopped = false, hold = null, deadline;
  const cashLabel = cash.textContent;
  const qrLabel = local("Open / create VietQR", "Mở / tạo lại VietQR");
  qr.textContent = qrLabel;
  function resetCash() {
    clearTimeout(deadline);
    hold = null;
    cash.textContent = cashLabel;
    qr.textContent = qrLabel;
  }
  function stop() {
    stopped = true;
    lifetime.abort();
    clearTimeout(deadline);
    clearInterval(timer);
    qr.hidden = cash.hidden = true;
  }
  function paid() {
    if (stopped) return;
    stop();
    title.textContent = local("Paid", "Đã thanh toán");
    message.textContent = local("Do not collect any more money.", "Không thu thêm tiền.");
    onPaid();
  }
  const timer = setInterval(async () => {
    if (busy || stopped || !dialog.open) return;
    try {
      const latest = await loadInvoice(id, token);
      if (busy || stopped || !dialog.open) return;
      if (latest.status === "PAID") paid();
      else if (latest.status !== "PARTIAL" || latest.balanceDue !== inv.balanceDue) {
        stop();
        message.textContent = review();
      }
    } catch {
      // A transient connection failure must not remove the recovery button.
      if (!busy && !stopped) message.textContent = review();
    }
  }, 5000);
  dialog.onclose = () => { stop(); dialog.remove(); };

  function restoreCash(link) {
    hold = link;
    cash.textContent = local("Received ", "Đã nhận ") + vnd(link.amount);
    qr.textContent = local("Return to VietQR", "Quay lại VietQR");
    message.textContent = local("Confirm only after receiving cash. Reserved until ",
      "Chỉ xác nhận sau khi nhận tiền mặt. Giữ quyền thu đến ") + new Date(link.expiresAt).toLocaleTimeString();
    deadline = setTimeout(() => {
      resetCash();
      message.textContent = local("Cash hold expired. Select a method to recheck.",
        "Hết thời gian giữ quyền thu. Chọn phương thức để kiểm tra lại.");
    }, Math.max(0, Date.parse(link.expiresAt) - Date.now()));
  }

  async function collect(method) {
    if (busy || stopped || !dialog.open) return;
    const cashOrderCode = hold?.orderCode;
    if (method === "QR" && hold && !confirm(local(
      "Only switch back if you have not received cash. Release this cash hold and request a new QR?",
      "Chỉ đổi nếu chưa nhận tiền mặt. Bỏ giữ quyền thu tiền mặt và yêu cầu mã QR mới?"))) return;
    if (method === "PREPARE_CASH" && !confirm(local(
      "Switch to cash? This cancels any pending QR. Only continue if the client has not transferred money.",
      "Chuyển sang tiền mặt sẽ hủy mã QR đang chờ. Chỉ tiếp tục nếu khách chưa chuyển tiền."))) return;
    busy = qr.disabled = cash.disabled = true;
    resetCash();
    message.textContent = local("Checking payment…", "Đang kiểm tra thanh toán…");
    try {
      const link = await balance(token, attendance, method, inv.balanceDue, cashOrderCode);
      if (stopped || !dialog.open) return;
      if (link.status === "PAID") return paid();
      if (link.status === "CASH_READY") return restoreCash(link);
      if (link.status !== "PENDING") throw new Error();
      message.textContent = local("Reopen VietQR to check the current balance.",
        "Bấm mở VietQR để kiểm tra lại khoản còn thiếu.");
      const confirmed = await checkout(link, "balance", title.textContent, { signal: lifetime.signal });
      if (confirmed && dialog.open) paid();
    } catch (error) {
      if (stopped) return;
      if (error.code === "PAYMENT.BUSY") message.textContent = local(
        "Another cash hold is active. Check with the cashier before retrying.",
        "Đang có phiên thu tiền mặt khác. Hãy kiểm tra với thu ngân trước khi thử lại.");
      else if (error.code === "PAYOS.DISABLED") message.textContent = local(
        "Online payments are disabled.", "Thanh toán trực tuyến đang tắt.");
      else message.textContent = review();
    } finally {
      busy = qr.disabled = cash.disabled = false;
    }
  }
  qr.onclick = () => collect("QR");
  cash.onclick = () => collect(hold ? "CASH" : "PREPARE_CASH");
  if (openQr) await collect("QR");
}
