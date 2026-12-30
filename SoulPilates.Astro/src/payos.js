import { getLocale } from "./i18n/index.js";
const api = import.meta.env.PUBLIC_API_URL;
export const local = (en, vi) => getLocale() === "vi" ? vi : en;
export const review = () => local(
  "Payment needs checking. Do not pay again. Please contact reception.",
  "Khoản thu cần đối soát. Vui lòng không trả thêm và liên hệ lễ tân."
);
export function checkout(link, kind) {
  if (link.status === "PAID") {
    location.assign(kind === "package" ? "/my-package" : "/my-bookings");
    return;
  }
  const url = new URL(link.checkoutUrl);
  if (link.status !== "PENDING" || url.origin !== "https://pay.payos.vn" || Date.parse(link.expiresAt) <= Date.now())
    throw new Error(review());
  sessionStorage.setItem("payos:" + link.orderCode, kind);
  location.assign(url.href);
}
export async function balance(token, attendanceId, method, expected) {
  const response = await fetch(api + "/api/payment/payos/balance", {
    method: "POST",
    headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
    body: JSON.stringify({ attendanceId, method, expected })
  });
  if (!response.ok) throw new Error(review());
  return response.json();
}
