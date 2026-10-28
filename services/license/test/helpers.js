// The same throwaway key pair as tests/Tidy.Core.Tests/LicenseTests.cs; Tidy's real signing key is never in the repo.
export const TEST_PRIVATE_KEY = `-----BEGIN PRIVATE KEY-----
MIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQgwKK17rWlOmAs7xPG
ZD+2bw+vzfX9muj4yU/MQ0/dkzqhRANCAARfIwS9Z/vSzW8odwlEcDitLEGMLu3I
bdjxOGIbDVDvPP8xYeMgWXF5gcvGRjv+rDA1+qAXNkt++bjjNYzf2GMZ
-----END PRIVATE KEY-----`;

export const TEST_PUBLIC_KEY =
  "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEXyMEvWf70s1vKHcJRHA4rSxBjC7tyG3Y8ThiGw1Q7zz/MWHjIFlxeYHLxkY7/qwwNfqgFzZLfvm44zWM39hjGQ==";

export async function paddleSignature(body, secret, ts) {
  const key = await crypto.subtle.importKey("raw", new TextEncoder().encode(secret), { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const mac = new Uint8Array(await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(`${ts}:${body}`)));
  return `ts=${ts};h1=${[...mac].map((b) => b.toString(16).padStart(2, "0")).join("")}`;
}
