import QRCode from "qrcode";
import "./vietqr.css";

// The QR payload stays in the browser. Status checks use only the order/link pair.
export async function showQr(link, title, statusOf, local, review, signal, cancel) {
  const until = Date.parse(link.expiresAt);
  const qr = link.qr;
  const image = qr?.qrCode ? await QRCode.toDataURL(qr.qrCode, {
    width: 640, margin: 4, errorCorrectionLevel: "M"
  }).catch(() => null) : null;
  if (!image && !link.checkoutUrl) throw new Error(review());
  if (signal?.aborted) return false;
  const dialog = document.createElement("dialog");
  dialog.className = "sp-vqr";
  dialog.setAttribute("aria-labelledby", "vqr-title");
  dialog.innerHTML = `
    <button type="button" class="vqr-close" autofocus>×</button>
    <small>SOUL PILATES</small>
    <h2 id="vqr-title"></h2>
    <strong></strong>
    <section hidden>
      <img alt="VietQR" width="224" height="224">
      <div class="vqr-tools"><time></time><a></a></div>
      <dl></dl>
    </section>
    <p role="status"></p>
    <button type="button" class="vqr-change" hidden></button>
    <footer></footer>`;
  const get = selector => dialog.querySelector(selector);
  get("h2").textContent = title;
  get("strong").textContent = link.amount.toLocaleString("vi-VN") + " ₫";
  const close = get("button");
  close.setAttribute("aria-label", local("Close", "Đóng"));
  close.onclick = () => dialog.close();
  const change = get(".vqr-change");
  change.textContent = local("Cancel QR and change payment method", "Hủy mã QR và đổi phương thức");
  const section = get("section"), note = get("p"), action = get("a");
  const checking = local("Checking payment… Please do not pay again.", "Đang kiểm tra giao dịch… Vui lòng không chuyển tiền lần nữa.");
  note.textContent = checking;
  if (image) {
    get("img").src = action.href = image;
    action.download = "VietQR-" + link.orderCode + ".png";
    action.textContent = local("Save QR", "Tải mã QR");
    for (const [label, value, canCopy] of [
      [local("Bank BIN", "Mã ngân hàng"), qr.bin],
      [local("Account holder", "Chủ tài khoản"), qr.accountName],
      [local("Account number", "Số tài khoản"), qr.accountNumber, true],
      [local("Transfer note", "Nội dung CK"), qr.description, true]
    ]) {
      if (!value) continue;
      const dt = document.createElement("dt"), dd = document.createElement("dd");
      dt.textContent = label;
      dd.textContent = value;
      if (canCopy) {
        const copy = document.createElement("button");
        copy.type = "button";
        copy.textContent = local("Copy", "Sao chép");
        copy.setAttribute("aria-label", copy.textContent + " " + label);
        copy.onclick = async () => {
          try {
            await navigator.clipboard.writeText(value);
            copy.textContent = "✓";
          } catch { copy.textContent = local("Copy manually", "Chép thủ công"); }
        };
        dd.append(copy);
      }
      get("dl").append(dt, dd);
    }
  } else {
    // Old orders may only have the hosted payment link. Never redirect automatically.
    get("img").remove();
    action.href = link.checkoutUrl;
    action.textContent = local("Open payOS in a new tab", "Mở payOS trong tab mới");
    action.target = "_blank";
    action.rel = "noopener noreferrer";
  }

  document.body.append(dialog);
  dialog.showModal();
  let paid = false, timer, finished = false;
  const abort = new AbortController();
  const dismiss = () => dialog.close();
  signal?.addEventListener("abort", dismiss, { once:true });
  const closed = new Promise(resolve => {
    dialog.onclose = () => {
      finished = true;
      clearTimeout(timer);
      clearInterval(clock);
      clearTimeout(expiry);
      abort.abort();
      signal?.removeEventListener("abort", dismiss);
      dialog.remove();
      resolve(paid);
    };
  });
  function tick() {
    const remaining = Math.ceil((until - Date.now()) / 1000);
    if (remaining <= 0) {
      change.hidden = section.hidden = true;
      get("footer").textContent = "";
      note.textContent = checking;
      return;
    }
    get("time").textContent = local("Expires in ", "Hết hạn sau ") +
      [Math.floor(remaining / 60), remaining % 60].map(x => String(x).padStart(2,"0")).join(":");
  }
  const clock = setInterval(tick, 1000);
  const expiry = setTimeout(tick, Math.max(0, until - Date.now()));
  function finish(message) {
    clearInterval(clock);
    clearTimeout(expiry);
    finished = true;
    change.hidden = section.hidden = true;
    get("footer").textContent = "";
    note.textContent = message;
    if (paid) {
      note.classList.add("vqr-paid");
      timer = setTimeout(dismiss, 1300);
    }
  }
  let cancelling = false;
  dialog.oncancel = event => { if (cancelling) event.preventDefault(); };
  change.onclick = async () => {
    if (!cancel || cancelling || finished) return;
    cancelling = true;
    close.disabled = true;
    clearTimeout(timer);
    abort.abort();
    change.hidden = section.hidden = true;
    get("footer").textContent = "";
    note.textContent = local("Cancelling QR…", "Đang hủy mã QR…");
    let status;
    try { status = await cancel(); }
    catch { status = "UNKNOWN"; }
    close.disabled = false;
    if (!dialog.open) return;
    if (status === "CANCELLED") return dismiss();
    cancelling = false;
    if (status === "PAID") return received();
    if (status === "EXPIRED") return expired();
    finish(local("Cancellation could not be confirmed. Do not pay again. Check with reception.",
      "Chưa xác nhận được việc hủy mã. Vui lòng không chuyển thêm tiền và liên hệ lễ tân."));
  };
  function received() {
    paid = true;
    finish(local("Payment received. Thank you!", "Đã nhận thanh toán. Cảm ơn bạn!"));
  }
  function expired() {
    finish(local("QR closed. If you paid, contact reception before retrying.",
      "Mã QR đã đóng. Nếu đã chuyển tiền, hãy liên hệ lễ tân trước khi thử lại."));
  }
  async function poll() {
    let status;
    try { status = await statusOf(abort.signal); }
    catch { status = "OFFLINE"; }
    if (finished || cancelling || !dialog.open) return;
    if (status === "PAID") return received();
    if (["CANCELLED", "EXPIRED"].includes(status)) return expired();
    if (!["PENDING", "APPLYING", "OFFLINE"].includes(status) || Date.now() > until + 65000)
      return finish(review());
    tick();
    section.hidden = status !== "PENDING" || Date.now() >= until;
    change.hidden = !cancel || section.hidden;
    note.textContent = section.hidden ? checking : local("Waiting for bank confirmation", "Đang chờ ngân hàng xác nhận");
    get("footer").textContent = section.hidden ? "" : cancel
      ? local("Only cancel if you have not transferred money. Your booking timer stays the same.",
        "Chỉ hủy nếu bạn chưa chuyển tiền. Thời gian giữ chỗ không thay đổi.")
      : local("Closing this window does not cancel the order.",
      "Đóng cửa sổ này sẽ không hủy đơn.");
    timer = setTimeout(poll, 4000);
  }
  poll();
  return closed;
}
