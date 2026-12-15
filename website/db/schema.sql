-- Schéma Postgres prévu pour les licences Premium (Neon / Supabase / Vercel Postgres).
-- La clé de licence en clair n'est JAMAIS stockée : seul son hash SHA-256 l'est.
-- La clé en clair n'est visible qu'au moment de l'achat (e-mail / portail client).

create extension if not exists pgcrypto;

create table if not exists products (
  id text primary key,
  slug text not null unique,
  name text not null,
  provider text not null,               -- 'stripe' | 'lemonsqueezy' | 'manual'
  provider_product_id text,
  created_at timestamptz not null default now()
);

create table if not exists licenses (
  id uuid primary key default gen_random_uuid(),
  product_id text not null references products(id),
  email text not null,
  key_hash text not null unique,        -- SHA-256 hex de la clé normalisée
  status text not null default 'active'
    check (status in ('active', 'disabled', 'refunded', 'expired')),
  max_activations int not null default 2,
  expires_at timestamptz,               -- null = perpétuelle
  provider text not null,
  provider_order_id text unique,
  created_at timestamptz not null default now(),
  updated_at timestamptz not null default now()
);

create index if not exists licenses_email_idx on licenses (lower(email));

create table if not exists activations (
  id uuid primary key default gen_random_uuid(),
  license_id uuid not null references licenses(id) on delete cascade,
  machine_id text not null,
  app_version text,
  first_seen_at timestamptz not null default now(),
  last_seen_at timestamptz not null default now(),
  unique (license_id, machine_id)
);

create table if not exists purchases (
  id uuid primary key default gen_random_uuid(),
  provider text not null,               -- 'stripe' | 'lemonsqueezy'
  provider_event_id text not null unique,
  provider_payment_id text,
  license_id uuid references licenses(id) on delete set null,
  product_id text references products(id),
  email text,
  amount_cents int,
  currency text,
  status text not null default 'pending',
  created_at timestamptz not null default now()
);
