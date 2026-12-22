import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { UiDateInput } from './date-input';
import { UiTimeInput, parseTime } from './time-input';
import { addMonths, formatDate, monthGrid, parseDate } from './date-math';

@Component({ imports: [UiDateInput, ReactiveFormsModule], template: `<ui-date-input inputId="d" [formControl]="c" />` })
class FormHost { readonly c = new FormControl('2026-12-05'); }

@Component({ imports: [UiDateInput], template: `<ui-date-input [value]="v()" (valueChange)="log.push($event); v.set($event)" [min]="min" />` })
class ValueHost { readonly v = signal(''); readonly log: string[] = []; min: string | null = null; }

const field = (el: HTMLElement) => el.querySelector('input') as HTMLInputElement;
function type(el: HTMLInputElement, text: string, inputType = 'insertText') {
  el.value = text;
  el.setSelectionRange(text.length, text.length);
  el.dispatchEvent(new InputEvent('input', { inputType, bubbles: true }));
}
const day = (iso: string) => document.querySelector(`[data-day="${iso}"]`) as HTMLButtonElement;

describe('дати ДД.ММ.РРРР', () => {
  it('розбирає день перед місяцем, відкидає неповні й неіснуючі', () => {
    expect(parseDate('05.12.2026')).toBe('2026-12-05');
    expect(parseDate('5/2/2026')).toBe('2026-02-05');
    expect(parseDate('05122026')).toBe('2026-12-05');
    expect(parseDate('2026-12-05')).toBe('2026-12-05');
    for (const bad of ['31.02.2026', '12.31.2026', '05.12.26', '05.12', '05.12.0026', 'абв']) expect(parseDate(bad)).toBeNull();
    expect(formatDate('2026-12-05T10:00:00Z')).toBe('05.12.2026');
  });

  it('місяць починається з понеділка, 31-ше переходить на останній день', () => {
    expect(monthGrid('2026-12-22')[0][0]).toBe('2026-11-30');
    expect(addMonths('2026-01-31', 1)).toBe('2026-02-28');
    expect(addMonths('2026-12-31', 2)).toBe('2027-02-28');
  });
});

describe('UiDateInput', () => {
  it('у формі показує ДД.ММ.РРРР, віддає ISO, помилкова дата робить форму недійсною й лишається в полі', async () => {
    const f = TestBed.createComponent(FormHost);
    await f.whenStable();
    const el = field(f.nativeElement);
    const c = f.componentInstance.c;
    expect(el.value).toBe('05.12.2026');
    type(el, '07.01.2027');
    expect(c.value).toBe('2027-01-07');
    type(el, '31.02.2027');
    expect(c.value).toBe('');
    expect(c.hasError('uiParse')).toBe(true);
    el.dispatchEvent(new Event('blur'));
    await f.whenStable();
    expect(el.value).toBe('31.02.2027');
    expect(f.nativeElement.querySelector('[role="alert"]')).toBeTruthy();
    type(el, '');
    expect(c.valid).toBe(true);
    c.setValue('2026-03-01');
    await f.whenStable();
    expect(el.value).toBe('01.03.2026');
    c.disable();
    await f.whenStable();
    expect(el.disabled).toBe(true);
  });

  it('ставить крапки під час набору й не стирає недописане', async () => {
    const f = TestBed.createComponent(ValueHost);
    document.body.appendChild(f.nativeElement);
    await f.whenStable();
    const el = field(f.nativeElement);
    el.focus();
    type(el, '05'); expect(el.value).toBe('05.');
    type(el, '05..'); expect(el.value).toBe('05.');
    type(el, '05.12'); expect(el.value).toBe('05.12.');
    type(el, '05.12', 'deleteContentBackward'); expect(el.value).toBe('05.12');
    type(el, '05.12.2026');
    type(el, '05.12.202', 'deleteContentBackward');
    await f.whenStable();
    expect(el.value).toBe('05.12.202');
    expect(f.componentInstance.log).toEqual(['2026-12-05', '']);
    f.nativeElement.remove();
  });

  it('типова дата батька замість порожньої не заважає набирати, а після виходу з поля показується вона', async () => {
    @Component({ imports: [UiDateInput], template: `<ui-date-input [value]="v()" (valueChange)="v.set($event || '2026-12-22')" />` })
    class DefaultHost { readonly v = signal('2026-12-01'); }
    const f = TestBed.createComponent(DefaultHost);
    document.body.appendChild(f.nativeElement);
    await f.whenStable();
    const el = field(f.nativeElement);
    el.focus();
    type(el, '0');
    await f.whenStable();
    expect(el.value).toBe('0');
    type(el, '05.12.2026');
    await f.whenStable();
    expect(f.componentInstance.v()).toBe('2026-12-05');
    type(el, '05.12', 'deleteContentBackward');
    await f.whenStable();
    el.blur();
    await f.whenStable();
    expect(el.value).toBe('22.12.2026');
    f.nativeElement.remove();
  });

  it('календар: клавіатура, межа min, вибір повертає фокус у поле, Esc закриває', async () => {
    const f = TestBed.createComponent(ValueHost);
    f.componentInstance.min = '2026-12-10';
    f.componentInstance.v.set('2026-12-15');
    document.body.appendChild(f.nativeElement);
    await f.whenStable();
    const btn = f.nativeElement.querySelector('.cal') as HTMLButtonElement;
    btn.click();
    await f.whenStable();
    expect(document.activeElement).toBe(day('2026-12-15'));
    day('2026-12-09').click();
    expect(f.componentInstance.log).toEqual([]);
    day('2026-12-15').dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowDown', bubbles: true }));
    await f.whenStable();
    expect(document.activeElement).toBe(day('2026-12-22'));
    day('2026-12-22').click();
    await f.whenStable();
    expect(f.componentInstance.log).toEqual(['2026-12-22']);
    expect(day('2026-12-22')).toBeNull();
    expect(document.activeElement).toBe(field(f.nativeElement));
    btn.click();
    await f.whenStable();
    day('2026-12-22').dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await f.whenStable();
    expect(day('2026-12-22')).toBeNull();
    f.nativeElement.remove();
  });
});

@Component({ imports: [UiTimeInput, ReactiveFormsModule], template: `<ui-time-input [formControl]="c" />` })
class TimeHost { readonly c = new FormControl('09:30:00'); }

describe('UiTimeInput', () => {
  it('розбирає лише 24-годинний час', () => {
    expect(parseTime('9:05')).toBe('09:05');
    expect(parseTime('2359')).toBe('23:59');
    for (const bad of ['24:00', '12:60', '12', '12:3', '930', '1:30 PM']) expect(parseTime(bad)).toBeNull();
  });

  it('показує й віддає HH:mm, двокрапку ставить само, помилковий час робить форму недійсною', async () => {
    const f = TestBed.createComponent(TimeHost);
    await f.whenStable();
    const el = field(f.nativeElement);
    const c = f.componentInstance.c;
    expect(el.value).toBe('09:30');
    type(el, '14'); expect(el.value).toBe('14:');
    type(el, '14:45');
    expect(c.value).toBe('14:45');
    type(el, '25:00');
    el.dispatchEvent(new Event('blur'));
    await f.whenStable();
    expect(c.hasError('uiParse')).toBe(true);
    expect(f.nativeElement.querySelector('[role="alert"]')).toBeTruthy();
  });
});
