import { test } from "node:test";
import assert from "node:assert/strict";
import { createPublicKey, verify } from "node:crypto";
import { importSigningKey, signKey } from "../src/key.js";
import { TEST_PRIVATE_KEY, TEST_PUBLIC_KEY } from "./helpers.js";

test("signs keys in the format the app checks", async () => {
  const key = await signKey(await importSigningKey(TEST_PRIVATE_KEY), {
    id: "txn_01", email: "buyer@example.com", major: 1, date: "2026-10-28",
  });

  const [prefix, payload, signature] = key.split(".");
  assert.equal(prefix, "TIDY1");
  assert.deepEqual(JSON.parse(Buffer.from(payload, "base64url")), {
    id: "txn_01", email: "buyer@example.com", edition: "pro", major: 1, date: "2026-10-28",
  });
  // Raw r || s, as LicenseVerifier and scripts/license-key.mjs use.
  assert.equal(Buffer.from(signature, "base64url").length, 64);
  const publicKey = createPublicKey({ key: Buffer.from(TEST_PUBLIC_KEY, "base64"), format: "der", type: "spki" });
  assert.ok(verify("sha256", Buffer.from(`TIDY1.${payload}`), { key: publicKey, dsaEncoding: "ieee-p1363" }, Buffer.from(signature, "base64url")));
});
