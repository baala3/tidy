// Signs Tidy Pro license keys with WebCrypto, byte for byte the way scripts/license-key.mjs does.
//
// A key is TIDY1.<payload>.<signature>: the payload is base64url JSON, and the signature is
// ECDSA P-256 with SHA-256 over "TIDY1.<payload>", as the 64 raw bytes r || s, base64url.
// WebCrypto already returns ECDSA signatures as r || s, so no conversion is needed.

const encoder = new TextEncoder();

/** Imports a PKCS#8 PEM private key, as `license-key.mjs keypair` writes it. */
export async function importSigningKey(pem) {
  const body = pem.replace(/-----(BEGIN|END) PRIVATE KEY-----/g, "").replace(/\s+/g, "");
  const der = Uint8Array.from(atob(body), (c) => c.charCodeAt(0));
  return crypto.subtle.importKey("pkcs8", der, { name: "ECDSA", namedCurve: "P-256" }, false, ["sign"]);
}

/** Makes a key for one purchase. `date` is yyyy-mm-dd. */
export async function signKey(privateKey, { id, email, major, date }) {
  const payload = { id, email, edition: "pro", major, date };
  const signed = `TIDY1.${base64url(encoder.encode(JSON.stringify(payload)))}`;
  const signature = await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, privateKey, encoder.encode(signed));
  return `${signed}.${base64url(new Uint8Array(signature))}`;
}

function base64url(bytes) {
  let binary = "";
  for (const b of bytes) binary += String.fromCharCode(b);
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}
