// Helpers partagés des endpoints de licence (activation + téléchargement Premium).
// Normalisation CANONIQUE de la clé — à utiliser partout où un hash est produit
// ou vérifié (webhooks d'achat inclus) : trim, majuscules, sans espaces internes.
// La clé en clair n'est jamais stockée : seul key_hash (SHA-256 hex) l'est.
import { createHash } from 'node:crypto';
import { Pool } from 'pg';

export function normalizeLicenseKey(raw) {
  return String(raw ?? '').trim().toUpperCase().replace(/\s+/g, '');
}

export function hashLicenseKey(raw) {
  return createHash('sha256').update(normalizeLicenseKey(raw), 'utf8').digest('hex');
}

let pool = null;

// Pool Postgres singleton (une instance par fonction serverless réutilisée).
export function getLicensePool() {
  if (!pool) {
    const url = process.env.DATABASE_URL ?? '';
    pool = new Pool({
      connectionString: url,
      max: 1,
      // Bases distantes (Neon/Supabase) : TLS ; désactivé uniquement en dev local.
      ssl:
        url.includes('sslmode=disable') || url.includes('localhost')
          ? false
          : { rejectUnauthorized: false },
    });
  }
  return pool;
}

export async function findLicense(email, keyHash) {
  const { rows } = await getLicensePool().query(
    'select id, status, expires_at from licenses where key_hash = $1 and lower(email) = lower($2) limit 1',
    [keyHash, email],
  );
  return rows[0] ?? null;
}

export function isLicenseActive(row) {
  if (!row || row.status !== 'active') return false;
  if (row.expires_at && new Date(row.expires_at).getTime() <= Date.now()) return false;
  return true;
}
