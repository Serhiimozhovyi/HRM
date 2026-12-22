import { DestroyRef, Injectable, inject, signal } from '@angular/core';
import { DOCUMENT } from '@angular/common';
import { Router } from '@angular/router';
import { UiPrefs } from './prefs';
import { GO_KEYS, NavModel } from './nav-model';

/** Скільки чекаємо другу клавішу після G. */
const CHORD_MS = 1200;

function typing(e: KeyboardEvent): boolean {
  const t = e.target as HTMLElement | null;
  return !!t && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName));
}

/**
 * Клавіші застосунку: Ctrl/⌘+K або «/» — пошук, «G, потім буква» — розділ, C — створити, [ — меню, ? — довідка.
 * Працюють за фізичною клавішею (розкладка не важить) і мовчать у полях та коли відкрито діалог чи бічну панель.
 */
@Injectable({ providedIn: 'root' })
export class Hotkeys {
  private readonly doc = inject(DOCUMENT);
  private readonly router = inject(Router);
  private readonly nav = inject(NavModel);
  private readonly prefs = inject(UiPrefs);

  readonly palette = signal(false);
  readonly help = signal(false);
  /** Відкриває пошук одразу зі списком дій «Створити». */
  readonly createOnly = signal(false);
  private chordUntil = 0;

  start(destroy: DestroyRef): void {
    const on = (e: KeyboardEvent) => this.key(e);
    this.doc.addEventListener('keydown', on);
    destroy.onDestroy(() => this.doc.removeEventListener('keydown', on));
  }

  openPalette(createOnly = false): void { this.createOnly.set(createOnly); this.palette.set(true); }

  private key(e: KeyboardEvent): void {
    if (e.defaultPrevented) return;
    if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.code === 'KeyK') {
      e.preventDefault();
      if (this.palette()) this.palette.set(false);
      else if (!this.modalOpen()) this.openPalette();
      return;
    }
    if (e.ctrlKey || e.metaKey || e.altKey || typing(e) || this.modalOpen()) return;
    if (Date.now() < this.chordUntil) {
      this.chordUntil = 0;
      const key = Object.keys(GO_KEYS).find((k) => GO_KEYS[k] === e.code);
      const item = key ? this.nav.items().find((i) => i.key === key) : null;
      if (item) { e.preventDefault(); void this.router.navigateByUrl(item.link); }
      return;
    }
    if (e.key === '?' || (e.shiftKey && e.code === 'Slash')) { e.preventDefault(); this.help.set(true); return; }
    if (e.shiftKey) return;
    switch (e.code) {
      case 'KeyG': this.chordUntil = Date.now() + CHORD_MS; break;
      case 'Slash': e.preventDefault(); this.openPalette(); break;
      case 'KeyC': if (this.nav.create().length) { e.preventDefault(); this.openPalette(true); } break;
      case 'BracketLeft': e.preventDefault(); this.prefs.toggleCollapsed(); break;
    }
  }

  private modalOpen(): boolean { return !!this.doc.querySelector('[aria-modal="true"]'); }
}
