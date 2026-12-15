import { useEffect, useRef, useState } from 'react';
import type { FormEvent, ReactNode } from 'react';
import {
  AnimatePresence,
  motion,
  useInView,
  useReducedMotion,
  useScroll,
  useTransform,
} from 'framer-motion';
import type { Variants } from 'framer-motion';

// --- Configuration publique (variables VITE_* définies dans Vercel) ---
const FREE_DOWNLOAD_URL =
  import.meta.env.VITE_FREE_DOWNLOAD_URL ??
  'https://github.com/evolutec/DeskSphere/releases/download/v1.2.0/DeskSphere-Setup-1.2.0.exe';
const RELEASES_URL = 'https://github.com/evolutec/DeskSphere/releases';
const REPO_URL = 'https://github.com/evolutec/DeskSphere';
const PREMIUM_CHECKOUT_URL = import.meta.env.VITE_PREMIUM_CHECKOUT_URL ?? '';
const PREMIUM_PRICE_LABEL = import.meta.env.VITE_PREMIUM_PRICE_LABEL ?? 'Bientôt';
const SUPPORT_EMAIL = import.meta.env.VITE_SUPPORT_EMAIL ?? '';
const BANNER_VIDEO_URL = '/videos/DeskSphere-Demo.mp4';

const EASE: [number, number, number, number] = [0.22, 1, 0.36, 1];

const features = [
  {
    title: 'Icônes par profil et par bureau virtuel',
    text: 'Chaque bureau virtuel garde ses icônes visibles et leurs positions. Basculez de bureau, votre organisation vous attend.',
  },
  {
    title: 'Barre des tâches par profil',
    text: 'Épinglez des applications différentes pour chaque profil, y compris les applis UWP/Store. La bascule ré-applique les épinglages sans redémarrer Explorer.',
  },
  {
    title: 'Fonds d’écran par profil',
    text: 'Un fond d’écran propre à chaque profil, appliqué automatiquement lors des changements de bureau virtuel.',
  },
  {
    title: 'Sans redémarrage d’Explorer',
    text: 'Les icônes et les épinglages apparaissent et disparaissent à la volée, en direct sous Windows 11.',
  },
  {
    title: 'Données locales',
    text: 'Profils, positions et épinglages sont stockés localement dans %LOCALAPPDATA%\\DeskSphere — rien n’est envoyé sur un serveur.',
  },
  {
    title: 'Multilingue',
    text: 'Interface en français, anglais, espagnol, chinois simplifié et arabe (avec support RTL).',
  },
];

const faqs = [
  {
    q: 'Sur quelle version de Windows DeskSphere fonctionne-t-il ?',
    a: 'Windows 11 est requis. À partir du build 22621 (24H2/25H2 inclus), la création et la bascule automatiques des bureaux virtuels sont disponibles ; sur le build 22000, la synchronisation reste manuelle via Ctrl+Win+Flèches.',
  },
  {
    q: 'Puis-je installer la nouvelle version par-dessus l’ancienne ?',
    a: 'Oui. L’installateur détecte la version précédente et la met à jour sur place. Vos profils, positions d’icônes et épinglages sont conservés.',
  },
  {
    q: 'Comment fonctionne la licence Premium ?',
    a: 'Après l’achat, vous recevez une clé de licence par e-mail. Saisissez-la dans DeskSphere (ou dans la section Licence ci-dessus) pour débloquer la version Premium et télécharger l’installateur Premium.',
  },
  {
    q: 'L’historique de mes bureaux est-il envoyé quelque part ?',
    a: 'Non. Toute la synchronisation des icônes et des épinglages se fait localement sur votre PC.',
  },
];

function Reveal({
  children,
  delay = 0,
  className,
}: {
  children: ReactNode;
  delay?: number;
  className?: string;
}) {
  return (
    <motion.div
      className={className}
      initial={{ opacity: 0, y: 28 }}
      whileInView={{ opacity: 1, y: 0 }}
      viewport={{ once: true, margin: '-60px' }}
      transition={{ duration: 0.65, delay, ease: EASE }}
    >
      {children}
    </motion.div>
  );
}

type ShowcaseStep = { title: string; text: string };
type ShowcaseImage = { src: string; alt: string; zoom?: boolean; origin?: string };

/**
 * Scénario animé : quand la section entre dans le viewport, les étapes
 * défilent en fondu synchronisées avec les captures (zoom sur la zone
 * expliquée quand `zoom` est actif) — ou avec la vidéo correspondante
 * quand `video` est fourni (les étapes restent le fil explicatif).
 * Clic sur une étape pour la revoir.
 */
function Showcase({
  title,
  lead,
  steps,
  images,
  video,
  videos,
  stepDurations,
  poster,
}: {
  title: string;
  lead: string;
  steps: ShowcaseStep[];
  images?: ShowcaseImage[];
  video?: string;
  /** Une vidéo par étape, synchronisée avec le fil explicatif. */
  videos?: string[];
  /** Durée d'affichage de chaque étape (ms), défaut 3000. */
  stepDurations?: number[];
  poster?: string;
}) {
  const ref = useRef<HTMLDivElement>(null);
  const durationsRef = useRef(stepDurations);
  durationsRef.current = stepDurations;
  const inView = useInView(ref, { amount: 0.35 });
  const reduced = useReducedMotion();
  const [active, setActive] = useState(0);

  useEffect(() => {
    if (!inView || reduced) return;
    const ms = durationsRef.current?.[active] ?? 3000;
    const id = window.setTimeout(
      () => setActive((a) => (a + 1) % steps.length),
      ms,
    );
    return () => window.clearTimeout(id);
  }, [inView, reduced, steps.length, active]);

  const image =
    images && images.length > 0 ? images[active % images.length] : undefined;
  const stepVideo =
    videos && videos.length > 0 ? videos[active % videos.length] : undefined;

  return (
    <div className="showcase" ref={ref}>
      <div>
        <h3>{title}</h3>
        <p className="section-lead">{lead}</p>
        <ol className="showcase-steps">
          {steps.map((step, i) => (
            <motion.li
              key={step.title}
              className={`showcase-step${i === active ? ' active' : ''}`}
              animate={{ opacity: i === active ? 1 : 0.55 }}
              transition={{ duration: 0.35 }}
            >
              <button type="button" onClick={() => setActive(i)}>
                <span className="showcase-step-num">{i + 1}</span>
                <span>
                  <strong>{step.title}</strong>
                  <span className="showcase-step-text">{step.text}</span>
                </span>
              </button>
            </motion.li>
          ))}
        </ol>
      </div>
      <div>
        <div className="showcase-panel">
          {stepVideo ? (
            <AnimatePresence mode="wait">
              <motion.video
                key={active}
                className="showcase-video"
                src={stepVideo}
                poster={poster}
                autoPlay
                muted
                loop
                playsInline
                preload="auto"
                initial={{ opacity: 0 }}
                animate={{ opacity: 1 }}
                exit={{ opacity: 0 }}
                transition={{ duration: 0.45 }}
              />
            </AnimatePresence>
          ) : video ? (
            <video
              className="showcase-video"
              src={video}
              poster={poster}
              autoPlay
              muted
              loop
              playsInline
              preload="metadata"
            />
          ) : (
            <AnimatePresence mode="wait">
              <motion.img
                key={active}
                src={image?.src ?? ''}
                alt={image?.alt ?? ''}
                initial={{ opacity: 0, scale: image?.zoom ? 1.15 : 1.05 }}
                animate={{ opacity: 1, scale: image?.zoom ? 1.45 : 1 }}
                exit={{ opacity: 0, scale: 0.98 }}
                transition={{ duration: 0.75, ease: EASE }}
                style={{ transformOrigin: image?.origin ?? 'center' }}
              />
            </AnimatePresence>
          )}
        </div>
        <div className="showcase-dots">
          {steps.map((step, i) => (
            <button
              key={step.title}
              type="button"
              aria-label={`Étape ${i + 1} : ${step.title}`}
              className={`showcase-dot${i === active ? ' active' : ''}`}
              onClick={() => setActive(i)}
            />
          ))}
        </div>
      </div>
    </div>
  );
}

const gridContainer: Variants = {
  hidden: {},
  show: { transition: { staggerChildren: 0.09 } },
};

const gridItem: Variants = {
  hidden: { opacity: 0, y: 26 },
  show: { opacity: 1, y: 0, transition: { duration: 0.55, ease: EASE } },
};

export default function App() {
  const heroRef = useRef<HTMLElement>(null);
  const { scrollYProgress } = useScroll({
    target: heroRef,
    offset: ['start start', 'end start'],
  });
  const heroShotY = useTransform(scrollYProgress, [0, 1], [0, 70]);
  const heroShotOpacity = useTransform(scrollYProgress, [0, 1], [1, 0.3]);

  const [licenseEmail, setLicenseEmail] = useState('');
  const [licenseKey, setLicenseKey] = useState('');
  const [licenseStatus, setLicenseStatus] = useState<string>('');
  const [licenseBusy, setLicenseBusy] = useState(false);
  const [licenseOk, setLicenseOk] = useState(false);

  async function handleLicenseSubmit(e: FormEvent) {
    e.preventDefault();
    setLicenseBusy(true);
    setLicenseOk(false);
    setLicenseStatus('Vérification de la licence…');
    try {
      const res = await fetch('/api/license/activate', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: licenseEmail, licenseKey }),
      });
      const data = (await res.json().catch(() => null)) as
        | { ok?: boolean; message?: string; error?: string }
        | null;
      if (res.ok && data?.ok) {
        setLicenseOk(true);
        setLicenseStatus(data.message ?? 'Licence active. Merci !');
      } else {
        setLicenseStatus(
          data?.message ??
            data?.error ??
            'Backend de licences non configuré sur ce déploiement (voir la documentation du site).',
        );
      }
    } catch {
      setLicenseStatus(
        'Impossible de joindre le service de licences. En déploiement Vercel, configurez les variables du backend (voir website/README.md).',
      );
    } finally {
      setLicenseBusy(false);
    }
  }

  async function handlePremiumDownload() {
    setLicenseBusy(true);
    setLicenseStatus('Génération du lien de téléchargement Premium…');
    try {
      const res = await fetch('/api/license/download', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ email: licenseEmail, licenseKey }),
      });
      const data = (await res.json().catch(() => null)) as
        | { ok?: boolean; downloadUrl?: string; message?: string; error?: string }
        | null;
      if (res.ok && data?.ok && data.downloadUrl) {
        setLicenseStatus('Votre téléchargement Premium démarre…');
        const a = document.createElement('a');
        a.href = data.downloadUrl;
        a.download = '';
        document.body.appendChild(a);
        a.click();
        a.remove();
      } else {
        setLicenseStatus(
          data?.message ?? data?.error ?? 'Téléchargement Premium indisponible.',
        );
      }
    } catch {
      setLicenseStatus('Impossible de joindre le service de licences.');
    } finally {
      setLicenseBusy(false);
    }
  }

  return (
    <div className="site">
      <header className="header">
        <a className="brand" href="#top">
          <img src="/logo.png" alt="" width="56" height="56" />
          <span>DeskSphere</span>
        </a>
        <nav className="nav">
          <a href="#fonctionnalites">Fonctionnalités</a>
          <a href="#en-pratique">En pratique</a>
          <a href="#telecharger">Télécharger</a>
          <a href="#premium">Premium</a>
          <a href="#licence">Licence</a>
          <a href="#faq">FAQ</a>
          <a className="nav-cta" href={FREE_DOWNLOAD_URL}>
            Télécharger
          </a>
        </nav>
      </header>

      <main id="top">
        <motion.section
          className="banner-video"
          initial={{ opacity: 0, y: 24 }}
          animate={{ opacity: 1, y: 0 }}
          transition={{ duration: 0.8, ease: EASE }}
          aria-label="Vidéo de démonstration de DeskSphere"
        >
          <video
            src={BANNER_VIDEO_URL}
            poster="/screenshot.png"
            autoPlay
            muted
            loop
            playsInline
            preload="metadata"
          />
        </motion.section>

        <section className="hero" ref={heroRef}>
          <motion.div
            initial="hidden"
            animate="show"
            transition={{ staggerChildren: 0.12 }}
          >
            <motion.p
              className="eyebrow"
              variants={gridItem}
            >
              Windows 11 · Bureaux virtuels · Profils
            </motion.p>
            <motion.h1 variants={gridItem}>Un bureau, une ambiance.</motion.h1>
            <motion.p className="lead" variants={gridItem}>
              DeskSphere mémorise vos icônes de bureau <strong>et</strong> vos applications
              épinglées à la barre des tâches pour chaque profil — et les restaure automatiquement
              quand vous changez de bureau virtuel.
            </motion.p>
            <motion.div className="hero-actions" variants={gridItem}>
              <a className="btn btn-primary" href={FREE_DOWNLOAD_URL}>
                Télécharger gratuitement
              </a>
              <a className="btn btn-ghost" href="#premium">
                Découvrir Premium
              </a>
            </motion.div>
            <motion.p className="hero-note" variants={gridItem}>
              Installation par utilisateur, sans droits administrateur. Runtime .NET inclus.
            </motion.p>
          </motion.div>
          <motion.div
            className="hero-shot"
            style={{ y: heroShotY, opacity: heroShotOpacity }}
            initial={{ opacity: 0, y: 40, rotate: 1.5 }}
            animate={{ opacity: 1, y: 0, rotate: 0 }}
            transition={{ duration: 0.9, delay: 0.25, ease: EASE }}
          >
            <img src="/screenshot.png" alt="Capture d’écran de DeskSphere" />
          </motion.div>
        </section>

        <section id="fonctionnalites" className="section">
          <Reveal>
            <h2>Fonctionnalités</h2>
          </Reveal>
          <motion.div
            className="grid"
            variants={gridContainer}
            initial="hidden"
            whileInView="show"
            viewport={{ once: true, margin: '-60px' }}
          >
            {features.map((f) => (
              <motion.article key={f.title} className="card" variants={gridItem}>
                <h3>{f.title}</h3>
                <p>{f.text}</p>
              </motion.article>
            ))}
          </motion.div>
        </section>

        <section id="en-pratique" className="section">
          <Reveal>
            <h2>En pratique</h2>
            <p className="section-lead">
              Faites défiler : chaque séquence montre le fonctionnement réel de l’application,
              étape par étape, en vidéo.
            </p>
          </Reveal>

          <Reveal>
            <Showcase
              title="Icônes par profil et par bureau virtuel"
              lead="Votre bureau actuel reste intact : DeskSphere range les icônes dans un espace caché par profil et restaure le bon jeu à chaque bascule."
              steps={[
                {
                  title: 'Créez un profil avec son bureau virtuel lié',
                  text: 'Chaque profil a son fond d’écran, son dossier d’icônes et son bureau virtuel Windows, créé à la sauvegarde.',
                },
                {
                  title: 'Masquez les icônes en trop du profil',
                  text: 'Décochez les icônes à masquer pour ce profil : DeskSphere mémorise la visibilité de chaque icône, écran et DPI confondus.',
                },
                {
                  title: 'Basculez : chaque bureau retrouve ses icônes',
                  text: 'Un clic sur ➡ change de bureau virtuel : fond d’écran et jeu d’icônes du profil s’appliquent en direct, sans redémarrer Explorer.',
                },
              ]}
              videos={[
                '/videos/icones-etape1-profil.mp4',
                '/videos/icones-etape2-icones.mp4',
                '/videos/icones-etape3-bascule.mp4',
              ]}
              stepDurations={[16000, 16000, 24000]}
              poster="/shots/profil.jpg"
            />
          </Reveal>

          <Reveal>
            <Showcase
              title="Barre des tâches par profil"
              lead="Windows n’offre pas d’API d’épinglage par profil : DeskSphere l’émule proprement, y compris pour les applications Store sans raccourci."
              steps={[
                {
                  title: 'Cochez les applications du profil',
                  text: 'Les épinglages des autres profils apparaissent décochés : ajoutez-les ici en un clic.',
                },
                {
                  title: 'Vérifiez l’aperçu en direct',
                  text: 'La barre simulée montre le rendu exact du profil : l’icône ajoutée s’y affiche immédiatement, en thème clair comme sombre.',
                },
                {
                  title: 'Changez de profil : Windows suit',
                  text: 'Un clic sur ➡ bascule le bureau virtuel : la vraie barre des tâches adopte les épinglages du profil, sans redémarrer Explorer.',
                },
              ]}
              videos={[
                '/videos/tache-etape1-coche.mp4',
                '/videos/tache-etape2-apercu.mp4',
                '/videos/tache-etape3-bascule.mp4',
              ]}
              stepDurations={[18000, 18000, 16000]}
              poster="/shots/barre-taches.jpg"
            />
          </Reveal>
        </section>

        <section id="telecharger" className="section">
          <Reveal>
            <h2>Télécharger</h2>
          </Reveal>
          <Reveal>
            <div className="download-card">
              <div>
                <h3>DeskSphere (version gratuite)</h3>
                <p>
                  Icônes par profil, fonds d’écran et barre des tâches par profil. Pour Windows 11
                  (x64). Les mises à jour sont publiées sur GitHub Releases.
                </p>
                <ul className="ticks">
                  <li>Profils et bureaux virtuels illimités</li>
                  <li>Épinglages de barre des tâches par profil</li>
                  <li>Interface en 5 langues</li>
                </ul>
              </div>
              <div className="download-actions">
                <a className="btn btn-primary" href={FREE_DOWNLOAD_URL}>
                  Télécharger la dernière version
                </a>
                <a className="btn btn-ghost" href={RELEASES_URL}>
                  Toutes les releases
                </a>
                <p className="small">
                  Les empreintes SHA-256 sont jointes à chaque release GitHub.
                </p>
              </div>
            </div>
          </Reveal>
        </section>

        <section id="premium" className="section">
          <Reveal>
            <h2>DeskSphere Premium</h2>
            <p className="section-lead">
              Une version payante débloque des fonctions supplémentaires, avec une clé de licence
              personnelle livrée par e-mail après l’achat.
            </p>
          </Reveal>
          <Reveal>
            <div className="pricing-card">
              <div>
                <h3>Premium</h3>
                <p className="price">{PREMIUM_PRICE_LABEL}</p>
                <ul className="ticks">
                  <li>Fonctions avancées Premium (liste finale à la sortie)</li>
                  <li>Téléchargement de l’installateur Premium réservé aux licenciés</li>
                  <li>Mises à jour Premium incluses</li>
                  <li>Licence à activer sur vos appareils (conditions à la sortie)</li>
                </ul>
              </div>
              <div className="download-actions">
                {PREMIUM_CHECKOUT_URL ? (
                  <a className="btn btn-primary" href={PREMIUM_CHECKOUT_URL}>
                    Acheter Premium
                  </a>
                ) : (
                  <button className="btn btn-primary" disabled>
                    Licence bientôt disponible
                  </button>
                )}
                <p className="small">
                  Le paiement et l’émission des licences seront assurés par le backend du site
                  (webhook du prestataire de paiement, clé contrôlée côté serveur).
                </p>
              </div>
            </div>
          </Reveal>
        </section>

        <section id="licence" className="section">
          <Reveal>
            <h2>Activer une licence</h2>
            <p className="section-lead">
              Vous avez acheté Premium ? Saisissez l’e-mail d’achat et votre clé de licence pour
              vérifier/activer, puis télécharger la version Premium.
            </p>
          </Reveal>
          <Reveal>
            <form className="license-form" onSubmit={handleLicenseSubmit}>
              <label>
                E-mail d’achat
                <input
                  type="email"
                  required
                  value={licenseEmail}
                  onChange={(e) => {
                    setLicenseEmail(e.target.value);
                    setLicenseOk(false);
                  }}
                  placeholder="vous@exemple.com"
                  autoComplete="email"
                />
              </label>
              <label>
                Clé de licence
                <input
                  type="text"
                  required
                  value={licenseKey}
                  onChange={(e) => {
                    setLicenseKey(e.target.value);
                    setLicenseOk(false);
                  }}
                  placeholder="XXXX-XXXX-XXXX-XXXX"
                  autoComplete="off"
                  spellCheck={false}
                />
              </label>
              <button className="btn btn-primary" type="submit" disabled={licenseBusy}>
                {licenseBusy ? 'Vérification…' : 'Vérifier et activer'}
              </button>
              {licenseStatus && <p className="license-status">{licenseStatus}</p>}
              {licenseOk && (
                <button
                  className="btn btn-primary"
                  type="button"
                  onClick={handlePremiumDownload}
                  disabled={licenseBusy}
                >
                  Télécharger la version Premium
                </button>
              )}
            </form>
          </Reveal>
        </section>

        <section id="faq" className="section">
          <Reveal>
            <h2>FAQ</h2>
          </Reveal>
          <div className="faq-list">
            {faqs.map((f, i) => (
              <Reveal key={f.q} delay={i * 0.06}>
                <details className="faq-item">
                  <summary>{f.q}</summary>
                  <p>{f.a}</p>
                </details>
              </Reveal>
            ))}
          </div>
        </section>
      </main>

      <footer className="footer">
        <p>
          DeskSphere — <a href={REPO_URL}>code source sur GitHub</a>
          {SUPPORT_EMAIL && (
            <>
              {' · '}
              <a href={`mailto:${SUPPORT_EMAIL}`}>Support : {SUPPORT_EMAIL}</a>
            </>
          )}
        </p>
        <p className="small">
          L’épinglage en barre des tâches s’appuie sur{' '}
          <a href="https://github.com/Freenitial/Pin-Taskbar">Freenitial/Pin-Taskbar</a>.
        </p>
      </footer>
    </div>
  );
}
