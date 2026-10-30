// Key emails, sent through Resend's HTTP API. https://resend.com/docs/api-reference/emails/send-email

/** The purchase email, or the same keys again for license recovery. */
export function keyEmail(keys, { recovery = false } = {}) {
  const plural = keys.length > 1;
  const subject = recovery ? `Your Tidy Pro license ${plural ? "keys" : "key"}` : "Your Tidy Pro license key";
  const intro = recovery
    ? `Here ${plural ? "are the keys" : "is the key"} for the Tidy Pro ${plural ? "licenses" : "license"} bought with this email.`
    : "Thank you for buying Tidy Pro.";
  const steps = "To unlock Pro, open Tidy, go to Settings, paste the key into the Tidy Pro section and click Unlock Pro. Tidy checks the key on your PC, without going online, and it works on every PC you use.";
  const outro = "Keep this email: if you ever need the key again, you can also get it at the license recovery page on Tidy's website.";

  const text = [intro, "", steps, "", ...keys.map((k) => k.key), "", outro].join("\n");
  const html = [
    `<p>${escape(intro)}</p>`,
    `<p>${escape(steps)}</p>`,
    ...keys.map((k) => `<pre style="white-space:pre-wrap;word-break:break-all;font-size:13px;padding:12px;background:#f4f2ef;border-radius:8px">${escape(k.key)}</pre>`),
    `<p>${escape(outro)}</p>`,
  ].join("\n");
  return { subject, text, html };
}

/**
 * Sends one email. `idempotencyKey` makes a retried webhook send it once, not twice; Resend
 * remembers it for 24 hours.
 */
export async function send(env, to, { subject, text, html }, idempotencyKey, fetcher = fetch) {
  const headers = { Authorization: `Bearer ${env.RESEND_API_KEY}`, "Content-Type": "application/json" };
  if (idempotencyKey) headers["Idempotency-Key"] = idempotencyKey;
  const response = await fetcher("https://api.resend.com/emails", {
    method: "POST",
    headers,
    body: JSON.stringify({ from: env.MAIL_FROM, to: [to], subject, text, html }),
  });
  if (!response.ok) throw new Error(`Resend answered ${response.status}: ${await response.text()}`);
}

function escape(s) {
  return s.replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;");
}
