// Licenses in D1. See schema.sql.

export function lookupEmail(email) {
  return email.trim().toLowerCase();
}

export function d1Store(db) {
  return {
    get: (id) => db.prepare("SELECT * FROM licenses WHERE id = ?").bind(id).first(),

    insert: (license) =>
      db
        .prepare("INSERT OR IGNORE INTO licenses (id, email, email_lookup, key, created_at) VALUES (?, ?, ?, ?, ?)")
        .bind(license.id, license.email, lookupEmail(license.email), license.key, license.created_at)
        .run(),

    markEmailed: (id, at) => db.prepare("UPDATE licenses SET emailed_at = ? WHERE id = ?").bind(at, id).run(),

    setRevoked: (id, at) => db.prepare("UPDATE licenses SET revoked_at = ? WHERE id = ?").bind(at, id).run(),

    activeFor: async (email) =>
      (
        await db
          .prepare("SELECT * FROM licenses WHERE email_lookup = ? AND revoked_at IS NULL ORDER BY created_at")
          .bind(lookupEmail(email))
          .all()
      ).results,

    recoveriesSince: async (email, since) =>
      (
        await db
          .prepare("SELECT COUNT(*) AS n FROM recoveries WHERE email_lookup = ? AND at >= ?")
          .bind(lookupEmail(email), since)
          .first()
      ).n,

    // Requests only matter for the hourly limit, so older ones are deleted rather than kept.
    forgetRecoveriesBefore: (at) => db.prepare("DELETE FROM recoveries WHERE at < ?").bind(at).run(),

    addRecovery: (email, at) =>
      db.prepare("INSERT INTO recoveries (email_lookup, at) VALUES (?, ?)").bind(lookupEmail(email), at).run(),
  };
}
