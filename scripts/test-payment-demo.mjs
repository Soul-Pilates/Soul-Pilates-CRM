// Run against the isolated Docker simulator only. Uses one available demo class.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { setTimeout as delay } from "node:timers/promises";
const origin = "http://localhost:5081";
const password = readFileSync(new URL("../payos.mock.env", import.meta.url), "utf8")
  .match(/^AdminSeed__Password=(.+)$/m)[1];
let token;
async function api(path, data) {
  const res = await fetch(origin + "/api/" + path, {
    method: data ? "POST" : "GET", redirect: "error",
    headers: { "Content-Type": "application/json", ...(token && {Authorization: "Bearer " + token}) },
    body: JSON.stringify(data)
  });
  assert.ok(res.ok, path + " returned " + res.status);
  return res.json();
}
assert.equal((await fetch(origin + "/simulation/nonexistent")).status, 404);
token = (await api("customer/login", {email:"guest@studio.test",password})).token;
assert.ok(token);
const bookings = () => api("customer/my-bookings");
const used = new Set((await bookings()).map(x=>x.calendarSessionId));
const from = Date.now(), to = from + 8 * 86400000;
const dates = new URLSearchParams({start:new Date(from).toISOString(), end:new Date(to).toISOString()});
const sessions = await api("booking/schedule?" + dates);
const session = sessions.filter(x => x.className === "Demo Pilates" && !used.has(x.id))
  .sort((a,b)=>b.startTime.localeCompare(a.startTime))[0];
assert.ok(session, "No unused simulation session");
const {attendanceId} = await api("booking/reserve", {
  sessionId: session.id, name:"Demo Guest", phone:"0900000001", quantity:1
});
async function check(link, action, expected, amount) {
  assert.equal(link.amount, amount);
  const url = new URL(link.checkoutUrl);
  assert.equal(url.origin, origin);
  assert.match(url.pathname, /^\/simulation\/[a-f0-9]{32}$/);
  const submit = () => fetch(url,{method:"POST",headers:{Origin:origin},
    body:new URLSearchParams({action}),redirect:"manual"});
  const response = await submit();
  assert.equal(response.status,302);
  const result = new URL(response.headers.get("location"));
  assert.equal(result.origin, "http://localhost:4322");
  assert.equal((await submit()).status,409);
  for(let i=0;i<45;i++){
    const state = await api("payment/payos/status?" + new URLSearchParams({
      orderCode:link.orderCode,linkId:result.searchParams.get("id")
    }));
    if(state.status === expected){console.log(action, expected, amount); return;}
    await delay(1000);
  }
  assert.fail("Timed out waiting for " + expected);
}
const start = async () => (await api("payment/create-intent",{attendanceId,paymentMethod:"PAYOS_DEPOSIT"})).link;
await check(await start(),"fail","CANCELLED",300000);
await check(await start(),"expire","EXPIRED",300000);
await check(await start(),"repeat","PAID",300000);
const booking = async () => (await bookings()).find(x=>x.id===attendanceId);
assert.equal((await booking()).amountDueAtStudio,700000);
const qr = () => api("payment/payos/balance",{attendanceId,method:"QR",expected:700000});
const [first,second] = await Promise.all([qr(),qr()]);
assert.equal(first.orderCode,second.orderCode);
await check(first,"poll","PAID",700000);
const final = await booking();
assert.equal(final.amountDueAtStudio,0);
assert.equal(final.amountPaid,1000000);
assert.equal(final.status,"BOOKED");
console.log("OK: one booking, fully paid");
