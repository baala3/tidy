// Paddle Billing: webhook signatures, and the API calls the webhook needs.
// https://developer.paddle.com/webhooks/signature-verification

const encoder = new TextEncoder();

// Paddle's SDKs allow five seconds; a minute still stops replays without failing a slow delivery.
const TOLERANCE_SECONDS = 60;

/**
 * Checks the Paddle-Signature header ("ts=...;h1=...") against the raw body. More than one h1
 * appears while the secret is being rotated, and any match is enough.
 */
export async function verifySignature(header, rawBody, secret, nowSeconds = Date.now() / 1000) {
  if (!header) return false;
  let ts = null;
  const signatures = [];
  for (const part of header.split(";")) {
    const [name, value] = part.split("=", 2);
    if (name === "ts") ts = value;
    else if (name === "h1" && value) signatures.push(value);
  }
  if (!ts || !/^\d+$/.test(ts) || signatures.length === 0) return false;
  if (Math.abs(nowSeconds - Number(ts)) > TOLERANCE_SECONDS) return false;

  const key = await crypto.subtle.importKey("raw", encoder.encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const mac = new Uint8Array(await crypto.subtle.sign("HMAC", key, encoder.encode(`${ts}:${rawBody}`)));
  const expected = [...mac].map((b) => b.toString(16).padStart(2, "0")).join("");
  return signatures.some((signature) => constantTimeEqual(signature, expected));
}

function constantTimeEqual(a, b) {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  return diff === 0;
}

/** True for a transaction that bought Tidy Pro, as opposed to anything else sold on the account. */
export function buysPro(transaction, productId) {
  return transaction.items?.some((item) => item.price?.product_id === productId) ?? false;
}

/**
 * What an adjustment means for the key: "revoke" for a full refund or a chargeback, "restore"
 * when a chargeback is reversed, or null for anything that leaves the key alone.
 */
export function keyChange(adjustment) {
  if (adjustment.status !== "approved") return null;
  if (adjustment.action === "refund" && isFullRefund(adjustment)) return "revoke";
  if (adjustment.action === "chargeback") return "revoke";
  if (adjustment.action === "chargeback_reverse") return "restore";
  return null;
}

/**
 * A refund from the dashboard's item view is "partial" overall even when it refunds every item
 * in full, and a Tidy Pro transaction has the one item. Refunding only part of an item, such as
 * the tax, leaves the key alone.
 */
function isFullRefund(adjustment) {
  if (adjustment.type === "full") return true;
  const items = adjustment.items ?? [];
  return items.length > 0 && items.every((item) => item.type === "full");
}

/** The buyer's email. Transaction webhooks carry only the customer ID. */
export async function customerEmail(env, customerId, fetcher = fetch) {
  const base = env.PADDLE_ENVIRONMENT === "production" ? "https://api.paddle.com" : "https://sandbox-api.paddle.com";
  const response = await fetcher(`${base}/customers/${encodeURIComponent(customerId)}`, {
    headers: { Authorization: `Bearer ${env.PADDLE_API_KEY}` },
  });
  if (!response.ok) throw new Error(`Paddle customers API answered ${response.status}`);
  const { data } = await response.json();
  if (!data?.email) throw new Error(`Paddle customer ${customerId} has no email`);
  return data.email;
}
