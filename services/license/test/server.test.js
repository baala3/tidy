import { test } from "node:test";
import assert from "node:assert/strict";
import { handle } from "../src/index.js";
import { lookupEmail } from "../src/store.js";
import { TEST_PRIVATE_KEY, paddleSignature } from "./helpers.js";

const env = {
  PADDLE_WEBHOOK_SECRET: "whsec",
  PADDLE_API_KEY: "pdl_key",
  PADDLE_PRODUCT_ID: "pro_tidy",
  PADDLE_ENVIRONMENT: "sandbox",
  LICENSE_SIGNING_KEY: TEST_PRIVATE_KEY,
  KEY_MAJOR: "1",
  RESEND_API_KEY: "re_key",
  MAIL_FROM: "Tidy <keys@example.com>",
  SITE_ORIGIN: "https://example.com",
};

const NOW = new Date("2026-10-28T12:00:00Z");

/** The worker with an in-memory D1, a fake Paddle and a fake Resend. */
function server({ mailFails = 0 } = {}) {
  const licenses = new Map();
  let recoveries = [];
  let now = NOW;
  const sent = [];
  let failures = mailFails;
  const store = {
    get: async (id) => (licenses.has(id) ? { ...licenses.get(id) } : null),
    insert: async (l) => {
      if (!licenses.has(l.id)) licenses.set(l.id, { ...l, emailed_at: null, revoked_at: null });
    },
    markEmailed: async (id, at) => void (licenses.get(id).emailed_at = at),
    setRevoked: async (id, at) => {
      if (licenses.has(id)) licenses.get(id).revoked_at = at;
    },
    activeFor: async (email) => [...licenses.values()].filter((l) => lookupEmail(l.email) === lookupEmail(email) && !l.revoked_at),
    recoveriesSince: async (email, since) => recoveries.filter((r) => r.email === lookupEmail(email) && r.at >= since).length,
    forgetRecoveriesBefore: async (at) => void (recoveries = recoveries.filter((r) => r.at >= at)),
    addRecovery: async (email, at) => void recoveries.push({ email: lookupEmail(email), at }),
  };
  const fetcher = async (url, init) => {
    if (url === "https://sandbox-api.paddle.com/customers/ctm_1") {
      assert.equal(init.headers.Authorization, "Bearer pdl_key");
      return Response.json({ data: { id: "ctm_1", email: "Buyer@Example.com" } });
    }
    if (url === "https://api.resend.com/emails") {
      if (failures-- > 0) return new Response("down", { status: 503 });
      sent.push({ ...JSON.parse(init.body), idempotencyKey: init.headers["Idempotency-Key"] });
      return Response.json({ id: "email_1" });
    }
    throw new Error(`Unexpected fetch ${url}`);
  };
  const call = (request) => handle(request, env, { store, fetch: fetcher, now: () => now });
  const advance = (ms) => void (now = new Date(now.getTime() + ms));
  return { licenses, sent, call, advance, recoveries: () => recoveries };
}

async function webhook(event, secret = env.PADDLE_WEBHOOK_SECRET) {
  const body = JSON.stringify(event);
  return new Request("https://license.example.com/paddle", {
    method: "POST",
    headers: { "Paddle-Signature": await paddleSignature(body, secret, Math.floor(NOW.getTime() / 1000)) },
    body,
  });
}

const purchase = {
  event_type: "transaction.completed",
  data: { id: "txn_1", customer_id: "ctm_1", billed_at: "2026-10-28T11:59:00Z", items: [{ price: { product_id: "pro_tidy" } }] },
};

const recovery = (email) =>
  new Request("https://license.example.com/recover", { method: "POST", body: JSON.stringify({ email }), headers: { "Content-Type": "application/json" } });

test("a purchase signs one key and emails it once, however often Paddle retries", async () => {
  const s = server();
  assert.equal((await s.call(await webhook(purchase))).status, 200);
  assert.equal((await s.call(await webhook(purchase))).status, 200);

  assert.equal(s.licenses.size, 1);
  const license = s.licenses.get("txn_1");
  const payload = JSON.parse(Buffer.from(license.key.split(".")[1], "base64url"));
  assert.deepEqual(payload, { id: "txn_1", email: "Buyer@Example.com", edition: "pro", major: 1, date: "2026-10-28" });
  assert.equal(s.sent.length, 1);
  assert.deepEqual(s.sent[0].to, ["Buyer@Example.com"]);
  assert.equal(s.sent[0].idempotencyKey, "purchase-txn_1");
  assert.ok(s.sent[0].text.includes(license.key));
});

test("if the email fails, Paddle's retry sends the same key", async () => {
  const s = server({ mailFails: 1 });
  assert.equal((await s.call(await webhook(purchase))).status, 500);
  const key = s.licenses.get("txn_1").key;
  assert.equal(s.licenses.get("txn_1").emailed_at, null);

  assert.equal((await s.call(await webhook(purchase))).status, 200);
  assert.equal(s.sent.length, 1);
  assert.ok(s.sent[0].text.includes(key));
});

test("other products and other events are acknowledged and ignored", async () => {
  const s = server();
  const other = structuredClone(purchase);
  other.data.items[0].price.product_id = "pro_other";
  assert.equal((await s.call(await webhook(other))).status, 200);
  assert.equal((await s.call(await webhook({ event_type: "customer.created", data: { id: "ctm_1" } }))).status, 200);
  assert.equal(s.licenses.size, 0);
  assert.equal(s.sent.length, 0);
});

test("an unsigned or wrongly signed webhook changes nothing", async () => {
  const s = server();
  assert.equal((await s.call(await webhook(purchase, "wrong"))).status, 401);
  assert.equal(s.licenses.size, 0);
});

test("a full refund revokes the key, so recovery no longer sends it", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  const refund = { event_type: "adjustment.updated", data: { id: "adj_1", action: "refund", type: "full", status: "approved", transaction_id: "txn_1" } };
  assert.equal((await s.call(await webhook(refund))).status, 200);
  assert.equal(s.licenses.get("txn_1").revoked_at, NOW.toISOString());

  assert.equal((await s.call(recovery("buyer@example.com"))).status, 200);
  assert.equal(s.sent.length, 1, "only the purchase email");
});

test("a dashboard refund of the whole item revokes the key, though Paddle calls it partial", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  // Shape copied from a real sandbox refund made from the transaction page.
  const itemRefund = {
    event_type: "adjustment.updated",
    data: {
      id: "adj_2", action: "refund", type: "partial", status: "approved", transaction_id: "txn_1",
      items: [{ id: "adjitm_1", type: "full", amount: "200", item_id: "txnitm_1" }],
    },
  };
  assert.equal((await s.call(await webhook(itemRefund))).status, 200);
  assert.ok(s.licenses.get("txn_1").revoked_at);
});

test("refunding only part of the item, say the tax, keeps the key", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  const taxOnly = {
    event_type: "adjustment.updated",
    data: {
      id: "adj_3", action: "refund", type: "partial", status: "approved", transaction_id: "txn_1",
      items: [{ id: "adjitm_2", type: "tax", amount: "31", item_id: "txnitm_1" }],
    },
  };
  await s.call(await webhook(taxOnly));
  assert.equal(s.licenses.get("txn_1").revoked_at, null);
});

test("recovery emails every active key for the address, ignoring case", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  const response = await s.call(recovery("  BUYER@example.com "));
  assert.equal(response.status, 200);
  assert.equal(response.headers.get("Access-Control-Allow-Origin"), "https://example.com");
  assert.equal(s.sent.length, 2);
  assert.match(s.sent[1].subject, /license key/);
  assert.ok(s.sent[1].text.includes(s.licenses.get("txn_1").key));
});

test("recovery answers the same for an address that never bought Pro", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  const known = await (await s.call(recovery("buyer@example.com"))).json();
  const unknown = await (await s.call(recovery("nobody@example.com"))).json();
  assert.deepEqual(unknown, known);
  assert.equal(s.sent.length, 2);
});

test("recovery sends at most three emails an hour to one address", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  for (let i = 0; i < 5; i++) assert.equal((await s.call(recovery("buyer@example.com"))).status, 200);
  assert.equal(s.sent.length, 1 + 3);
});

test("recovery keeps no request older than an hour, and an hour later sends again", async () => {
  const s = server();
  await s.call(await webhook(purchase));
  for (let i = 0; i < 3; i++) await s.call(recovery("buyer@example.com"));
  s.advance(3600_000 + 1);
  await s.call(recovery("buyer@example.com"));
  assert.equal(s.recoveries().length, 1);
  assert.equal(s.sent.length, 1 + 4);
});

test("recovery rejects what isn't an email address", async () => {
  const s = server();
  assert.equal((await s.call(recovery("not an email"))).status, 400);
  const notJson = new Request("https://license.example.com/recover", { method: "POST", body: "email=x" });
  assert.equal((await s.call(notJson)).status, 400);
});
