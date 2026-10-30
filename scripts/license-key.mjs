// Makes Tidy Pro license keys, the same way the purchase webhook does.
//
//   node scripts/license-key.mjs keypair <private.pem>
//       Writes a new signing key and prints the public key to paste into LicenseVerifier.cs.
//   node scripts/license-key.mjs sign <private.pem> <email> [--major 1] [--id manual-...] [--date 2026-10-26]
//       Prints a key, for testing, replacements and giveaways.
//
// A key is TIDY1.<payload>.<signature>: the payload is base64url JSON, and the signature is
// ECDSA P-256 with SHA-256 over "TIDY1.<payload>", as the 64 raw bytes r || s, base64url.
// Tidy checks it offline with the public key built into the app. Keep the private key out of
// the repo: it lives in the webhook's secrets and the owner's password manager.

import { generateKeyPairSync, createPrivateKey, sign, randomUUID } from "node:crypto";
import { readFileSync, writeFileSync, existsSync } from "node:fs";

const [command, keyFile, ...rest] = process.argv.slice(2);

if (command === "keypair" && keyFile) {
  if (existsSync(keyFile)) fail(`${keyFile} already exists.`);
  const { publicKey, privateKey } = generateKeyPairSync("ec", { namedCurve: "P-256" });
  writeFileSync(keyFile, privateKey.export({ type: "pkcs8", format: "pem" }), { mode: 0o600 });
  console.log(publicKey.export({ type: "spki", format: "der" }).toString("base64"));
} else if (command === "sign" && keyFile && rest[0]) {
  const email = rest[0];
  const options = { major: "1", id: `manual-${randomUUID()}`, date: new Date().toISOString().slice(0, 10) };
  for (let i = 1; i < rest.length; i += 2) {
    const name = rest[i].replace(/^--/, "");
    if (!(name in options) || rest[i + 1] === undefined) fail(`Unknown option ${rest[i]}.`);
    options[name] = rest[i + 1];
  }
  const payload = { id: options.id, email, edition: "pro", major: Number(options.major), date: options.date };
  console.log(signKey(createPrivateKey(readFileSync(keyFile)), payload));
} else {
  fail("Usage: node scripts/license-key.mjs keypair <private.pem> | sign <private.pem> <email> [--major 1] [--id ...] [--date yyyy-mm-dd]");
}

function signKey(privateKey, payload) {
  const signed = `TIDY1.${Buffer.from(JSON.stringify(payload)).toString("base64url")}`;
  const signature = sign("sha256", Buffer.from(signed), { key: privateKey, dsaEncoding: "ieee-p1363" });
  return `${signed}.${signature.toString("base64url")}`;
}

function fail(message) {
  console.error(message);
  process.exit(1);
}
