/// <reference types="vite/client" />

interface ImportMetaEnv {
  readonly VITE_FREE_DOWNLOAD_URL?: string;
  readonly VITE_PREMIUM_CHECKOUT_URL?: string;
  readonly VITE_PREMIUM_PRICE_LABEL?: string;
  readonly VITE_SUPPORT_EMAIL?: string;
}

interface ImportMeta {
  readonly env: ImportMetaEnv;
}
