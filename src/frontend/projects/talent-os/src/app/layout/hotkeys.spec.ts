import { DestroyRef, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Hotkeys } from './hotkeys';
import { NavModel } from './nav-model';
import { UiPrefs } from './prefs';

describe('Hotkeys', () => {
  function setup() {
    localStorage.clear();
    const navigateByUrl = vi.fn();
    TestBed.configureTestingModule({ providers: [
      { provide: Router, useValue: { navigateByUrl } },
      { provide: NavModel, useValue: { items: signal([{ key: 'vacancies', label: 'В', link: '/recruiting/vacancies' }]), create: signal([{ key: 'x' }]) } },
    ] });
    const keys = TestBed.inject(Hotkeys);
    keys.start(TestBed.inject(DestroyRef));
    const press = (code: string, init: KeyboardEventInit = {}, on: EventTarget = document.body) =>
      on.dispatchEvent(new KeyboardEvent('keydown', { code, key: code, bubbles: true, cancelable: true, ...init }));
    return { keys, press, navigateByUrl, prefs: TestBed.inject(UiPrefs) };
  }
  afterEach(() => { document.body.replaceChildren(); });

  it('Ctrl+K відкриває й закриває пошук', () => {
    const { keys, press } = setup();
    press('KeyK', { ctrlKey: true });
    expect(keys.palette()).toBe(true);
    press('KeyK', { ctrlKey: true });
    expect(keys.palette()).toBe(false);
  });

  it('G, потім V — розділ; сама V нічого не робить', () => {
    const { press, navigateByUrl } = setup();
    press('KeyV');
    expect(navigateByUrl).not.toHaveBeenCalled();
    press('KeyG');
    press('KeyV');
    expect(navigateByUrl).toHaveBeenCalledWith('/recruiting/vacancies');
  });

  it('мовчить у полях і під діалогом', () => {
    const { keys, press, prefs } = setup();
    const input = document.body.appendChild(document.createElement('input'));
    press('KeyC', {}, input);
    expect(keys.palette()).toBe(false);
    const dialog = document.body.appendChild(document.createElement('div'));
    dialog.setAttribute('aria-modal', 'true');
    press('BracketLeft');
    press('KeyK', { ctrlKey: true });
    expect(prefs.collapsed()).toBe(false);
    expect(keys.palette()).toBe(false);
  });

  it('[ згортає меню, ? відкриває довідку, C — дії «Створити»', () => {
    const { keys, press, prefs } = setup();
    press('BracketLeft');
    expect(prefs.collapsed()).toBe(true);
    press('Slash', { key: '?', shiftKey: true });
    expect(keys.help()).toBe(true);
    press('KeyC');
    expect(keys.createOnly()).toBe(true);
  });

  it("літери, набрані до появи вікна пошуку, не йдуть у поле сторінки й дістаються пошуку", () => {
    const { keys, press } = setup();
    const field = document.body.appendChild(document.createElement('input'));
    press('KeyK', { ctrlKey: true }, field);
    const passed = ['а', 'б', 'в'].map((key) => press('KeyA', { key }, field));
    press('Backspace', { key: 'Backspace' }, field);
    expect(passed).toEqual([false, false, false]);
    expect(keys.takeTyped()).toBe('аб');
    expect(press('KeyA', { key: 'г' }, field)).toBe(true);
    expect(keys.takeTyped()).toBe('');
  });
});
