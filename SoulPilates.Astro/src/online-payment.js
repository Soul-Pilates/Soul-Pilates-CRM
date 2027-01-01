import { getLocale } from "./i18n/index.js";
const api = import.meta.env.PUBLIC_API_URL;
export const local = (en, vi) => getLocale() === "vi" ? vi : en;
export const review = () => local(
  "Payment needs checking. Do not pay again. Please contact reception.",
  "Khoản thu cần đối soát. Vui lòng không trả thêm và liên hệ lễ tân."
);
export function validCheckoutUrl(url) {
  return url.origin === "https://pay.payos.vn";
}
export async function checkout(link, kind, title, { signal, cancel } = {}) {
  if (link.status === "PAID") return true;
  if (link.card || link.napas) {
    const { action, fields } = link.napas || link.card;
    if (link.status !== "PENDING" || !link.linkId || !(Date.parse(link.expiresAt) > Date.now()) ||
        !["https://pay-sandbox.sepay.vn/v1/checkout/init", "https://pay.sepay.vn/v1/checkout/init"].includes(action) ||
        fields.payment_method !== (link.napas ? "NAPAS_BANK_TRANSFER" : "CARD") || Number(fields.order_amount) !== link.amount) throw new Error(review());
    const form = document.createElement("form");
    form.method = "POST";
    form.action = action;
    for (const [name, value] of Object.entries(fields)) {
      const input = document.createElement("input");
      Object.assign(input, { type: "hidden", name, value });
      form.append(input);
    }
    sessionStorage.setItem("gateway:" + link.orderCode, JSON.stringify({ kind, id: link.linkId }));
    document.body.append(form);
    form.submit();
    return false;
  }
  const url = link.checkoutUrl ? new URL(link.checkoutUrl) : null;
  if (link.status !== "PENDING" || (url ? !validCheckoutUrl(url) : !link.qr?.qrCode) || !Number.isSafeInteger(link.orderCode)
      || !Number.isSafeInteger(link.amount) || link.amount <= 0 || !(Date.parse(link.expiresAt) > Date.now()))
    throw new Error(review());
  if (url) sessionStorage.setItem("payos:" + link.orderCode, kind);
  if (!link.linkId) throw new Error(review());
  const params = new URLSearchParams({ orderCode: String(link.orderCode), linkId: link.linkId });
  const statusOf = async signal => {
    const response = await fetch(api + "/api/payment/sepay/status?" + params, {
      cache: "no-store", signal: AbortSignal.any ? AbortSignal.any([signal, AbortSignal.timeout(10000)]) : signal
    });
    if (!response.ok) throw new Error();
    return (await response.json()).status;
  };
  const { showQr } = await import("./vietqr.js");
  return showQr(link, title, statusOf, local, review, signal, cancel);
}

export function afterPackage() {
  const resume = JSON.parse(sessionStorage.getItem("sp_booking_intent_after_pkg") || "null");
  if (!resume?.sessionId) return "/my-package";
  if (resume.intent) sessionStorage.setItem("sp_booking_intent", JSON.stringify(resume.intent));
  sessionStorage.removeItem("sp_booking_intent_after_pkg");
  return "/checkout?session=" + encodeURIComponent(resume.sessionId);
}

export async function balance(token, attendanceId, method, expected, cashOrderCode) {
  const response = await fetch(api + "/api/payment/sepay/balance", {
    method: "POST",
    headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
    body: JSON.stringify({ attendanceId, method, expected, cashOrderCode })
  });
  if (!response.ok) {
    const { message } = await response.json().catch(() => ({}));
    const error = new Error(review());
    error.code = message;
    throw error;
  }
  return response.json();
}
