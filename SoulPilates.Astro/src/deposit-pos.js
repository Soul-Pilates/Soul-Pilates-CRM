import "./deposit-success.css";
import { local, balance, review, checkout } from "./online-payment.js";
const api = import.meta.env.PUBLIC_API_URL;
const vnd = amount => amount.toLocaleString("vi-VN") + " ₫";

const depositStyle = `
    position: fixed; inset: 0; margin: auto; box-sizing: border-box;
    width: min(420px, 90vw); max-height: 90dvh; overflow: auto;
    border: none; border-radius: 20px; padding: 28px;
    color: var(--color-text); background: var(--color-surface, white);
  `;

// A corrected payment label must not change how a deposit is collected.
export function isDeposit(inv) {
  return inv.isOnlineDeposit ?? (inv.lines.some(l => l.attendanceId) &&
    inv.payments.some(p => ["SEPAY", "PAYOS", "STRIPE"].includes(p.paymentMethod)));
}

export const hasRefund = inv => inv.payments.some(p => p.amountPaid < 0 && !p.reversesPaymentId);

export async function loadInvoice(id, token) {
  const response = await fetch(api + "/api/invoice/" + encodeURIComponent(id), {
    headers: { Authorization: "Bearer " + token }, cache: "no-store"
  });
  if (!response.ok) throw new Error();
  return response.json();
}

function showReceipt(dialog, inv) {
  dialog.classList.add("is-paid");
  dialog.setAttribute("aria-labelledby", "receipt-title");
  dialog.setAttribute("aria-describedby", "receipt-summary");
  dialog.innerHTML = `
    <svg class="receipt-check" width="88" height="88" viewBox="0 0 88 88" fill="currentColor" aria-hidden="true">
      <circle cx="44" cy="44" r="44" opacity=".07"/>
      <circle cx="44" cy="44" r="36" opacity=".13"/>
      <circle cx="44" cy="44" r="28"/>
      <path d="m31 44 9 9 17-18" fill="none" stroke="white" stroke-width="4.5"
            stroke-linecap="round" stroke-linejoin="round" pathLength="1"/>
    </svg>
    <h2 id="receipt-title">${local("Payment successful", "Giao dịch thành công")}</h2>
    <p class="receipt-caption">${local("This invoice is paid in full.", "Hóa đơn đã được thanh toán đủ.")}</p>
    <div class="receipt-summary" id="receipt-summary">
      ${local("Balance paid", "Số tiền vừa thu")}
      <strong class="receipt-amount"></strong>
      <dl>
        <dt>${local("Invoice", "Hóa đơn")}</dt><dd></dd>
        <dt>${local("Customer", "Khách hàng")}</dt><dd></dd>
      </dl>
    </div>
    <div class="receipt-actions">
      <button type="button" class="btn btn-primary">${local("Done", "Hoàn tất")}</button>
    </div>`;
  dialog.querySelector(".receipt-amount").textContent = vnd(inv.balanceDue);
  const [number, customer] = dialog.querySelectorAll("dd");
  number.textContent = inv.invoiceNumber;
  customer.textContent = inv.clientName;
  const done = dialog.querySelector("button");
  done.onclick = () => dialog.close();
  done.focus();
  return dialog.querySelector(".receipt-actions");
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
  if (inv.status !== "PARTIAL" || hasRefund(inv)) throw new Error();

  if (document.querySelector("dialog.sp-deposit[open]")) return;
  onOpen?.(inv);
  const dialog = document.createElement("dialog");
  dialog.className = "sp-deposit";
  dialog.style.cssText = depositStyle;
  dialog.innerHTML = `
    <style>dialog.sp-deposit [hidden] { display: none !important; }</style>
    <small></small><h2 style="margin:12px 0"></h2>
    <p role="status" style="margin-bottom:16px"></p>
    <div style="display:flex;gap:10px;flex-wrap:wrap">
      <button class="btn btn-primary">VietQR · SePay</button>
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
  async function paid() {
    if (stopped) return;
    stop();
    const actions = showReceipt(dialog, inv);
    onPaid();
    try {
      const settled = await loadInvoice(id, token);
      if (!dialog.open) return;
      addCashUndo(actions, settled, token, async openQr => {
        dialog.close();
        await onPaid();
        try { await collectDeposit(id, token, onPaid, { openQr, onOpen }); }
        catch { alert(review()); }
      });
    } catch { /* The invoice remains the durable entry point. */ }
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
      else if (error.code === "SEPAY.DISABLED" || error.code === "PAYOS.DISABLED") message.textContent = local(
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

// A tender correction does not reopen an invoice. This action posts an offsetting
// entry for one specific verified cash balance before offering another collection.
export function addCashUndo(container, inv, token, onUpdated) {
  if (!["admin", "accountant"].includes(window.__userRole)) return;
  const payment = inv.payments.find(p => p.canUndoCashBalance);
  if (!payment || inv.status !== "PAID") return;
  const trigger = document.createElement("button");
  trigger.type = "button";
  trigger.className = "btn btn-secondary btn-sm";
  trigger.textContent = local("Undo cash balance", "Hoàn tác thu tiền mặt") + " · " + vnd(payment.amountPaid);
  container.prepend(trigger);
  trigger.onclick = () => {
    const modal = document.createElement("dialog");
    modal.className = "sp-deposit";
    modal.style.cssText = depositStyle;
    modal.setAttribute("aria-labelledby", "undoCashTitle");
    modal.innerHTML = `
      <form>
        <small></small>
        <h2 id="undoCashTitle" style="margin:12px 0"></h2>
        <p style="margin-bottom:16px">${local(
          "Only undo if no cash was received. The deposit and booking stay in place. No refund is sent.",
          "Chỉ hoàn tác nếu chưa nhận tiền mặt. Hệ thống giữ nguyên tiền cọc và chỗ đã đặt. Thao tác này không hoàn tiền cho khách.")}</p>
        <label style="display:block">${local("Reason (required)", "Lý do (bắt buộc)")}
          <textarea class="form-control" required maxlength="500" rows="2" style="width:100%;margin:6px 0 16px"></textarea>
        </label>
        <div style="display:flex;gap:8px;flex-wrap:wrap">
          <button class="btn btn-primary" type="submit" value="qr">${local("Undo and open VietQR", "Hoàn tác và mở VietQR")}</button>
          <button class="btn btn-secondary" type="submit" value="undo">${local("Undo only", "Chỉ hoàn tác")}</button>
          <button class="btn btn-ghost" type="button">${local("Cancel", "Hủy")}</button>
        </div>
        <p role="alert" style="margin-top:12px"></p>
      </form>`;
    modal.querySelector("small").textContent = inv.invoiceNumber + " · " + inv.clientName;
    modal.querySelector("h2").textContent = trigger.textContent;
    const form = modal.querySelector("form");
    const note = form.querySelector("textarea");
    const error = form.querySelector("[role=alert]");
    let busy = false;
    form.querySelector("[type=button]").onclick = () => modal.close();
    modal.oncancel = e => { if (busy) e.preventDefault(); };
    modal.onclose = () => modal.remove();
    form.onsubmit = async e => {
      e.preventDefault();
      if (busy) return;
      const reason = note.value.trim();
      if (!reason) {
        error.textContent = local("Enter a reason.", "Vui lòng nhập lý do.");
        return;
      }
      const openQr = e.submitter?.value === "qr";
      busy = true;
      form.querySelectorAll("button").forEach(b => b.disabled = true);
      error.textContent = local("Checking invoice…", "Đang kiểm tra hóa đơn…");
      try {
        const res = await fetch(api + "/api/invoice/" + encodeURIComponent(inv.id) +
          "/payments/" + encodeURIComponent(payment.id) + "/undo-cash-balance", {
          method: "POST", headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
          body: JSON.stringify({ reason })
        });
        if (!res.ok) throw new Error();
      } catch {
        busy = false;
        form.querySelector("[type=button]").disabled = false;
        error.textContent = local("Undo not confirmed. Reopen the invoice and check before collecting again.",
          "Chưa xác nhận được hoàn tác. Mở lại hóa đơn và kiểm tra trước khi thu tiếp.");
        return;
      }
      modal.close();
      trigger.remove();
      await onUpdated(openQr);
    };
    document.body.append(modal);
    modal.showModal();
  };
}
