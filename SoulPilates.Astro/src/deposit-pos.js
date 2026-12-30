import { local, balance, review, checkout } from "./payos.js";
const api = import.meta.env.PUBLIC_API_URL;
const vnd = amount => amount.toLocaleString("vi-VN") + " ₫";

// Re-read the invoice. Never put a deposited booking into a general POS cart.
export async function collectDeposit(id, token, onPaid) {
  async function invoice() {
    const response = await fetch(api + "/api/invoice/" + encodeURIComponent(id), {
      headers: { Authorization: "Bearer " + token }, cache: "no-store"
    });
    if (!response.ok) throw new Error();
    return response.json();
  }
  const inv = await invoice();
  if (inv.status === "PAID") {
    alert(local("Paid", "Đã thanh toán"));
    await onPaid();
    return;
  }
  if (!["PARTIAL", "UNPAID", "PENDING"].includes(inv.status) || !(inv.balanceDue > 0)) throw new Error();
  const attendance = inv.lines.find(l => l.attendanceId)?.attendanceId;
  if (!attendance || !inv.payments.some(p => ["PAYOS", "STRIPE"].includes(p.paymentMethod))) return inv;
  if (inv.status !== "PARTIAL" || inv.payments.some(p => p.amountPaid < 0)) throw new Error();

  const dialog = document.createElement("dialog");
  dialog.className = "sp-deposit";
  dialog.style.cssText = "border:none;border-radius:20px;padding:28px;width:min(420px,90vw);color:var(--color-text);background:var(--color-surface,white)";
  dialog.innerHTML = `
    <style>dialog.sp-deposit [hidden] { display: none !important; }</style>
    <small></small><h2 style="margin:12px 0"></h2>
    <p role="status" style="margin-bottom:16px"></p>
    <div style="display:flex;gap:10px;flex-wrap:wrap">
      <button class="btn btn-primary" hidden>VietQR · payOS</button>
      <button class="btn btn-secondary">${local("Switch to cash", "Chuyển sang tiền mặt")}</button>
      <button class="btn btn-primary" hidden>${local("Show QR", "Mở mã QR")}</button>
      <button class="btn btn-ghost">${local("Close", "Đóng")}</button>
    </div>`;
  const [qr, cash, show, close] = dialog.querySelectorAll("button");
  const lifetime = new AbortController();
  const message = dialog.querySelector("p");
  const title = dialog.querySelector("h2");
  dialog.querySelector("small").textContent = inv.invoiceNumber + " · " + inv.clientName;
  title.textContent = local("Remaining ", "Còn phải thu ") + vnd(inv.balanceDue);
  message.textContent = local("Select a method before accepting payment.", "Hãy chọn phương thức trước khi nhận tiền.");
  document.body.append(dialog);
  dialog.showModal();
  close.onclick = () => dialog.close();
  let busy = false, stopped = false, ready = false;
  let deadline;
  function clearDeadline() { clearTimeout(deadline); }

  const timer = setInterval(async () => {
    if (busy || stopped || !dialog.open) return;
    try {
      const latest = await invoice();
      if (busy || stopped || !dialog.open) return;
      if (latest.status === "PAID") paid();
      else if (latest.status !== "PARTIAL" || latest.balanceDue !== inv.balanceDue) stop(review());
    } catch { if (!busy && !stopped) stop(review()); }
  }, 5000);
  dialog.onclose = () => { stopped = true; lifetime.abort(); clearDeadline(); clearInterval(timer); dialog.remove(); };
  function stop(note) {
    stopped = true; lifetime.abort();
    clearDeadline();
    clearInterval(timer);
    qr.hidden = cash.hidden = show.hidden = true;
    message.textContent = note;
  }
  function paid() {
    stop(local("Do not collect any more money.", "Không thu thêm tiền."));
    title.textContent = local("Paid", "Đã thanh toán");
    onPaid();
  }
  async function collect(method) {
    if (busy || stopped) return;
    clearDeadline();
    busy = qr.disabled = cash.disabled = true;
    show.hidden = true;
    message.textContent = local("Checking payment…", "Đang kiểm tra thanh toán…");
    try {
      const link = await balance(token, attendance, method, inv.balanceDue);
      if (stopped || !dialog.open) return;
      if (link.status === "PAID") return paid();
      if (link.status === "CASH_READY") {
        ready = true;
        qr.hidden = true;
        message.textContent = local("QR closed. Confirm only after receiving cash.", "Mã QR đã đóng. Chỉ xác nhận sau khi nhận tiền mặt.");
        message.textContent += local(" Reserved until ", " Giữ quyền thu đến ") + new Date(link.expiresAt).toLocaleTimeString();
        deadline = setTimeout(() => stop(local("Cash hold expired. Reopen the invoice to check payment.",
          "Hết thời gian giữ quyền thu. Mở lại hóa đơn để kiểm tra thanh toán.")), Math.max(0, Date.parse(link.expiresAt) - Date.now()));
        cash.textContent = local("Received ", "Đã nhận ") + vnd(link.amount);
        cash.onclick = () => collect("CASH");
      } else if (link.status === "PENDING") {
        qr.hidden = true;
        show.onclick = async () => {
          // Prevent switching to cash while the QR chunk is still loading.
          show.disabled = cash.disabled = true;
          try {
            const confirmed = await checkout(link, "balance", title.textContent, { signal: lifetime.signal });
            if (confirmed && !stopped) paid();
          } catch { if (!stopped) stop(review()); }
          finally { show.disabled = cash.disabled = false; }
        };
        show.hidden = false;
        show.click();
        message.textContent = local("Waiting for the bank. QR expires at ", "Chờ ngân hàng xác nhận. QR hết hạn lúc ")
          + new Date(link.expiresAt).toLocaleTimeString();
        deadline = setTimeout(() => {
          if (dialog.open && !show.hidden) {
            show.hidden = true;
            qr.hidden = false;
            message.textContent = local("Recheck before reissuing QR.", "Kiểm tra trước khi cấp lại mã QR.");
          }
        }, Math.max(0, Date.parse(link.expiresAt) - Date.now()));
      } else stop(review());
    } catch { stop(review()); }
    finally {
      busy = qr.disabled = false;
      cash.disabled = show.disabled;
    }
  }
  qr.onclick = () => collect("QR");
  cash.onclick = () => collect("PREPARE_CASH");
  try {
    const settings = await fetch(api + "/api/payment/checkout-settings").then(r => r.json());
    if (settings.allowOnlinePayment && !busy && !stopped && !ready) qr.hidden = false;
  } catch { /* Cash remains available subject to server reconciliation. */ }
}
