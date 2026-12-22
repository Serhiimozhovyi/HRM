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
    destroy.onDestroy(() => { this.doc.removeEventListener('keydown', on); this.stopCatching?.(); });
  }

  openPalette(createOnly = false): void {
    if (this.palette()) return;
    this.createOnly.set(createOnly);
    this.catchTyping();
    this.palette.set(true);
  }

  /** Літери, набрані, доки вікно пошуку з'являлося; поле пошуку забирає їх, щойно отримає фокус. */
  takeTyped(): string {
    this.stopCatching?.();
    const t = this.typed;
    this.typed = '';
    return t;
  }

  private typed = '';
  private stopCatching: (() => void) | null = null;

  /** Швидкий набір одразу після Ctrl+K не має піти в поле сторінки під вікном пошуку. */
  private catchTyping(): void {
    this.typed = '';
    const on = (e: KeyboardEvent) => {
      if (e.ctrlKey || e.metaKey || e.altKey) return;
      if (e.key === 'Escape') { this.stopCatching?.(); this.palette.set(false); }
      else if (e.key === 'Backspace') this.typed = this.typed.slice(0, -1);
      else if (e.key.length === 1) this.typed += e.key;
      else return;
      e.preventDefault();
      e.stopPropagation();
    };
    this.stopCatching?.();
    this.doc.addEventListener('keydown', on, true);
    this.stopCatching = () => { this.doc.removeEventListener('keydown', on, true); this.stopCatching = null; };
  }

  private key(e: KeyboardEvent): void {
    if (e.defaultPrevented) return;
    if ((e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey && e.code === 'KeyK') {
      e.preventDefault();
      if (this.palette()) { this.stopCatching?.(); this.palette.set(false); }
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
