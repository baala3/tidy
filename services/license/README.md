# Tidy license server

A Cloudflare Worker that turns Paddle purchases into Tidy Pro license keys.
It has no dependencies, and the app never calls it: keys are checked offline.

- `POST /paddle` is Paddle's webhook.
  A completed Tidy Pro transaction gets one key (signed like `scripts/license-key.mjs`), stored in D1 and emailed through Resend.
  Paddle retries until it gets a 2xx, and a retry never makes a second key or a second email.
  A full refund or a chargeback revokes the key; a reversed chargeback restores it.
- `POST /recover` with `{"email": "..."}` emails that address its active keys again.
  It answers the same whether or not the address bought Pro, and sends at most three emails an hour per address.
  The website's license recovery page calls it, so `SITE_ORIGIN` must be the site's origin.

Revoking only stops recovery and future keys.
A refunded key keeps working offline, which is an accepted trade-off of keeping Tidy free of network checks.

## Price and trial

Tidy Pro is $2, paid once, and the key works for good.
The app gives every new copy a week of Pro on its own, so Paddle has no trial and no subscription.
The Paddle price must match `LicenseState.Price` in the app.

## Setup

`bash services/license/setup-wizard.sh` walks through all of this for Paddle's sandbox: it opens each page, says what to click, keeps what you paste in `~/.config/tidy/license-setup.env`, and runs the wrangler commands.
The steps below are what it does.

1. Paddle (sandbox first): create the Tidy Pro product and a one-time $2 price, and note the product ID (`pro_...`).
   Create an API key with read access to customers.
   Add a notification destination for `https://<worker>/paddle` with the events `transaction.completed`, `adjustment.created` and `adjustment.updated`, and note its secret key.
2. Resend: verify a sending domain (a subdomain such as `mail.example.com` keeps it apart from the main domain's mail), and create an API key.
3. Cloudflare:

   ```sh
   cd services/license
   npx wrangler@4 login
   npx wrangler@4 d1 create tidy-licenses          # put the database_id in wrangler.toml
   npx wrangler@4 d1 execute tidy-licenses --remote --file=schema.sql
   npx wrangler@4 secret put PADDLE_WEBHOOK_SECRET
   npx wrangler@4 secret put PADDLE_API_KEY
   npx wrangler@4 secret put RESEND_API_KEY
   npx wrangler@4 secret put LICENSE_SIGNING_KEY < ~/.config/tidy/license-signing-key.pem
   ```

   Fill in `PADDLE_PRODUCT_ID` and `MAIL_FROM` in `wrangler.toml`, then `npm run deploy`.
4. Make a test purchase in the sandbox, paste the emailed key into Tidy, then refund it and check `revoked_at`:

   ```sh
   npx wrangler@4 d1 execute tidy-licenses --remote --command "SELECT id, email, emailed_at, revoked_at FROM licenses"
   ```

5. Website: in the source repo's Actions variables, set `PADDLE_ENVIRONMENT`, `PADDLE_CLIENT_TOKEN` (a client-side token from Paddle > Developer tools > Authentication), `PADDLE_PRICE_ID` (the `pri_...` price) and `LICENSE_SERVER_URL` (this Worker's URL), then rerun the Website workflow.
   Until they are set, the Buy button says Pro goes on sale soon and the lost key form points to email.
   Paddle also needs the site's domain approved for checkout.
6. For launch, once Paddle approves the live account, run `bash services/license/setup-wizard.sh --live`.
   It recreates the product, price, tokens and webhook in the live dashboard, switches `PADDLE_ENVIRONMENT` to `production` here and in the website's variables, and turns the Buy button on.

The sandbox Worker signs keys with the real signing key, so a sandbox checkout mints a working key.
Keep the website's `PADDLE_CLIENT_TOKEN` and `PADDLE_PRICE_ID` variables unset while the Worker is in sandbox mode, so the public Buy button stays off.

## Tests

`npm test` runs the Worker against an in-memory store with Paddle and Resend faked.
`tests/Tidy.Core.Tests/LicenseTests.cs` checks that the app accepts a key this code signed.
