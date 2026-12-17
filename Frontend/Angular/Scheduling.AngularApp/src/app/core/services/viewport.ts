import { Injectable, signal } from '@angular/core';

const MOBILE_QUERY = '(max-width: 767.98px)';

@Injectable({ providedIn: 'root' })
export class ViewportService {
  private readonly query = typeof window !== 'undefined' && window.matchMedia ? window.matchMedia(MOBILE_QUERY) : null;

  readonly isMobile = signal(this.query?.matches ?? false);

  constructor() {
    this.query?.addEventListener('change', (e) => this.isMobile.set(e.matches));
  }
}
