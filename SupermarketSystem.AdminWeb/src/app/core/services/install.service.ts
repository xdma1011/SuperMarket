import { Injectable, signal } from '@angular/core';

interface InstallPromptEvent extends Event {
  prompt(): Promise<void>;
  userChoice: Promise<{ outcome: 'accepted' | 'dismissed' }>;
}

/** تثبيت لوحة الإدارة كتطبيق على التلفون (PWA). المتصفح بيسمح بس على https (أو localhost). */
@Injectable({ providedIn: 'root' })
export class InstallService {
  private promptEvent: InstallPromptEvent | null = null;

  /** المتصفح جاهز يثبّت بكبسة (أندرويد/كروم/إيدج). */
  readonly canInstall = signal(false);
  readonly installed = signal(
    window.matchMedia('(display-mode: standalone)').matches || (navigator as { standalone?: boolean }).standalone === true
  );
  /** آيفون/آيباد: ما في زر تثبيت من الموقع - لازم من قائمة المشاركة. */
  readonly isIos = /iPad|iPhone|iPod/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);

  constructor() {
    window.addEventListener('beforeinstallprompt', event => {
      event.preventDefault();
      this.promptEvent = event as InstallPromptEvent;
      this.canInstall.set(true);
    });
    window.addEventListener('appinstalled', () => {
      this.canInstall.set(false);
      this.installed.set(true);
    });
  }

  async install(): Promise<void> {
    const event = this.promptEvent;
    if (!event) return;
    this.promptEvent = null;
    this.canInstall.set(false);
    await event.prompt();
  }
}

export function registerServiceWorker(): void {
  if ('serviceWorker' in navigator && window.isSecureContext) {
    navigator.serviceWorker.register('/sw.js').catch(() => {
      /* بلا service worker الموقع بيشتغل عادي، بس ما بيتثبّت. */
    });
  }
}
