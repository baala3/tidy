import { test } from "node:test";
import assert from "node:assert/strict";
import { buysPro, keyChange, verifySignature } from "../src/paddle.js";
import { paddleSignature } from "./helpers.js";

const body = '{"event_type":"transaction.completed"}';

test("accepts Paddle's signature and rejects anything else", async () => {
  const header = await paddleSignature(body, "secret", 1000);
  assert.equal(await verifySignature(header, body, "secret", 1010), true);
  assert.equal(await verifySignature(header, body, "other secret", 1010), false);
  assert.equal(await verifySignature(header, body + " ", "secret", 1010), false);
  assert.equal(await verifySignature(header, body, "secret", 1100), false, "too old: a replay");
  assert.equal(await verifySignature(null, body, "secret", 1000), false);
  assert.equal(await verifySignature("ts=1000", body, "secret", 1000), false);
});

test("any h1 matches while the secret is rotated", async () => {
  const header = await paddleSignature(body, "new secret", 1000);
  const rotating = `ts=1000;h1=${"0".repeat(64)};${header.split(";")[1]}`;
  assert.equal(await verifySignature(rotating, body, "new secret", 1000), true);
});

test("only Tidy Pro's product counts as a purchase", () => {
  assert.equal(buysPro({ items: [{ price: { product_id: "pro_tidy" } }] }, "pro_tidy"), true);
  assert.equal(buysPro({ items: [{ price: { product_id: "pro_other" } }] }, "pro_tidy"), false);
  assert.equal(buysPro({}, "pro_tidy"), false);
});

test("full refunds and chargebacks revoke; a reversed chargeback restores", () => {
  assert.equal(keyChange({ action: "refund", type: "full", status: "approved" }), "revoke");
  assert.equal(keyChange({ action: "refund", type: "partial", status: "approved" }), null);
  assert.equal(keyChange({ action: "refund", type: "full", status: "pending_approval" }), null);
  assert.equal(keyChange({ action: "chargeback", type: "full", status: "approved" }), "revoke");
  assert.equal(keyChange({ action: "chargeback_warning", type: "full", status: "approved" }), null);
  assert.equal(keyChange({ action: "chargeback_reverse", type: "full", status: "approved" }), "restore");
  assert.equal(keyChange({ action: "credit", type: "full", status: "approved" }), null);
});
