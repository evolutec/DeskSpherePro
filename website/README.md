# Site DeskSphere (téléchargement + Premium)

Site **Vite + React + TypeScript**, déployable tel quel sur **Vercel**.
Le backend n'est pas un serveur dédié : ce sont des **Vercel Functions**
(serverless, dans `api/`) du même projet, branchées plus tard sur un
prestataire de paiement et une base Postgres.

## Développement local

```powershell
cd website
npm install
npm run dev      # http://localhost:5173
npm run build    # vérifie les types puis build dans dist/
```

## Déploiement sur Vercel

1. Vercel → *Add New → Project* → importer le dépôt GitHub `evolutec/DeskSphere`.
2. **Root Directory : `website`**.
3. Framework preset : *Vite* (déjà décrit dans `vercel.json`).
4. Définir les variables d'environnement (voir `.env.example`) :
   - **Publiques (`VITE_*`)** : lien de téléchargement gratuit, URL de checkout Premium.
   - **Serveur** (plus tard) : `DATABASE_URL`, secrets du prestataire de paiement.
5. Deploy. Le domaine `/api/*` sert automatiquement les fonctions de `api/`.

## Téléchargement gratuit

L'installateur public est servi par **GitHub Releases** (asset joint par le
workflow Release du dépôt). `VITE_FREE_DOWNLOAD_URL` doit pointer vers
l'asset de la dernière version, ex. :

```
https://github.com/evolutec/DeskSphere/releases/download/v1.2.0/DeskSphere-Setup-1.2.0.exe
```

Le nom d'asset contenant la version, mettez cette variable à jour à chaque
release (ou pointez-la vers la page *latest* des releases).

## Version Premium : paiement + licences (à brancher)

Architecture retenue — **aucun serveur à maintenir** :

| Brique | Choix |
|---|---|
| UI | Vite + React (ce dépôt, dossier `website/`) |
| API | Vercel Functions (`website/api/*.mjs`) |
| Base licences | Postgres managé (Neon, Supabase ou Vercel Postgres) — `db/schema.sql` |
| Paiement | **Lemon Squeezy** pour démarrer (merchant of record : TVA/taxes et facturation gérés, clés de licence incluses) **ou Stripe** si l'on veut tout contrôler (checkout + Stripe Tax) |
| Exe Premium | Releases d'un dépôt GitHub **privé séparé** (`DeskSphere-Premium`), jeton serveur lecture seule ; jamais dans le dépôt public |

Flux d'achat prévu :

1. Le visiteur clique sur *Acheter Premium* → checkout hébergé chez le
   prestataire (`VITE_PREMIUM_CHECKOUT_URL` : Payment Link Stripe ou
   Checkout Lemon Squeezy).
2. Après paiement, le prestataire appelle notre webhook
   (`api/webhooks/stripe.mjs` ou `api/webhooks/lemonsqueezy.mjs`) :
   **signature vérifiée**, puis création de la licence en base
   (clé générée côté serveur, seul son hash SHA-256 est stocké — voir
   `db/schema.sql`) et envoi de la clé par e-mail.
3. Le client saisit e-mail + clé dans DeskSphere ou sur la page du site →
   `api/license/activate.mjs` vérifie statut, expiration et activations
   par machine, et permet ensuite le téléchargement via
   `api/license/download.mjs`, qui renvoie une **URL signée de courte
   durée** (API GitHub, jeton serveur) vers l'asset de la dernière release
   du dépôt privé Premium.

Pour l'application desktop, l'activation pourra en plus délivrer un
**token signé** (Ed25519) contenant produit/fonctionnalités/expiration :
l'app le vérifie hors-ligne avec une clé publique embarquée, sans
dépendance réseau après activation.

### État actuel du backend

Les endpoints de `api/` sont des **points d'entrée prêts à brancher** :
tant que les variables serveur ne sont pas définies, ils répondent
`501 not_configured` (jamais de validation/paiement factice).

### Pour activer les paiements plus tard

1. Créer le produit Premium chez Lemon Squeezy (recommandé) ou Stripe.
2. Créer la base Postgres et appliquer `db/schema.sql`.
3. Renseigner les variables serveur sur Vercel (`DATABASE_URL`,
   `LICENSE_PROVIDER`, secret webhook du prestataire).
4. Implémenter les TODO dans les fichiers de `api/webhooks/*` et
   `api/license/activate.mjs` (vérification de signature, requêtes SQL ;
   normalisation/hash canoniques dans `api/_lib/license.mjs`). Le
   téléchargement Premium (`api/license/download.mjs`) est déjà branché
   sur le dépôt GitHub privé : vérification de licence en base, puis URL
   signée de l'asset via l'API GitHub.
5. Publier l'installateur Premium dans une release du dépôt privé (voir
   ci-dessous) et renseigner `VITE_PREMIUM_CHECKOUT_URL` +
   `VITE_PREMIUM_PRICE_LABEL`.

### Verrouillage de la version Premium sur GitHub

Le dépôt `DeskSphere` reste **public** : il sert les releases gratuites
(l'asset `.exe` y est téléchargeable par tous, c'est voulu). L'exe Premium
ne doit **jamais** y être déposé — tout asset d'une release publique est
accessible à quiconque connaît son URL. Il vit dans un **dépôt GitHub
privé séparé** :

1. Créer le dépôt privé `DeskSphere-Premium` (nom libre) et y publier une
   release contenant l'asset `DeskSphere-Premium-Setup.exe` (nom stable :
   l'endpoint ne dépend pas de la version).
2. Créer un **fine-grained PAT** GitHub limité à ce seul dépôt, permission
   *Contents: Read-only*, avec une expiration (rotation régulière).
3. Sur Vercel, définir `GITHUB_PREMIUM_REPO` (ex. `votre-compte/DeskSphere-Premium`),
   `GITHUB_PREMIUM_TOKEN` et `GITHUB_PREMIUM_ASSET_NAME`.
4. `api/license/download.mjs` vérifie la licence en base (hash SHA-256,
   statut, expiration), puis demande à l'API GitHub l'URL signée de
   l'asset — le jeton reste côté serveur, l'URL renvoyée au client expire
   vite. L'endpoint refuse en outre de servir quoi que ce soit si
   `GITHUB_PREMIUM_REPO` pointe vers le dépôt public.

Le code source des fonctionnalités Premium reste lui aussi dans le dépôt
privé (ou une branche privée) : du code public serait recompilable par tous.
