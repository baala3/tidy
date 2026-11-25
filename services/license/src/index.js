// Tidy's license server, a Cloudflare Worker.
//
//   POST /paddle   Paddle's webhook: a purchase signs a key, stores it and emails it; a full refund
//                  or a chargeback revokes it.
//   POST /recover  {"email": "..."}: emails that address its keys again, from the website.
//
// Keys are checked offline in the app, so revoking one only stops recovery and keys for later
// major versions. Nothing here is ever called by the app itself.

import { importSigningKey, signKey } from "./key.js";
import { buysPro, customerEmail, keyChange, verifySignature } from "./paddle.js";
import { keyEmail, send } from "./mail.js";
import { d1Store } from "./store.js";

const RECOVERIES_PER_HOUR = 3;

export default {
  fetch: (request, env) => handle(request, env, { store: d1Store(env.DB), fetch, now: () => new Date() }),
};

export async function handle(request, env, deps) {
  const { pathname } = new URL(request.url);
  if (pathname === "/paddle" && request.method === "POST") return paddleWebhook(request, env, deps);
  if (pathname === "/recover") {
    if (request.method === "OPTIONS") return new Response(null, { status: 204, headers: cors(env) });
    if (request.method === "POST") return recover(request, env, deps);
  }
  return new Response("Not found", { status: 404 });
}

async function paddleWebhook(request, env, deps) {
  const body = await request.text();
  const valid = await verifySignature(request.headers.get("Paddle-Signature"), body, env.PADDLE_WEBHOOK_SECRET, deps.now().getTime() / 1000);
  if (!valid) return new Response("Bad signature", { status: 401 });

  const event = JSON.parse(body);
  try {
    if (event.event_type === "transaction.completed") await purchased(event.data, env, deps);
    else if (event.event_type === "adjustment.created" || event.event_type === "adjustment.updated") await adjusted(event.data, deps);
  } catch (error) {
    // Paddle retries anything but a 2xx, and each step below is safe to repeat.
    console.error(`${event.event_type} ${event.data?.id}: ${error.message}`);
    return new Response("Failed, retry", { status: 500 });
  }
  return new Response("OK");
}

async function purchased(transaction, env, deps) {
  if (!buysPro(transaction, env.PADDLE_PRODUCT_ID)) return;
  let license = await deps.store.get(transaction.id);
  if (!license) {
    const email = await customerEmail(env, transaction.customer_id, deps.fetch);
    const signingKey = await importSigningKey(env.LICENSE_SIGNING_KEY);
    const date = (transaction.billed_at ?? deps.now().toISOString()).slice(0, 10);
    const key = await signKey(signingKey, { id: transaction.id, email, major: Number(env.KEY_MAJOR), date });
    license = { id: transaction.id, email, key, created_at: deps.now().toISOString() };
    await deps.store.insert(license);
    // A concurrent retry may have inserted first; send what's stored, so there is only ever one key.
    license = await deps.store.get(transaction.id);
  }
  if (license.emailed_at) return;
  await send(env, license.email, keyEmail([license]), `purchase-${license.id}`, deps.fetch);
  await deps.store.markEmailed(license.id, deps.now().toISOString());
}

async function adjusted(adjustment, deps) {
  const change = keyChange(adjustment);
  if (!change) return;
  await deps.store.setRevoked(adjustment.transaction_id, change === "revoke" ? deps.now().toISOString() : null);
}

async function recover(request, env, deps) {
  const headers = { ...cors(env), "Content-Type": "application/json" };
  let email;
  try {
    ({ email } = await request.json());
  } catch {
    return new Response(JSON.stringify({ error: "Send JSON with an email." }), { status: 400, headers });
  }
  if (typeof email !== "string" || !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email.trim()) || email.length > 254) {
    return new Response(JSON.stringify({ error: "That doesn't look like an email address." }), { status: 400, headers });
  }

  // The answer is the same whether or not the address bought Pro, so nobody can probe for buyers.
  const now = deps.now();
  const hourAgo = new Date(now.getTime() - 3600_000).toISOString();
  await deps.store.forgetRecoveriesBefore(hourAgo);
  if ((await deps.store.recoveriesSince(email, hourAgo)) < RECOVERIES_PER_HOUR) {
    await deps.store.addRecovery(email, now.toISOString());
    const licenses = await deps.store.activeFor(email);
    if (licenses.length > 0) {
      try {
        await send(env, licenses[0].email, keyEmail(licenses, { recovery: true }), null, deps.fetch);
      } catch (error) {
        console.error(`recovery: ${error.message}`);
        return new Response(JSON.stringify({ error: "Tidy couldn't send the email. Try again in a few minutes." }), { status: 502, headers });
      }
    }
  }
  return new Response(JSON.stringify({ ok: true }), { headers });
}

function cors(env) {
  return {
    "Access-Control-Allow-Origin": env.SITE_ORIGIN,
    "Access-Control-Allow-Methods": "POST, OPTIONS",
    "Access-Control-Allow-Headers": "Content-Type",
    Vary: "Origin",
  };
}
