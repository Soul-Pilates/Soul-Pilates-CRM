import { t } from "./i18n/index.js";

export function mountSePay(api, token) {
  mountCards(api, token);
  const form = document.querySelector("#sePaySettings");
  const fields = form.elements;
  const status = form.querySelector("[role=status]");
  const preview = form.querySelector("figure");
  const endpoint = api + "/api/settings/sepay";
  const label = key => t("admin.sepay." + key);
  const webhook = new URL(api + "/api/payment/sepay/webhook", location.origin).href;
  form.querySelector("code").textContent = webhook;
  form.querySelector("[data-copy]").onclick = async () => {
    try {
      await navigator.clipboard.writeText(webhook);
      status.textContent = label("copied");
    } catch { status.textContent = label("manual"); }
  };
  form.oninput = () => {
    preview.hidden = true;
    status.textContent = "";
  };

  async function request(action) {
    const load = action === "load";
    const sample = action === "preview";
    const values = Object.fromEntries(new FormData(form));
    values.enabled = fields.enabled.checked;
    values.sandbox = fields.sandbox.checked;
    values.autoReconcile = fields.autoReconcile.checked;
    if (sample) { delete values.secret; delete values.apiToken; }
    fields.controls.disabled = true;
    preview.hidden = true;
    status.textContent = label("busy");
    try {
      const response = await fetch(endpoint + (sample ? "/preview" : ""), {
        method: load ? "GET" : "POST", cache: "no-store",
        headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
        body: load ? undefined : JSON.stringify(values)
      });
      if (!response.ok) {
        status.textContent = label(response.status === 409 ? "pending" : response.status === 400 ? "invalid" : "error");
        return;
      }
      const data = await response.json();
      if (sample) {
        const { default: QRCode } = await import("qrcode");
        preview.querySelector("img").src = await QRCode.toDataURL(data.qrCode, { width: 360 });
        preview.hidden = false;
        status.textContent = "";
      } else {
        for (const key of ["bin", "gateway", "account", "name", "prefix"])
          fields.namedItem(key).value = data[key];
        fields.enabled.checked = data.enabled;
        fields.bankAccountId.value = data.bankAccountId || "";
        fields.sandbox.checked = data.sandbox !== false;
        fields.autoReconcile.checked = data.autoReconcile;
        fields.apiToken.value = "";
        fields.apiToken.placeholder = label(data.hasApiToken ? "keep" : "optionalToken");
        fields.secret.value = "";
        fields.secret.placeholder = label(data.hasSecret ? "keep" : "newKey");
        status.textContent = label(load ? (data.hasSecret ? "configured" : "missing") : "saved");
      }
    } catch { status.textContent = label("error"); }
    finally {
      fields.controls.disabled = false;
      if (action === "save") fields.apiToken.value = fields.secret.value = "";
    }
  }
  form.onsubmit = event => {
    event.preventDefault();
    request(event.submitter?.value === "preview" ? "preview" : "save");
  };
  request("load");
}

function mountCards(api, token) {
  const form = document.getElementById("sePayCards");
  const fields = form.elements;
  const status = form.querySelector("[role=status]");
  const controls = form.querySelector("fieldset");
  const label = key => t("admin.sepay." + key);
  form.querySelector("code").textContent = new URL(api + "/api/payment/sepay/card/ipn", location.origin).href;

  async function request(save) {
    const data = Object.fromEntries(new FormData(form));
    data.enabled = fields.enabled.checked;
    data.napasEnabled = fields.napasEnabled.checked;
    data.sandbox = fields.sandbox.checked;
    controls.disabled = true;
    status.textContent = label("busy");
    try {
      const response = await fetch(api + "/api/settings/sepay/card", {
        method: save ? "POST" : "GET", cache: "no-store",
        headers: { Authorization: "Bearer " + token, "Content-Type": "application/json" },
        body: save ? JSON.stringify(data) : undefined
      });
      if (!response.ok) throw new Error();
      const config = await response.json();
      fields.enabled.checked = config.enabled;
      fields.napasEnabled.checked = !!config.napasEnabled;
      fields.sandbox.checked = config.sandbox;
      fields.merchant.value = config.merchant;
      for (const key of [fields.secret, fields.ipnSecret]) {
        key.value = "";
        key.required = !config.configured;
        key.placeholder = config.configured ? label("keyStored") : "";
      }
      status.textContent = save ? label("cardSaved") : "";
      controls.disabled = false;
    } catch {
      status.textContent = label("cardError");
      if (save) controls.disabled = false;
    }
  }
  form.onsubmit = event => { event.preventDefault(); request(true); };
  request(false);
}
